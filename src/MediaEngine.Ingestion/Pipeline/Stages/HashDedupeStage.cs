using System.Text.Json;
using MediaEngine.Domain;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Capabilities;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Ingestion;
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

/// <summary>The second step: fingerprints the file and decides whether it is new, a copy of one already in the library, or one it already knows.</summary>
public sealed class HashDedupeStage
{
    private readonly IMediaAssetRepository _assetRepo;
    private readonly IIdentityJobRepository _identityJobRepo;
    private readonly IIngestionLogRepository _ingestionLog;
    private readonly IIngestionLogScribe _ingestionLogScribe;
    private readonly ILogger<IngestionEngine> _logger;
    private readonly ConcurrencyGuard _concurrencyGuard;
    private readonly IngestionOperations _ops;
    private readonly IngestionFileMaintenance _fileMaintenance;
    private readonly ExistingAssetRefresher _refresher;
    private readonly PlaybackInspectionStep _playback;
    private readonly ExistingFileReorganizer _reorganizer;
    private readonly DuplicateFileHandler _duplicates;

    public HashDedupeStage(
        IMediaAssetRepository assetRepo,
        IIdentityJobRepository identityJobRepo,
        IIngestionLogRepository ingestionLog,
        IIngestionLogScribe ingestionLogScribe,
        ILogger<IngestionEngine> logger,
        ConcurrencyGuard concurrencyGuard,
        IngestionOperations ops,
        IngestionFileMaintenance fileMaintenance,
        ExistingAssetRefresher refresher,
        PlaybackInspectionStep playback,
        ExistingFileReorganizer reorganizer,
        DuplicateFileHandler duplicates)
    {
        _assetRepo = assetRepo;
        _identityJobRepo = identityJobRepo;
        _ingestionLog = ingestionLog;
        _ingestionLogScribe = ingestionLogScribe;
        _logger = logger;
        _concurrencyGuard = concurrencyGuard;
        _ops = ops;
        _fileMaintenance = fileMaintenance;
        _refresher = refresher;
        _playback = playback;
        _reorganizer = reorganizer;
        _duplicates = duplicates;
    }

    internal async Task RunHashAndDedupeStageAsync(IngestionPipelineContext context, CancellationToken ct)
    {
        var candidate = context.Candidate;
        var durableOperation = context.DurableOperation;
        var logEntryId = context.LogEntryId;
        // Step 4: hash.
        await _ops.UpdateOperationStageAsync(durableOperation, MediaOperationStage.Hashing, 10, "Hashing file.", ct).ConfigureAwait(false);
        var hashLookup = await _fileMaintenance.ComputeHashWithCacheAsync(candidate.Path, ct).ConfigureAwait(false);
        var hash = context.Hash = hashLookup.Hash;
        await _ops.UpdateOperationStageAsync(
            durableOperation,
            MediaOperationStage.Hashing,
            15,
            hashLookup.CacheHit ? "Hash cache hit." : "Hash complete.",
            ct,
            new { hash = hash.Hex, bytes = hash.FileSize, cache_hit = hashLookup.CacheHit }).ConfigureAwait(false);

        _logger.LogInformation(
            "Fingerprinted \"{FileName}\" — sha256={HashPrefix}… ({SizeKB:F1} KB)",
            Path.GetFileName(candidate.Path), hash.Hex[..8], hash.FileSize / 1024.0);

        await _ops.SafeActivityLogAsync(new Domain.Entities.SystemActivityEntry
        {
            ActionType = Domain.Constants.SystemActionType.FileHashed,
            EntityType = "MediaAsset",
            Detail = $"Fingerprinted {Path.GetFileName(candidate.Path)}: {hash.Hex[..12]}... ({hash.FileSize / 1024.0:F1} KB)",
            ChangesJson = JsonSerializer.Serialize(new
            {
                hash_prefix = hash.Hex[..12],
                full_hash = hash.Hex,
                file_size_kb = Math.Round(hash.FileSize / 1024.0, 1),
                elapsed_ms = (long)hash.Elapsed.TotalMilliseconds,
                filename = Path.GetFileName(candidate.Path),
            }),
        }, ct).ConfigureAwait(false);

        // Lifecycle log: hashing complete.
        await _ingestionLogScribe.UpdateStatusAsync(
            candidate,
            logEntryId,
            "hashing",
            15,
            false,
            ct,
            contentHash: hash.Hex,
            quiet: context.IsVault).ConfigureAwait(false);

        // Step 5: duplicate check. A file already ingested but still in the Watch Folder is organized now, as providers may have
        // enriched it since. The hash lock covers the check, DB insert and organization so identical files arriving together
        // cannot race (the DB also uses INSERT OR IGNORE on content_hash as defense in depth).
        var hashLock = context.HashLock = _concurrencyGuard.GetHashLock(hash.Hex);
        await hashLock.WaitAsync(ct).ConfigureAwait(false);
        var duplicate = await _duplicates.ResolveDuplicateAsync(candidate, hash.Hex, ct).ConfigureAwait(false);
        var existing = duplicate.ExistingAsset;
        if (existing is not null && await _duplicates.WaitForUnreachableOriginalAsync(duplicate, candidate, durableOperation, ct).ConfigureAwait(false))
        {
            context.Complete();
            return;
        }

        if (existing is not null)
        {
            // If the original file no longer exists, clean up the orphaned record
            // and all associated filesystem artifacts, then fall through to process
            // this file as a brand new asset.
            if (duplicate.Kind == DuplicateResolutionKind.OrphanedExisting)
            {
                await _reorganizer.CleanStagedAssetAsync(existing, ct).ConfigureAwait(false);
                // Fall through — process as new asset below.
            }
            else
            {
                if (duplicate.Kind == DuplicateResolutionKind.DuplicateDifferentPath)
                {
                    await _duplicates.HandleTrueDuplicateAsync(candidate, existing, hash, logEntryId, durableOperation, ct).ConfigureAwait(false);

                    context.Complete();
                    return;
                }

                // Same-path re-detection: attempt re-organization (file may have been
                // enriched since first scan).
                var contentChanged = !string.Equals(existing.ContentHash, hash.Hex, StringComparison.OrdinalIgnoreCase);
                // Registration and identity enqueue are separate durable writes. A restart
                // between them must repair the missing job even when the file is unchanged.
                var missingIdentityJob = context.Library?.BypassesExternalIdentity != true
                    && await _identityJobRepo.GetByEntityAsync(existing.Id, ct).ConfigureAwait(false) is null;
                var metadataRefreshed = false;
                if (contentChanged || missingIdentityJob)
                {
                    metadataRefreshed = await _refresher.RefreshExistingAssetMetadataAsync(
                        existing,
                        candidate.Path,
                        ct,
                        queueIdentityRefresh: context.Library?.BypassesExternalIdentity != true).ConfigureAwait(false);

                    if (missingIdentityJob && !metadataRefreshed)
                    {
                        throw new InvalidOperationException($"Could not recover identity enqueue for registered asset {existing.Id}.");
                    }

                    if (metadataRefreshed)
                    {
                        var hashUpdated = await _assetRepo.UpdateContentHashAsync(existing.Id, hash.Hex, ct)
                            .ConfigureAwait(false);
                        if (hashUpdated)
                        {
                            existing.ContentHash = hash.Hex;
                            await _playback.InspectPlaybackAsync(existing, ct).ConfigureAwait(false);
                            _logger.LogInformation(
                                "Re-read local metadata and updated content hash for same-path asset {AssetId}: {OldHash} -> {NewHash}",
                                existing.Id,
                                existing.ContentHash.Length >= 12 ? existing.ContentHash[..12] : existing.ContentHash,
                                hash.Hex[..12]);
                        }
                        else
                        {
                            _logger.LogWarning(
                                "Could not update content hash for same-path asset {AssetId}; hash {Hash} already belongs to another asset",
                                existing.Id,
                                hash.Hex[..12]);
                        }
                    }
                }

                await _reorganizer.TryReorganizeExistingAsync(existing, candidate.Path, ct)
                    .ConfigureAwait(false);
                try
                {
                    await _ingestionLog.UpdateStatusAsync(
                        logEntryId,
                        "same_path_redetected",
                        contentHash: hash.Hex,
                        mediaAssetId: existing.Id,
                        errorDetail: missingIdentityJob && metadataRefreshed
                            ? "Recovered the missing identity job for an already registered file."
                            : metadataRefreshed
                            ? "The tracked file changed in place. Local metadata was re-read and identity enrichment was queued."
                            : contentChanged
                                ? "The tracked file changed in place, but local metadata could not be re-read. The previous metadata and hash were preserved for retry."
                                : "The file is already tracked at this path, so no duplicate library item was created.",
                        ct: ct).ConfigureAwait(false);
                    await _ops.PublishItemProgressAsync(
                        candidate,
                        logEntryId,
                        "same_path_redetected",
                        100,
                        true,
                        ct,
                        existing.Id).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Ingestion same-path log update failed - continuing");
                }
                await _ops.AttachOperationAssetAsync(durableOperation, existing.Id, ct).ConfigureAwait(false);
                // Only a file the Library already had, unchanged, is "seen again". A file replaced in place with new
                // content, or one whose identity job was put back, did real work and counts as found.
                var summary = missingIdentityJob
                    ? IngestionResultSummaries.IdentityRecovered
                    : contentChanged
                        ? IngestionResultSummaries.ContentChanged
                        : IngestionResultSummaries.SamePathRedetected;
                await _ops.CompleteOperationAsync(durableOperation, summary, ct).ConfigureAwait(false);
                context.Complete();
                return;
            }
        }

    }
}
