using System.Text.Json;
using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Capabilities;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Services;
using MediaEngine.Intelligence.Contracts;
using MediaEngine.Intelligence.Models;
using MediaEngine.Processors;
using MediaEngine.Processors.Contracts;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using static MediaEngine.Ingestion.Pipeline.IngestionConstants;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>Registers a newly read file: its values, its review items, its catalogue entry and the asset itself.</summary>
public sealed class AssetRegistrationStep
{
    private readonly ICanonicalValueRepository _canonicalRepo;
    private readonly LocalArrayFields _localArrays;
    private readonly IngestionReviewItems _reviewItems;
    private readonly IMediaEntityChainFactory _chainFactory;
    private readonly ConcurrencyGuard _concurrencyGuard;
    private readonly IMediaAssetRepository _assetRepo;
    private readonly IVaultIngestionHook _vaultHook;
    private readonly IVideoLibraryReader _videoReader;
    private readonly ScoreIdentifyStageDependencies _scoreStageDependencies;
    private readonly IIngestionLogRepository _ingestionLog;
    private readonly IngestionOperations _ops;
    private readonly ILogger<IngestionEngine> _logger;
    private readonly PlaybackInspectionStep _playback;

    public AssetRegistrationStep(
        ICanonicalValueRepository canonicalRepo,
        LocalArrayFields localArrays,
        IngestionReviewItems reviewItems,
        IMediaEntityChainFactory chainFactory,
        ConcurrencyGuard concurrencyGuard,
        IMediaAssetRepository assetRepo,
        IVaultIngestionHook vaultHook,
        IVideoLibraryReader videoReader,
        ScoreIdentifyStageDependencies scoreStageDependencies,
        IIngestionLogRepository ingestionLog,
        IngestionOperations ops,
        ILogger<IngestionEngine> logger,
        PlaybackInspectionStep playback)
    {
        _canonicalRepo = canonicalRepo;
        _localArrays = localArrays;
        _reviewItems = reviewItems;
        _chainFactory = chainFactory;
        _concurrencyGuard = concurrencyGuard;
        _assetRepo = assetRepo;
        _vaultHook = vaultHook;
        _videoReader = videoReader;
        _scoreStageDependencies = scoreStageDependencies;
        _ingestionLog = ingestionLog;
        _ops = ops;
        _logger = logger;
        _playback = playback;
    }

    /// <summary>Stores what was scored, raises the review items, creates the catalogue entry and registers the file.</summary>
    internal async Task RegisterAsync(IngestionPipelineContext context, CancellationToken ct)
    {
        var candidate = context.Candidate;
        var durableOperation = context.DurableOperation;
        var logEntryId = context.LogEntryId;
        var hash = context.Hash!;
        var assetId = context.AssetId;
        var claims = context.Claims;
        var scored = context.Scored!;
        var canonicals = context.Canonicals;
        var mediaTypeNeedsReview = context.MediaTypeNeedsReview;
        var candidateList = context.MediaTypeCandidates;
        var mediaTypeResolution = context.MediaTypeResolution!;
        var resolvedMediaType = context.ResolvedMediaType;
        await _canonicalRepo.UpsertBatchAsync(canonicals, ct).ConfigureAwait(false);
        await _localArrays.PersistLocalArrayFieldsAsync(assetId, claims, clearWhenEmpty: false, ct).ConfigureAwait(false);

        // Create MetadataConflict review item when any canonical value has IsConflicted=true.
        // Conflicts don't block organization — the file proceeds with the best-guess value.
        var conflictedFields = canonicals
            .Where(c => c.IsConflicted && c.Key != MetadataFieldConstants.MediaTypeField) // media_type handled separately
            .Select(c => c.Key)
            .ToList();

        if (conflictedFields.Count > 0 && !context.IsVault)
        {
            await _reviewItems.CreateMetadataConflictReviewItemAsync(
                assetId,
                scored.OverallConfidence,
                conflictedFields,
                ct).ConfigureAwait(false);
        }

        // Create AmbiguousMediaType review item when media type confidence is below threshold.
        if (mediaTypeNeedsReview && candidateList.Count > 0 && !context.IsVault)
        {
            var candidatesJson = JsonSerializer.Serialize(
                candidateList.Select(c => new
                {
                    type = c.Type.ToString(),
                    confidence = c.Confidence,
                    reason = c.Reason,
                }),
                JsonSerializerOptions.Default);

            await _reviewItems.CreateAmbiguousMediaTypeReviewItemAsync(
                assetId,
                candidateList[0].Confidence,
                candidatesJson,
                candidateList[0].Reason,
                ct).ConfigureAwait(false);
        }

        // Create RootWatchFolder review item when a file was dropped directly into any
        // configured source root with an ambiguous extension.
        if (mediaTypeResolution.RootWatchFolderReview && !context.IsVault)
        {
            await _reviewItems.CreateIngestionReviewItemAsync(
                assetId,
                ReviewTrigger.RootWatchFolder,
                candidateList.Count > 0 ? candidateList[0].Confidence : 0.0,
                mediaTypeResolution.RootWatchFolderDetail ?? "File dropped into a source root - please confirm the media type.",
                ct).ConfigureAwait(false);
        }

        // Enrich the candidate with resolved metadata.
        candidate.Metadata = IngestionClaims.BuildMetadataDict(scored);
        candidate.DetectedMediaType = resolvedMediaType;

        // Step 9b: create Collection ? Work ? Edition chain so the FK on media_assets
        // can be satisfied.  The factory reuses an existing Collection when a matching
        // display name is found; otherwise it creates a fresh chain.
        //
        // Books: siblings in one folder (the EPUB beside the AZW3) must resolve one at a time,
        // from "find the existing Work" through "register the asset" (the lookup reads registered
        // assets), otherwise both create a Work. The folder lock covers exactly that span.
        //
        // Films: two cuts or qualities of one film arriving together must not both start a new film, so the
        // film's own key (title and year) is locked over the same span.
        var folderLock = await _concurrencyGuard
            .AcquireChainLockAsync(resolvedMediaType, candidate.Path, candidate.Metadata, ct)
            .ConfigureAwait(false);
        Guid editionId;
        MediaAsset asset;
        bool inserted;
        using (folderLock)
        {
            editionId = await _chainFactory.EnsureEntityChainAsync(
                resolvedMediaType,
                FilmEditionLabels.WithLibrary(candidate.Metadata, context.Library?.Id),
                candidate.Path,
                ct).ConfigureAwait(false);

            await _ops.SafeActivityLogAsync(new Domain.Entities.SystemActivityEntry
            {
                ActionType = Domain.Constants.SystemActionType.EntityChainCreated,
                EntityId = assetId,
                EntityType = "MediaAsset",
                Detail = $"Catalogue entry created for \"{candidate.Metadata?.GetValueOrDefault(MetadataFieldConstants.Title, "Unknown") ?? "Unknown"}\"",
                ChangesJson = JsonSerializer.Serialize(new
                {
                    title = candidate.Metadata?.GetValueOrDefault(MetadataFieldConstants.Title),
                    author = candidate.Metadata?.GetValueOrDefault(MetadataFieldConstants.Author),
                    media_type = resolvedMediaType.ToString(),
                    edition_id = editionId.ToString(),
                }),
            }, ct).ConfigureAwait(false);

            // Step 10: insert asset.
            asset = new MediaAsset
            {
                Id = assetId,
                EditionId = editionId,
                ContentHash = hash.Hex,
                FilePathRoot = candidate.Path,
                LibraryId = context.Library?.Id,
                Status = AssetStatus.Normal,
            };

            inserted = await _assetRepo.InsertAsync(asset, ct).ConfigureAwait(false);
        }

        if (!inserted)
        {
            // Race: another thread inserted the same hash concurrently.
            _logger.LogDebug("Asset already inserted by concurrent task: {Hash}", hash.Hex[..12]);
            await _ops.CompleteOperationAsync(durableOperation, "duplicate_race", ct).ConfigureAwait(false);
            context.Complete();
            return;
        }

        await _playback.InspectPlaybackAsync(asset, ct).ConfigureAwait(false);

        if (resolvedMediaType == MediaType.Videos)
        {
            await _videoReader.RecordPlacementAsync(assetId, candidate.Metadata, ct).ConfigureAwait(false);
        }

        if (context.IsVault && _vaultHook is not null && context.Library?.Id is { } vaultLibraryId)
        {
            // The Vault's own path (WP12): the still frame, the lookup and a quiet activity line. It raises no review item, no event and
            // no notification, and a lookup that fails never fails ingestion.
            try
            {
                await _vaultHook.OnFileRegisteredAsync(
                    new VaultRegisteredFile(assetId, vaultLibraryId, candidate.Path, context.VaultStill?.Bytes, context.VaultStill?.MimeType), ct)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning("The Vault step for a newly registered file failed ({Type}); the file stays registered", ex.GetType().Name);
            }
        }

        var resolvedTitle = context.ResolvedTitle = candidate.Metadata?.GetValueOrDefault(MetadataFieldConstants.Title, "Unknown") ?? "Unknown";
        var resolvedAuthor = context.ResolvedAuthor = candidate.Metadata?.GetValueOrDefault(MetadataFieldConstants.Author, string.Empty) ?? string.Empty;

        try
        {
            await _ingestionLog.UpdateStatusAsync(
                logEntryId,
                "registered",
                mediaType: resolvedMediaType.ToString(),
                detectedTitle: resolvedTitle,
                mediaAssetId: assetId,
                ct: ct).ConfigureAwait(false);
            await _ops.PublishItemProgressAsync(
                candidate,
                logEntryId,
                "registered",
                70,
                false,
                ct,
                assetId,
                resolvedTitle,
                resolvedMediaType.ToString()).ConfigureAwait(false);
        }
        catch (Exception ex) { _logger.LogDebug(ex, "Ingestion log update failed — continuing"); }
        await _ops.AttachOperationAssetAsync(durableOperation, assetId, ct).ConfigureAwait(false);
        await _ops.UpdateOperationStageAsync(durableOperation, MediaOperationStage.Registered, 70, "Asset registered.", ct, new { asset_id = assetId, media_type = resolvedMediaType.ToString() }).ConfigureAwait(false);
        if (_scoreStageDependencies.CapabilityPlanner is not null)
        {
            await _scoreStageDependencies.CapabilityPlanner.EnsureForAssetAsync(assetId, "asset", resolvedMediaType.ToString(), ct).ConfigureAwait(false);
        }

        _logger.LogInformation(
            "Ingested [{Type}] '{Title}' (confidence={Confidence:P0}, hash={Hash})",
            resolvedMediaType, resolvedTitle, scored.OverallConfidence, hash.Hex[..12]);

        // Log to activity ledger so the Activity tab shows what was ingested and matched.
        string authorPart = string.IsNullOrWhiteSpace(resolvedAuthor) ? string.Empty : $" by {resolvedAuthor}";

        // Build structured JSON for the rich match card in the Dashboard.
        var resolvedYear = candidate.Metadata?.GetValueOrDefault(MetadataFieldConstants.Year, string.Empty) ?? string.Empty;
        var resolvedDescription = candidate.Metadata?.GetValueOrDefault(MetadataFieldConstants.Description, string.Empty) ?? string.Empty;
        var richJson = JsonSerializer.Serialize(new
        {
            title = resolvedTitle,
            author = resolvedAuthor,
            year = resolvedYear,
            media_type = resolvedMediaType.ToString(),
            confidence = scored.OverallConfidence,
            source_file = Path.GetFileName(candidate.Path),
            description = resolvedDescription,
            entity_id = assetId.ToString(),
        });

        // Demoted from activity ledger to debug log (Phase 5 — activity consolidation).
        // The consolidated MediaAdded event is created at the end of the hydration pipeline.
        _logger.LogDebug(
            "FileDetected — \"{Title}\"{Author} ({Confidence:P0})",
            resolvedTitle, authorPart, scored.OverallConfidence);

        await _ops.SafePublishAsync(SignalREvents.IngestionCompleted, new IngestionCompletedEvent(
            candidate.Path,
            resolvedMediaType.ToString(),
            DateTimeOffset.UtcNow), ct).ConfigureAwait(false);
    }
}
