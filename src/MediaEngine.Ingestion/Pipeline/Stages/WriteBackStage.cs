using System.Text.Json;
using MediaEngine.Domain;
using MediaEngine.Domain.Authorization;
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
using MediaEngine.Intelligence.Models;
using MediaEngine.Processors;
using MediaEngine.Processors.Contracts;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using static MediaEngine.Ingestion.Pipeline.IngestionConstants;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>The sixth step: keeps the file's own cover and queues the safe in-library write-back.</summary>
public sealed class WriteBackStage
{
    private readonly ICanonicalValueRepository _canonicalRepo;
    private readonly ConcurrencyGuard _concurrencyGuard;
    private readonly ILibraryFolderResolver _libraryFolderResolver;
    private readonly ILogger<IngestionEngine> _logger;
    private readonly IngestionOptions _options;
    private readonly ISourceMutationPolicyGate _sourceMutationPolicyGate;
    private readonly WriteBackStageDependencies _writeBackStageDependencies;
    private readonly IngestionOperations _ops;

    public WriteBackStage(
        ICanonicalValueRepository canonicalRepo,
        ConcurrencyGuard concurrencyGuard,
        ILibraryFolderResolver libraryFolderResolver,
        ILogger<IngestionEngine> logger,
        IOptions<IngestionOptions> options,
        ISourceMutationPolicyGate sourceMutationPolicyGate,
        WriteBackStageDependencies writeBackStageDependencies,
        IngestionOperations ops)
    {
        _canonicalRepo = canonicalRepo;
        _concurrencyGuard = concurrencyGuard;
        _libraryFolderResolver = libraryFolderResolver;
        _logger = logger;
        _options = options.Value;
        _sourceMutationPolicyGate = sourceMutationPolicyGate;
        _writeBackStageDependencies = writeBackStageDependencies;
        _ops = ops;
    }

    internal async Task RunWriteBackStageAsync(IngestionPipelineContext context, CancellationToken ct)
    {
        var candidate = context.Candidate;
        var assetId = context.AssetId;
        var result = context.ProcessorResult!;
        var resolvedTitle = context.ResolvedTitle;
        var currentPath = context.CurrentPath;
        // Step 11b: persist the cover into the central asset store. Embedded art always wins;
        // the sibling folder image (cover.jpg, folder.jpg, ...) is only used when no picture is embedded.
        var hasEmbeddedCover = result.CoverImage is { Length: > 0 };
        var coverBytes = hasEmbeddedCover ? result.CoverImage : context.FolderCover?.Bytes;
        var coverMimeType = hasEmbeddedCover ? result.CoverImageMimeType : context.FolderCover?.MimeType;
        var coverSource = hasEmbeddedCover ? CoverSourceEmbedded : CoverSourceFolder;
        if (!context.IsVault
            && _writeBackStageDependencies.EntityAssetRepository is not null
            && _writeBackStageDependencies.AssetPathService is not null
            && coverBytes is { Length: > 0 })
        {
            try
            {
                var (ownerEntityId, isSharedCoverOwner) = await ResolveEmbeddedCoverOwnerAsync(assetId, ct).ConfigureAwait(false);

                // Several files (e.g. the tracks of one album or audiobook) resolve to the same owner and the same
                // variant path, so the whole read-check-write-upsert-reconcile sequence is serialised per owner.
                using var ownerLock = await _concurrencyGuard.AcquireArtworkOwnerLockAsync(ownerEntityId, ct).ConfigureAwait(false);

                var existingAssets = await _writeBackStageDependencies.EntityAssetRepository.GetByEntityAsync(ownerEntityId.ToString(), "CoverArt", ct)
                    .ConfigureAwait(false);
                var preferredUserOverride = existingAssets.FirstOrDefault(asset => asset.IsPreferred && asset.IsUserOverride);
                if (preferredUserOverride is not null)
                {
                    _logger.LogDebug(
                        "Skipping embedded cover persistence for {AssetId} because owner {OwnerEntityId} already has a user-selected cover",
                        assetId,
                        ownerEntityId);
                }
                else
                {
                    var existingLocalCover = existingAssets.FirstOrDefault(asset =>
                        string.Equals(asset.SourceProvider, CoverSourceEmbedded, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(asset.SourceProvider, "local_processor", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(asset.SourceProvider, CoverSourceFolder, StringComparison.OrdinalIgnoreCase));

                    if (KeepsFirstSharedLocalCover(existingLocalCover, coverSource, isSharedCoverOwner)
                        || await IsLocalCoverAlreadyPersistedAsync(existingLocalCover, coverSource, coverBytes, ct).ConfigureAwait(false))
                    {
                        _logger.LogDebug(
                            "Skipping {CoverSource} cover persistence for {AssetId}: owner {OwnerEntityId} already has this cover",
                            coverSource,
                            assetId,
                            ownerEntityId);
                    }
                    else
                    {
                        var coverVariantId = existingLocalCover?.Id ?? Guid.NewGuid();
                        var coverPath = _writeBackStageDependencies.AssetPathService.GetCentralAssetPath(
                            "Work",
                            ownerEntityId,
                            "CoverArt",
                            coverVariantId,
                            InferArtworkExtension(coverMimeType));
                        var coverFolder = Path.GetDirectoryName(coverPath) ?? string.Empty;
                        AssetPathService.EnsureDirectory(coverPath);

                        await BoundedHttpContent.WriteFileAtomicallyAsync(coverPath, coverBytes, ct).ConfigureAwait(false);

                        var storedAsset = existingLocalCover ?? new EntityAsset
                        {
                            Id = coverVariantId,
                            EntityId = ownerEntityId.ToString(),
                            EntityType = "Work",
                            AssetTypeValue = "CoverArt",
                            AssetClassValue = "Artwork",
                            StorageLocationValue = "Central",
                            OwnerScope = "Work",
                            CreatedAt = DateTimeOffset.UtcNow,
                        };

                        storedAsset.ImageUrl = $"/stream/artwork/{coverVariantId}";
                        storedAsset.LocalImagePath = coverPath;
                        storedAsset.SourceProvider = coverSource;
                        storedAsset.IsPreferred = true;
                        storedAsset.IsUserOverride = false;
                        storedAsset.IsLocallyExported = false;
                        storedAsset.IsPreferredExported = false;
                        ArtworkVariantHelper.StampMetadataAndRenditions(storedAsset, _writeBackStageDependencies.AssetPathService);

                        await _writeBackStageDependencies.EntityAssetRepository.UpsertAsync(storedAsset, ct).ConfigureAwait(false);
                        await _writeBackStageDependencies.EntityAssetRepository.SetPreferredAsync(storedAsset.Id, ct).ConfigureAwait(false);
                        await _canonicalRepo.UpsertBatchAsync(
                            [
                                .. ArtworkCanonicalHelper.CreatePreferredAssetCanonicals(
                                    ownerEntityId,
                                    storedAsset,
                                    DateTimeOffset.UtcNow),
                                .. ArtworkCanonicalHelper.CreateFlags(
                                    ownerEntityId,
                                    coverState: "present",
                                    coverSource: coverSource,
                                    heroState: "missing",
                                    lastScoredAt: DateTimeOffset.UtcNow,
                                    settled: true),
                            ],
                            ct).ConfigureAwait(false);

                        if (_writeBackStageDependencies.AssetExportService is not null)
                        {
                            await _writeBackStageDependencies.AssetExportService.ReconcileArtworkAsync(
                                storedAsset.EntityId,
                                storedAsset.EntityType,
                                storedAsset.AssetTypeValue,
                                ct).ConfigureAwait(false);
                        }

                        await _ops.SafeActivityLogAsync(new Domain.Entities.SystemActivityEntry
                        {
                            ActionType = Domain.Constants.SystemActionType.CoverArtSaved,
                            EntityId = assetId,
                            EntityType = "MediaAsset",
                            CollectionName = resolvedTitle,
                            ChangesJson = JsonSerializer.Serialize(new
                            {
                                cover_size_bytes = coverBytes.Length,
                                cover_source = coverSource,
                                filename = Path.GetFileName(coverPath),
                                folder = coverFolder,
                                location = "central_asset_store",
                                owner_entity_id = ownerEntityId,
                            }),
                            Detail = $"Cover art saved ({coverBytes.Length / 1024} KB)",
                        }, ct).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to persist {CoverSource} cover art for {Path}", coverSource, currentPath);
            }
        }

        // A frame taken from the video is also the video's own picture (issue 997), so its details page, rows, editor header, Needs Review
        // row and Continue tile have one to show; the folder's cover above stays what a collection of videos is drawn with.
        if (!context.IsVault
            && context.FolderCoverIsGeneratedFrame
            && context.FolderCover is { Bytes.Length: > 0 } frame
            && _writeBackStageDependencies.EntityAssetRepository is { } frameAssets
            && _writeBackStageDependencies.AssetPathService is { } framePaths
            && _writeBackStageDependencies.WorkRepository is { } frameWorks)
        {
            try
            {
                var lineage = await frameWorks.GetLineageByAssetAsync(assetId, ct).ConfigureAwait(false);
                var ownWorkId = lineage?.TargetForSelfScope ?? Guid.Empty;
                if (ownWorkId != Guid.Empty)
                {
                    await new GeneratedVideoStillWriter(frameAssets, _canonicalRepo, framePaths, _logger)
                        .SaveAsync(ownWorkId, frame.Bytes, ct).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Video frame step: the frame for {Path} could not be saved as the video's picture", currentPath);
            }
        }

        // Step 12: write-back. Nothing is written into the file now (batched write-back D1): a file in a library folder whose source
        // policy allows tag write-back goes on the durable write list, and the scheduled run writes its tags (and, where switched on,
        // its embedded cover) from Library's values at that moment, which is also after the retail match and Wikidata bridge have
        // improved them. The run records the file's new fingerprint, so the watcher does not take its own write for a change.
        var effectiveLibraryRoot = !string.IsNullOrWhiteSpace(context.Library?.LibraryRoot)
            ? context.Library.LibraryRoot
            : _options.LibraryRoot;
        bool fileIsInLibrary = context.FileIsInLibrary = !string.IsNullOrWhiteSpace(effectiveLibraryRoot)
            && currentPath.StartsWith(effectiveLibraryRoot, StringComparison.OrdinalIgnoreCase);
        List<string> tagsWritten = context.TagsWritten = [];
        bool coverWritten = context.CoverWritten = false;
        try
        {
            var resolvedSource = _libraryFolderResolver.ResolveSourceForPath(currentPath);
            var writebackAllowed = resolvedSource is not null
                && _sourceMutationPolicyGate.Evaluate(new SourceMutationRequest
                {
                    Source = FileSourceMutationPolicyFactory.Create(
                        resolvedSource.Library,
                        resolvedSource.Source),
                    Mutation = SourceMutationKind.MetadataWriteback,
                    Path = currentPath,
                }).Allowed;

            if (_options.WriteBack && fileIsInLibrary && writebackAllowed && candidate.Metadata is not null
                && _writeBackStageDependencies.FileWriteQueue is { } fileWrites)
            {
                await fileWrites.EnqueueAssetAsync(assetId, "auto_match", ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            // Identity-job creation historically preceded write-back. Defer the
            // failure until that durable job exists, then preserve the original
            // terminal failure behavior.
            context.DeferredWriteBackFailure = ex;
        }

        context.TagsWritten = tagsWritten;
        context.CoverWritten = coverWritten;

    }

    private async Task<Guid> ResolveArtworkOwnerEntityIdAsync(Guid assetId, CancellationToken ct)
    {
        if (_writeBackStageDependencies.WorkRepository is null)
        {
            return assetId;
        }

        var lineage = await _writeBackStageDependencies.WorkRepository.GetLineageByAssetAsync(assetId, ct).ConfigureAwait(false);
        return lineage?.TargetForParentScope ?? assetId;
    }

    private async Task<(Guid OwnerEntityId, bool IsSharedByManyFiles)> ResolveEmbeddedCoverOwnerAsync(Guid assetId, CancellationToken ct)
    {
        if (_writeBackStageDependencies.WorkRepository is null)
        {
            return (assetId, false);
        }

        var lineage = await _writeBackStageDependencies.WorkRepository.GetLineageByAssetAsync(assetId, ct).ConfigureAwait(false);
        if (lineage is null)
        {
            return (assetId, false);
        }

        var owner = lineage.MediaType switch
        {
            MediaType.Books or MediaType.Audiobooks or MediaType.Comics => lineage.TargetForSelfScope,
            _ => lineage.TargetForParentScope,
        };

        // Album tracks and audiobook parts share one cover owner; the first local cover found
        // keeps the cover stable instead of flipping to whichever file was written last.
        return (owner, lineage.MediaType is MediaType.Music or MediaType.Audiobooks);
    }

    /// <summary>
    /// True when a shared owner (album or multi-part audiobook) already has a preferred, on-disk
    /// local cover that a sibling file must not replace. An embedded cover still replaces a folder image.
    /// </summary>
    private static bool KeepsFirstSharedLocalCover(EntityAsset? existing, string newSource, bool isSharedByManyFiles)
    {
        if (!isSharedByManyFiles
            || existing is null
            || !existing.IsPreferred
            || string.IsNullOrWhiteSpace(existing.LocalImagePath)
            || !File.Exists(existing.LocalImagePath))
        {
            return false;
        }

        var existingIsFolder = string.Equals(existing.SourceProvider, CoverSourceFolder, StringComparison.OrdinalIgnoreCase);
        var newIsEmbedded = string.Equals(newSource, CoverSourceEmbedded, StringComparison.OrdinalIgnoreCase);
        return !(existingIsFolder && newIsEmbedded);
    }

    /// <summary>
    /// True when the owner already has a preferred, on-disk local cover that makes rewriting unnecessary:
    /// either the same bytes from the same kind of source, or an embedded cover when only a folder image is on offer
    /// (embedded art always wins over a folder image).
    /// </summary>
    private static async Task<bool> IsLocalCoverAlreadyPersistedAsync(
        EntityAsset? existing,
        string newSource,
        byte[] newBytes,
        CancellationToken ct)
    {
        if (existing is null || !existing.IsPreferred || string.IsNullOrWhiteSpace(existing.LocalImagePath))
        {
            return false;
        }

        var existingFile = new FileInfo(existing.LocalImagePath);
        if (!existingFile.Exists)
        {
            return false;
        }

        var existingIsFolder = string.Equals(existing.SourceProvider, CoverSourceFolder, StringComparison.OrdinalIgnoreCase);
        var newIsFolder = string.Equals(newSource, CoverSourceFolder, StringComparison.OrdinalIgnoreCase);
        if (newIsFolder && !existingIsFolder)
        {
            return true;
        }

        if (existingIsFolder != newIsFolder || existingFile.Length != newBytes.Length)
        {
            return false;
        }

        var existingBytes = await File.ReadAllBytesAsync(existing.LocalImagePath, ct).ConfigureAwait(false);
        return existingBytes.AsSpan().SequenceEqual(newBytes);
    }

    private static string InferArtworkExtension(string? contentType) =>
        string.Equals(contentType, "image/png", StringComparison.OrdinalIgnoreCase)
            ? ".png"
            : ".jpg";
}
