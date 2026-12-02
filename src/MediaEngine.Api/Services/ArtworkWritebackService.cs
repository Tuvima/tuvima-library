using MediaEngine.Application.Artwork;
using MediaEngine.Contracts.Artwork;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Ingestion;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Services;
using MediaEngine.Storage;
using MediaEngine.Storage.Artwork;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Api.Services;

/// <summary>
/// Synchronizes inherited preferred artwork to eligible audio files. Metadata
/// retagging and sidecar export have separate state and cannot imply embedding.
/// The sweep only puts files that need new artwork on the file write list; the scheduled
/// run writes them (<see cref="ProcessAsync"/> is called by the media-asset file writer alone).
/// </summary>
public sealed class ArtworkWritebackService(
    IDatabaseConnection database,
    ArtworkAssetService artwork,
    IConfigurationLoader configuration,
    ILibraryFolderResolver libraries,
    ISourceMutationPolicyGate mutationGate,
    IEnumerable<IMetadataTagger> taggers,
    ISystemActivityRepository activity,
    IFileWriteQueue fileWrites,
    MediaFileWriteIntentRepository intents,
    ILogger<ArtworkWritebackService> logger)
{
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private Guid? _sweepCursor;

    public async Task<ArtworkWritebackStatusDto?> GetStatusAsync(Guid mediaAssetId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var asset = LoadAsset(mediaAssetId);
        if (asset is null)
        {
            return null;
        }

        var settings = configuration.LoadConfig<WriteBackConfiguration>(string.Empty, "writeback")
            ?? new WriteBackConfiguration();
        if (!settings.Enabled || !settings.ArtworkEnabled)
        {
            return Status(asset, "Disabled", reason: "Artwork file write-back is disabled.");
        }
        if (!ArtworkEmbeddingSupport.CanEmbed(asset.FilePath))
        {
            return Status(asset, "Unsupported", reason: "This file format does not support verified artwork embedding.");
        }
        if (!File.Exists(asset.FilePath))
        {
            return Status(asset, "Missing", reason: "The media file is unavailable.");
        }

        var source = libraries.ResolveSourceForPath(asset.FilePath);
        if (source is null)
        {
            return Status(asset, "Disabled", reason: "This file has no configured library source.");
        }
        var decision = mutationGate.Evaluate(new SourceMutationRequest
        {
            Source = FileSourceMutationPolicyFactory.Create(source.Library, source.Source),
            Mutation = SourceMutationKind.MetadataWriteback,
            Path = asset.FilePath,
        });
        if (!decision.Allowed)
        {
            return Status(asset, "Disabled", reason: decision.Reason);
        }

        // TV episode stills are not file-cover inheritance. The season-poster
        // request falls back to the show's CoverArt through the shared resolver.
        var sourceType = string.Equals(asset.MediaType, "TV", StringComparison.OrdinalIgnoreCase)
            ? "SeasonPoster" : "CoverArt";
        var selection = await artwork.GetEffectiveWorkArtworkAsync(asset.WorkId, "Primary", sourceType, ct);
        if (selection?.Variant is not { } variant)
        {
            return Status(asset, "NoArtwork", reason: "No preferred parent cover is available.");
        }

        var imagePath = LoadArtworkPath(variant.ArtworkAssetId);
        var image = imagePath is not null && File.Exists(imagePath) ? new FileInfo(imagePath) : null;
        var desiredVersion = $"{variant.ArtworkAssetId:N}:v{ArtworkEmbeddingSupport.FormatVersion}:" +
            $"{Path.GetExtension(asset.FilePath).ToLowerInvariant()}:{source.Source.Id}:" +
            $"{source.Library.WriteTags}:{image?.LastWriteTimeUtc.Ticks}:{image?.Length}";
        var saved = LoadState(mediaAssetId);
        var file = new FileInfo(asset.FilePath);
        var isCurrent = saved?.EmbeddedArtworkAssetId == variant.ArtworkAssetId
            && saved.DesiredVersion == desiredVersion
            && string.Equals(saved.FileModifiedUtc, file.LastWriteTimeUtc.ToString("O"), StringComparison.Ordinal)
            && saved.FileSizeBytes == file.Length;
        var state = isCurrent ? "Embedded"
            : saved?.DesiredArtworkAssetId == variant.ArtworkAssetId
              && saved.DesiredVersion == desiredVersion
              && string.Equals(saved.Status, "failed", StringComparison.OrdinalIgnoreCase)
                ? "Failed" : "Pending";
        return new ArtworkWritebackStatusDto(
            mediaAssetId, state, variant.ArtworkAssetId,
            isCurrent ? saved?.EmbeddedArtworkAssetId : null,
            selection.SourceEntityId,
            state == "Failed" ? saved?.LastError : null,
            saved?.Attempts ?? 0,
            saved?.UpdatedAt)
        {
            DesiredVersion = desiredVersion,
        };
    }

    public async Task<ArtworkWritebackStatusDto?> ProcessAsync(Guid mediaAssetId, bool retry, CancellationToken ct)
    {
        await _writeGate.WaitAsync(ct);
        try
        {
            var status = await GetStatusAsync(mediaAssetId, ct);
            if (status is null || status.Status is "Disabled" or "Unsupported" or "Missing" or "NoArtwork" or "Embedded")
            {
                return status;
            }
            if (status.Status == "Failed" && !retry)
            {
                return status;
            }

            var asset = LoadAsset(mediaAssetId)!;
            var imagePath = LoadArtworkPath(status.DesiredArtworkAssetId!.Value);
            if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            {
                return await FailAsync(status, "The selected managed artwork file is unavailable.", ct);
            }
            var bytes = await File.ReadAllBytesAsync(imagePath, ct);
            if (bytes.Length == 0 || bytes.Length > 16 * 1024 * 1024)
            {
                return await FailAsync(status, "The selected artwork cannot be embedded at this size.", ct);
            }
            var tagger = taggers.FirstOrDefault(item => item is AudioMetadataTagger && item.CanHandle(asset.FilePath));
            if (tagger is null)
            {
                return status with { Status = "Unsupported", Reason = "No verified audio artwork writer is registered." };
            }

            await SaveStateAsync(status, "writing", null, null, incrementAttempt: true, ct);
            try
            {
                await tagger.WriteCoverArtAsync(asset.FilePath, bytes, ct);
                if (!ArtworkEmbeddingSupport.VerifyFrontCover(asset.FilePath, bytes))
                {
                    throw new InvalidDataException("The saved cover could not be verified in the media file.");
                }
                var file = new FileInfo(asset.FilePath);
                await SaveStateAsync(status, "embedded", file.LastWriteTimeUtc.ToString("O"), file.Length,
                    incrementAttempt: false, ct);
                await RecordActivityAsync(status.MediaAssetId, SystemActionType.ArtworkWrittenToFile,
                    "Preferred artwork embedded and verified in the media file.", ct);
                return await GetStatusAsync(mediaAssetId, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Artwork embedding failed for media asset {MediaAssetId}", mediaAssetId);
                return await FailAsync(status, "Artwork could not be verified in the media file.", ct);
            }
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<int> SweepOnceAsync(int limit, CancellationToken ct)
    {
        var settings = configuration.LoadConfig<WriteBackConfiguration>(string.Empty, "writeback")
            ?? new WriteBackConfiguration();
        if (!settings.Enabled || !settings.ArtworkEnabled)
        {
            return 0;
        }
        using var connection = database.CreateConnection();
        var ids = ArtworkWritebackRepository.QueryMusicAssetIdsAfter(connection, _sweepCursor, Math.Clamp(limit, 1, 100), ct);
        if (ids.Count == 0)
        {
            _sweepCursor = null;
            return 0;
        }
        _sweepCursor = ids[^1];
        var needArtwork = new List<Guid>();
        foreach (var id in ids)
        {
            ct.ThrowIfCancellationRequested();
            var status = await GetStatusAsync(id, ct);
            if (status?.Status == "Pending")
            {
                needArtwork.Add(id);
            }
        }

        // A file that is already waiting on the list is left alone, so the sweep does not bump the same entry every minute.
        var alreadyWaiting = await intents.GetWaitingAssetIdsAsync(needArtwork, ct);
        var toQueue = needArtwork.Where(id => !alreadyWaiting.Contains(id)).ToList();
        if (toQueue.Count > 0)
        {
            await fileWrites.EnqueueAssetsAsync(toQueue, MediaFileWriteTriggers.Artwork, ct);
        }
        return ids.Count;
    }

    private async Task<ArtworkWritebackStatusDto> FailAsync(ArtworkWritebackStatusDto status, string reason, CancellationToken ct)
    {
        await SaveStateAsync(status, "failed", null, null, incrementAttempt: false, ct, reason);
        await RecordActivityAsync(status.MediaAssetId, SystemActionType.ArtworkWritebackFailed, reason, ct);
        return status with { Status = "Failed", Reason = reason };
    }

    private async Task RecordActivityAsync(Guid mediaAssetId, string actionType, string detail, CancellationToken ct)
    {
        try
        {
            await activity.LogAsync(new SystemActivityEntry
            {
                ActionType = actionType,
                EntityType = "MediaAsset",
                EntityId = mediaAssetId,
                Detail = detail,
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Activity delivery cannot turn a physically verified write into a failed write.
            logger.LogWarning(ex, "Artwork write-back activity could not be recorded for {MediaAssetId}", mediaAssetId);
        }
    }

    private async Task SaveStateAsync(ArtworkWritebackStatusDto status, string state,
        string? fileModifiedUtc, long? fileSizeBytes, bool incrementAttempt, CancellationToken ct,
        string? error = null)
    {
        await database.ExecuteWriteAsync((connection, transaction, _) =>
        {
            ArtworkWritebackRepository.UpsertState(
                connection,
                transaction,
                status.MediaAssetId,
                status.DesiredArtworkAssetId,
                status.DesiredVersion,
                state == "embedded" ? status.DesiredArtworkAssetId : null,
                state,
                incrementAttempt ? 1 : 0,
                incrementAttempt ? 1 : 0,
                error,
                fileModifiedUtc,
                fileSizeBytes,
                DateTimeOffset.UtcNow.ToString("O"));
        }, ct);
    }

    private ArtworkWritebackAsset? LoadAsset(Guid id)
    {
        using var connection = database.CreateConnection();
        return ArtworkWritebackRepository.QueryAsset(connection, id);
    }

    private ArtworkWritebackState? LoadState(Guid id)
    {
        using var connection = database.CreateConnection();
        return ArtworkWritebackRepository.QueryState(connection, id);
    }

    private string? LoadArtworkPath(Guid id)
    {
        using var connection = database.CreateConnection();
        var paths = ArtworkWritebackRepository.QueryArtworkPaths(connection, id);
        if (paths is null)
        {
            return null;
        }
        return File.Exists(paths.MediumPath) ? paths.MediumPath : paths.OriginalPath;
    }

    private static ArtworkWritebackStatusDto Status(ArtworkWritebackAsset asset, string state, string? reason) =>
        new(asset.AssetId, state, null, null, null, reason, 0, null);
}

public sealed class ArtworkWritebackWorker(ArtworkWritebackService writeback,
    ILogger<ArtworkWritebackWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await writeback.SweepOnceAsync(40, stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Artwork file write-back sweep failed");
            }
        }
    }
}
