using System.Text.Json;
using MediaEngine.Domain;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Providers.Contracts;
using Microsoft.Extensions.Logging;
using static MediaEngine.Ingestion.Pipeline.IngestionConstants;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>The last step: creates the durable identity job that starts the retail match, and marks a YouTube file with no ID.</summary>
public sealed class IdentityJobStage
{
    private readonly IMediaAssetRepository _assetRepo;
    private readonly IIdentityJobRepository _identityJobRepo;
    private readonly IdentityJobStageDependencies _identityStageDependencies;
    private readonly IIngestionLogRepository _ingestionLog;
    private readonly ILogger<IngestionEngine> _logger;
    private readonly IngestionOperations _ops;
    private readonly VideoHints _hints;

    public IdentityJobStage(
        IMediaAssetRepository assetRepo,
        IIdentityJobRepository identityJobRepo,
        IdentityJobStageDependencies identityStageDependencies,
        IIngestionLogRepository ingestionLog,
        ILogger<IngestionEngine> logger,
        IngestionOperations ops,
        VideoHints hints)
    {
        _assetRepo = assetRepo;
        _identityJobRepo = identityJobRepo;
        _identityStageDependencies = identityStageDependencies;
        _ingestionLog = ingestionLog;
        _logger = logger;
        _ops = ops;
        _hints = hints;
    }

    internal async Task RunIdentityJobStageAsync(IngestionPipelineContext context, CancellationToken ct)
    {
        var candidate = context.Candidate;
        var durableOperation = context.DurableOperation;
        var logEntryId = context.LogEntryId;
        var pipelineStopwatch = context.PipelineStopwatch!;
        var hash = context.Hash!;
        var assetId = context.AssetId;
        var scored = context.Scored!;
        var resolvedMediaType = context.ResolvedMediaType;
        var resolvedTitle = context.ResolvedTitle;
        var resolvedAuthor = context.ResolvedAuthor;
        var currentPath = context.CurrentPath;
        var fileIsInLibrary = context.FileIsInLibrary;
        var tagsWritten = context.TagsWritten;
        var coverWritten = context.CoverWritten;
        var bypassesExternalIdentity = context.BypassesExternalIdentity;
        // Phase 9 pipeline: enqueue non-blocking three-stage hydration pipeline.
        // IMPORTANT: placed AFTER the organization gate so that any LowConfidence review
        // item created above already exists in the database before the hydration pipeline's
        // TryAutoResolveAndOrganizeAsync runs. This prevents a race condition where the
        // hydration pipeline resolves before the review item is even written, leaving a
        // stale review item in the queue for a file that was successfully organized.
        if (!bypassesExternalIdentity)
        {
            var identityJobCt = context.DeferredWriteBackFailure is OperationCanceledException
                ? CancellationToken.None
                : ct;

            // A fix a restored backup kept for this exact file (its fingerprint) goes in before any guess is made (backup spec D23). A locked
            // match is already the person's link, so the bridge keeps it; the retail match still runs (it supplies cover art and display text).
            // A Series, episode or move whose target is not in the Library yet is put off and tried again after hydration (KeptFixRetryService).
            if (_identityStageDependencies.KeptFixes is { } applier)
            {
                await applier.ApplyAsync(assetId, hash.Hex, identityJobCt).ConfigureAwait(false);
            }

            await _identityJobRepo.CreateAsync(new Domain.Entities.IdentityJob
            {
                EntityId = assetId,
                EntityType = EntityType.MediaAsset.ToString(),
                MediaType = resolvedMediaType.ToString(),
                Pass = "Quick",
            }, identityJobCt).ConfigureAwait(false);
            await _assetRepo.MarkPresentedAsync(assetId, DateTimeOffset.UtcNow, ct).ConfigureAwait(false);
            _identityStageDependencies.Signal?.Signal(IdentityPipelineSignalKind.Retail);

            _logger.LogInformation(
                "Identity job created for [{MediaType}] '{Title}'{AuthorPart} — queued for retail match ({AssetId12})",
                resolvedMediaType,
                resolvedTitle,
                string.IsNullOrWhiteSpace(resolvedAuthor) ? string.Empty : $" by {resolvedAuthor}",
                assetId.ToString("N")[..12]);

            try
            {
                await _ingestionLog.UpdateStatusAsync(
                    logEntryId,
                    "queued_identity",
                    mediaType: resolvedMediaType.ToString(),
                    mediaAssetId: assetId,
                    ct: ct).ConfigureAwait(false);
                await _ops.PublishItemProgressAsync(
                    candidate,
                    logEntryId,
                    "queued_identity",
                    80,
                    false,
                    ct,
                    assetId,
                    resolvedTitle,
                    resolvedMediaType.ToString()).ConfigureAwait(false);
            }
            catch (Exception ex) { _logger.LogDebug(ex, "Ingestion log update failed — continuing"); }
            await _ops.UpdateOperationStageAsync(durableOperation, MediaOperationStage.QueuedIdentity, 80, "Identity work queued.", ct, new { asset_id = assetId, media_type = resolvedMediaType.ToString() }).ConfigureAwait(false);

            await _ops.SafeActivityLogAsync(new Domain.Entities.SystemActivityEntry
            {
                ActionType = Domain.Constants.SystemActionType.HydrationEnqueued,
                EntityId = assetId,
                EntityType = "MediaAsset",
                CollectionName = resolvedTitle,
                ChangesJson = JsonSerializer.Serialize(new { entity_id = assetId.ToString(), media_type = resolvedMediaType.ToString() }),
                Detail = $"Queued for metadata enrichment ({resolvedMediaType})",
            }, ct).ConfigureAwait(false);
        }
        else
        {
            await _assetRepo.MarkPresentedAsync(assetId, DateTimeOffset.UtcNow, ct).ConfigureAwait(false);
            await _hints.MarkYoutubeFileWithoutIdUnmatchedAsync(context, ct).ConfigureAwait(false);

            try
            {
                await _ingestionLog.UpdateStatusAsync(
                    logEntryId,
                    "complete",
                    mediaType: resolvedMediaType.ToString(),
                    detectedTitle: resolvedTitle,
                    mediaAssetId: assetId,
                    ct: ct).ConfigureAwait(false);
                await _ops.PublishItemProgressAsync(
                    candidate,
                    logEntryId,
                    "complete",
                    100,
                    true,
                    ct,
                    assetId,
                    resolvedTitle,
                    resolvedMediaType.ToString()).ConfigureAwait(false);
            }
            catch (Exception ex) { _logger.LogDebug(ex, "Ingestion log update failed — continuing"); }

            _logger.LogInformation(
                "Local metadata policy completed [{MediaType}] '{Title}' without external identity providers ({AssetId12})",
                resolvedMediaType,
                resolvedTitle,
                assetId.ToString("N")[..12]);
        }

        // Phase 9: person enrichment is deferred to the hydration pipeline (Stage 1),
        // which has pen name detection logic.  Running it here causes a race condition:
        // the background MetadataHarvestingService would enrich "James S.A. Corey" with
        // a co-author's bio before the pipeline can detect it as a collective pseudonym.
        // HydrationPipelineService.ExtractPersonReferencesFromRawClaims handles person
        // creation, linking, and enrichment after pen name detection has run.

        if (context.DeferredWriteBackFailure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo
                .Capture(context.DeferredWriteBackFailure)
                .Throw();
        }

        // -- Phase 2 activity: FileIngested — fires after the full pipeline --
        // Summarises the outcome: organized, staged, or awaiting enrichment.
        // Rebuild richJson to include organization destination (PathUpdated is folded in).
        string? organizedTo = fileIsInLibrary ? currentPath
            : !string.Equals(currentPath, candidate.Path, StringComparison.Ordinal) ? "staging"
            : null;

        // Build per-field provenance so the Dashboard can show exactly
        // how each metadata field was matched and which source won.
        var fieldProvenance = scored.FieldScores
            .Where(f => !string.IsNullOrEmpty(f.WinningValue))
            .Select(f => new
            {
                field = f.Key,
                value = f.WinningValue,
                confidence = f.Confidence,
                source = f.WinningProviderId == LocalProcessorProviderId ? "embedded"
                            : f.WinningProviderId.HasValue ? "provider" : "unknown",
                provider_id = f.WinningProviderId?.ToString(),
                conflicted = f.IsConflicted,
            })
            .ToList();

        // Determine the primary match method for the summary.
        string matchMethod;
        var titleField = scored.FieldScores.FirstOrDefault(f => f.Key == MetadataFieldConstants.Title);
        if (titleField is not null && titleField.WinningProviderId == LocalProcessorProviderId)
        {
            matchMethod = "embedded_metadata";
        }
        else if (titleField is not null && titleField.WinningProviderId.HasValue)
        {
            matchMethod = "provider_match";
        }
        else
        {
            matchMethod = "filename_fallback";
        }

        var finalRichJson = JsonSerializer.Serialize(new
        {
            title = resolvedTitle,
            author = resolvedAuthor,
            year = candidate.Metadata?.GetValueOrDefault(MetadataFieldConstants.Year, string.Empty) ?? string.Empty,
            media_type = resolvedMediaType.ToString(),
            confidence = scored.OverallConfidence,
            source_file = Path.GetFileName(candidate.Path),
            source_path = candidate.Path,
            description = candidate.Metadata?.GetValueOrDefault(MetadataFieldConstants.Description, string.Empty) ?? string.Empty,
            entity_id = assetId.ToString(),
            organized_to = organizedTo,
            cover_url = fileIsInLibrary ? $"/stream/{assetId}/cover" : (string?)null,
            match_method = matchMethod,
            field_sources = fieldProvenance,
            tags_written = tagsWritten,
            cover_written = coverWritten,
        });

        // "Sent to review" is determined by the hydration pipeline, not at this stage.
        // Use "awaiting enrichment" for all staged files; the MediaAdded activity entry
        // written at the end of HydrationPipelineService carries the real outcome.
        string matchLabel = matchMethod switch
        {
            "embedded_metadata" => "matched from embedded tags",
            "provider_match" => "matched via provider",
            _ => "matched from filename",
        };
        string outcome = bypassesExternalIdentity
            ? $"Indexed locally — \"{resolvedTitle}\" ({matchLabel})"
            : fileIsInLibrary
            ? $"Ingested — \"{resolvedTitle}\" ({matchLabel}, {scored.OverallConfidence:P0}) ? Library"
            : $"Ingested — \"{resolvedTitle}\" ({matchLabel}, {scored.OverallConfidence:P0}) — awaiting enrichment";

        await _ops.SafeActivityLogAsync(new Domain.Entities.SystemActivityEntry
        {
            ActionType = Domain.Constants.SystemActionType.FileIngested,
            EntityId = assetId,
            EntityType = "MediaAsset",
            CollectionName = resolvedTitle,
            ChangesJson = finalRichJson,
            Detail = outcome,
        }, ct).ConfigureAwait(false);

        // -- Performance log --------------------------------------------------
        pipelineStopwatch.Stop();
        await _ops.CompleteOperationAsync(durableOperation, context.LocalFallback ? AwaitingSource : "ingestion completed", ct).ConfigureAwait(false);

        _logger.LogInformation(
            "[PERF] {FileName}: Total={TotalMs}ms Hash={HashMs}ms (type={MediaType}, confidence={Confidence:P0})",
            Path.GetFileName(candidate.Path),
            pipelineStopwatch.ElapsedMilliseconds,
            (long)hash.Elapsed.TotalMilliseconds,
            resolvedMediaType,
            scored.OverallConfidence);

    }
}
