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
using MediaEngine.Intelligence.Contracts;
using MediaEngine.Intelligence.Models;
using MediaEngine.Processors.Contracts;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using static MediaEngine.Ingestion.Pipeline.IngestionConstants;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>The fourth step: scores what was read, settles the media type and hands the file on to be registered.</summary>
public sealed class ScoreIdentifyStage
{
    private readonly IScoringEngine _scorer;
    private readonly ScoringConfiguration _scoringConfig;
    private readonly IMetadataClaimRepository _claimRepo;
    private readonly IEntityTimelineRepository _timelineRepo;
    private readonly IIngestionLogRepository _ingestionLog;
    private readonly IMediaTypeResolver _mediaTypeResolver;
    private readonly IImportFolderService _importFolders;
    private readonly ILogger<IngestionEngine> _logger;
    private readonly IngestionOperations _ops;
    private readonly ImportFolderRouting _importRouting;
    private readonly VideoHints _hints;
    private readonly CoverSelectionStep _cover;
    private readonly AssetRegistrationStep _registration;

    public ScoreIdentifyStage(
        IScoringEngine scorer,
        ScoringConfiguration scoringConfig,
        IMetadataClaimRepository claimRepo,
        IEntityTimelineRepository timelineRepo,
        IIngestionLogRepository ingestionLog,
        IMediaTypeResolver mediaTypeResolver,
        IImportFolderService importFolders,
        ILogger<IngestionEngine> logger,
        IngestionOperations ops,
        ImportFolderRouting importRouting,
        VideoHints hints,
        CoverSelectionStep cover,
        AssetRegistrationStep registration)
    {
        _scorer = scorer;
        _scoringConfig = scoringConfig;
        _claimRepo = claimRepo;
        _timelineRepo = timelineRepo;
        _ingestionLog = ingestionLog;
        _mediaTypeResolver = mediaTypeResolver;
        _importFolders = importFolders;
        _logger = logger;
        _ops = ops;
        _importRouting = importRouting;
        _hints = hints;
        _cover = cover;
        _registration = registration;
    }

    internal async Task RunScoreAndIdentifyStageAsync(IngestionPipelineContext context, CancellationToken ct)
    {
        var candidate = context.Candidate;
        var durableOperation = context.DurableOperation;
        var logEntryId = context.LogEntryId;
        var hash = context.Hash!;
        var result = context.ProcessorResult!;
        result = await _hints.ApplyLocalHintsAsync(context, ct).ConfigureAwait(false);
        // Step 8: convert claims.
        var assetId = context.AssetId = Guid.NewGuid();
        var claims = context.Claims = IngestionClaims.BuildClaims(assetId, result);

        // History: file detected.
        await _ops.SafeActivityLogAsync(new SystemActivityEntry
        {
            ActionType = SystemActionType.FileDetected,
            EntityId = assetId,
            Detail = $"File detected in watch folder: {Path.GetFileName(candidate.Path)}",
        }, ct).ConfigureAwait(false);

        // History: metadata extracted.
        await _ops.SafeActivityLogAsync(new SystemActivityEntry
        {
            ActionType = "MetadataExtracted",
            EntityId = assetId,
            Detail = $"Metadata extracted — {result.Claims.Count} fields found",
        }, ct).ConfigureAwait(false);

        // -- Timeline: Stage 0 file_scanned event ----------------------------
        try
        {
            await _timelineRepo.InsertEventAsync(new EntityEvent
            {
                EntityId = assetId,
                EntityType = "Work",
                EventType = "file_scanned",
                Stage = 0,
                Trigger = "ingestion",
                ProviderId = LocalProcessorProviderId.ToString(),
                ProviderName = "local_processor",
                Confidence = result.Claims.Count > 0 ? 1.0 : 0.0,
                Detail = $"File scanned: {Path.GetFileName(candidate.Path)} — {result.Claims.Count} fields extracted ({result.DetectedType})",
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "Failed to write Stage 0 timeline event for \"{FileName}\" (asset {Id})",
                Path.GetFileName(candidate.Path), assetId);
        }

        await _ops.UpdateOperationStageAsync(durableOperation, MediaOperationStage.Scoring, 45, "Scoring extracted metadata.", ct).ConfigureAwait(false);

        // Step 9: score.
        // CategoryConfidencePrior: currently 0.0 (single WatchDirectory = general catch-all).
        // When Library Folders (config/libraries.json) are implemented, category-specific
        // folders will set +0.10 and multi-type folders +0.05.
        var scoringContext = new ScoringContext
        {
            EntityId = assetId,
            Claims = claims,
            ProviderWeights = new Dictionary<Guid, double>
            { [LocalProcessorProviderId] = 1.0 },
            Configuration = _scoringConfig,
            CategoryConfidencePrior = candidate.CategoryConfidencePrior,
            DetectedMediaType = result.DetectedType,
        };

        var scored = context.Scored = await _scorer.ScoreEntityAsync(scoringContext, ct).ConfigureAwait(false);

        // History: confidence scored.
        await _ops.SafeActivityLogAsync(new SystemActivityEntry
        {
            ActionType = "ConfidenceScored",
            EntityId = assetId,
            Detail = $"Confidence: {scored.OverallConfidence:P0} — Score: {scored.OverallConfidence:F2}",
        }, ct).ConfigureAwait(false);

        // Phase 9: persist claims (append-only; enables re-scoring on weight changes).
        await _claimRepo.InsertBatchAsync(claims, ct).ConfigureAwait(false);

        await _ops.SafeActivityLogAsync(new Domain.Entities.SystemActivityEntry
        {
            ActionType = Domain.Constants.SystemActionType.FileScored,
            EntityId = assetId,
            EntityType = "MediaAsset",
            Detail = $"Score: {scored.OverallConfidence:P0} across {scored.FieldScores.Count} fields",
            ChangesJson = JsonSerializer.Serialize(new
            {
                confidence = scored.OverallConfidence,
                field_count = scored.FieldScores.Count,
                conflicted = scored.FieldScores.Count(f => f.IsConflicted),
                fields = scored.FieldScores
                    .Where(f => !string.IsNullOrEmpty(f.WinningValue))
                    .Select(f => new { field = f.Key, value = f.WinningValue, confidence = f.Confidence, conflicted = f.IsConflicted })
                    .ToList(),
            }),
        }, ct).ConfigureAwait(false);

        // Lifecycle log: scored.
        var detectedTitle = scored.FieldScores
            .FirstOrDefault(f => f.Key.Equals(MetadataFieldConstants.Title, StringComparison.OrdinalIgnoreCase))?.WinningValue;
        try
        {
            await _ingestionLog.UpdateStatusAsync(logEntryId, "scored",
            confidenceScore: scored.OverallConfidence,
            detectedTitle: detectedTitle,
            ct: ct).ConfigureAwait(false);
        }
        catch (Exception ex) { _logger.LogDebug(ex, "Ingestion log update failed — continuing"); }

        await _ops.PublishItemProgressAsync(candidate, logEntryId, "scored", 55, false, ct).ConfigureAwait(false);
        await _ops.UpdateOperationStageAsync(durableOperation, MediaOperationStage.Scoring, 55, "Scoring complete.", ct, new { confidence = scored.OverallConfidence }).ConfigureAwait(false);

        // Phase 9: persist canonical values (current winning metadata for this asset).
        // Phase B: also persist the IsConflicted flag from the scoring engine so
        // the Dashboard can surface unresolved metadata disagreements.
        var canonicals = scored.FieldScores
            .Where(f => !string.IsNullOrEmpty(f.WinningValue))
            .Select(f => new CanonicalValue
            {
                EntityId = assetId,
                Key = f.Key,
                Value = f.WinningValue!,
                LastScoredAt = scored.ScoredAt,
                IsConflicted = f.IsConflicted,
            })
            .ToList();

        // Step 6a: media type resolution from processor candidates, library folder priors, root-drop caps, and AI advisor fallback.
        var mediaTypeResolution = await _mediaTypeResolver.ResolveAsync(
            candidate.Path,
            result,
            candidate.CategoryConfidencePrior,
            ct).ConfigureAwait(false);

        var resolvedMediaType = context.ResolvedMediaType = mediaTypeResolution.MediaType;

        // A file dropped at the root of the Import folder is attributed to its type's library once the type is known.
        if (_importFolders.IsInImportFolder(candidate.Path)
            && (context.Library is null || !context.Library.MediaTypes.Contains(resolvedMediaType)))
        {
            context.Library = resolvedMediaType == MediaType.Unknown
                ? null
                : await _importRouting.ResolveImportLibraryAsync(resolvedMediaType, ct).ConfigureAwait(false);
        }

        bool mediaTypeIsConflicted = mediaTypeResolution.IsConflicted;
        bool mediaTypeNeedsReview = context.MediaTypeNeedsReview = mediaTypeResolution.NeedsReview;
        candidate.CategoryConfidencePrior = mediaTypeResolution.CategoryConfidencePrior;
        var candidateList = mediaTypeResolution.Candidates.ToList();
        context.MediaTypeCandidates = candidateList;

        // Always persist the resolved media_type as a canonical value so that
        // TryReorganizeExistingAsync (and any future re-score) knows the file type.
        // Without this, re-organization from canonical values loses the media type
        // and defaults to "Other".
        canonicals.Add(new CanonicalValue
        {
            EntityId = assetId,
            Key = MetadataFieldConstants.MediaTypeField,
            Value = resolvedMediaType.ToString(),
            LastScoredAt = scored.ScoredAt,
            IsConflicted = mediaTypeIsConflicted,
        });

        context.Canonicals = canonicals;
        context.MediaTypeResolution = mediaTypeResolution;
        await _cover.ApplyAsync(context, ct).ConfigureAwait(false);
        await _registration.RegisterAsync(context, ct).ConfigureAwait(false);
    }
}
