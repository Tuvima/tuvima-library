using MediaEngine.Domain;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Providers.Adapters;
using MediaEngine.Providers.Models;
using Microsoft.Extensions.Logging;
using static MediaEngine.Providers.Workers.WikidataBridge.BridgeJobRules;
using static MediaEngine.Providers.Workers.WikidataBridge.BridgeResolutionRules;

namespace MediaEngine.Providers.Workers.WikidataBridge;

/// <summary>Asks Wikidata once for the whole batch and hands each job its answer.</summary>
public sealed class BridgeBatchResolver
{
    private readonly BridgeResolutionSettings _settings;
    private readonly BridgeOperationRecorder _operations;
    private readonly BridgeFallbackResolvers _fallbacks;
    private readonly ILogger<WikidataBridgeWorker> _logger;

    public BridgeBatchResolver(
        BridgeResolutionSettings settings,
        BridgeOperationRecorder operations,
        BridgeFallbackResolvers fallbacks,
        ILogger<WikidataBridgeWorker> logger)
    {
        _settings = settings;
        _operations = operations;
        _fallbacks = fallbacks;
        _logger = logger;
    }

    /// <summary>Phases 4 and 5 of a batch: one resolution call for every job that needs one, then each answer is put on its job.</summary>
    internal async Task ResolveAsync(
        List<BridgeJobContext> contexts,
        Dictionary<Guid, WorkLineage?> lineagesByEntity,
        ReconciliationAdapter reconAdapter,
        CancellationToken ct)
    {
        // ── Phase 4: Resolve QIDs via the unified facade ──────────────────────
        // ResolveBatchAsync internally groups by music album and bridge ID
        // signatures so N jobs produce far fewer than N Wikidata calls.

        {
            var bridgeCount = contexts.Count(ctx => ctx.MediaType != MediaType.Music && ctx.BridgeIds.Count > 0);
            var titleOnlyCount = contexts.Count(ctx => ctx.MediaType != MediaType.Music && ctx.BridgeIds.Count == 0 && !string.IsNullOrWhiteSpace(ctx.TitleHint));
            var musicCount = contexts.Count(ctx => ctx.MediaType == MediaType.Music);
            _logger.LogInformation(
                "Wikidata: dispatching {TotalJobs} job(s) to ResolveBatchAsync - {MusicCount} music, {BridgeCount} with bridge IDs, {TitleOnlyCount} non-music title-only request(s) expected to be skipped",
                contexts.Count, musicCount, bridgeCount, titleOnlyCount);
        }

        var resolveRequests = contexts
            .Where(ctx => ctx.ResolvedQid is null && !ctx.LookupSkipped && !ctx.BookSourceConflict)
            .Select(ctx => _settings.BuildResolveRequest(ctx, ctx.Job.Id.ToString()))
            .ToList();

        var resolveResults = resolveRequests.Count == 0
            ? new Dictionary<string, WikidataResolveResult>()
            : await reconAdapter.ResolveBatchAsync(resolveRequests, ct);

        // ── Phase 5: Distribute results onto each job context ──────────────────
        foreach (var ctx in contexts)
        {
            if (!resolveResults.TryGetValue(ctx.Job.Id.ToString(), out var result))
            {
                continue;
            }

            if (!result.Found)
            {
                ctx.LookupFailure = result.LookupFailure();
                continue;
            }

            await _operations.UpdateBridgeOperationStageAsync(ctx.Operation, MediaOperationStage.Analyzing, 60, "Wikidata bridge result received.", ct, new
            {
                qid = result.WorkQid ?? result.Qid,
                matched_by = result.MatchedBy.ToString(),
                candidate_count = result.RankedBridgeCandidates.Count,
                series_count = result.BridgeSeries.Count,
                relationship_count = result.BridgeRelationships.Count,
                diagnostics = result.BridgeDiagnostics
            }).ConfigureAwait(false);

            ctx.ResolvedQid = result.WorkQid ?? result.Qid;
            ctx.AdditionalClaims.AddRange(result.Claims);
            ctx.CollectedBridgeIds = result.CollectedBridgeIds;
            ctx.PrimaryBridgeIdType = result.PrimaryBridgeIdType;
            ctx.MatchedBy = result.MatchedBy switch
            {
                ResolveStrategy.MusicAlbum => "music_album",
                ResolveStrategy.BridgeId => "bridge_id",
                ResolveStrategy.TextSearch => "retail_text",
                _ => null,
            };

            // Persist the resolution method as a canonical value so the
            // The Dashboard can filter items by how their Wikidata match was made.
            if (ctx.MatchedBy is not null)
            {
                var canonicalMethod = ResolveQidResolutionMethod(ctx.MediaType, ctx.MatchedBy);
                ctx.AdditionalClaims.Add(new ProviderClaim(
                    MetadataFieldConstants.QidResolutionMethod, canonicalMethod, 1.0));
            }

            MarkComicTextResolvedQidAsSeriesScope(ctx, result);
            MarkContainerRollupQidScope(ctx);

            // Album rollups must emit a QID claim so lineage-aware scoring can
            // persist the resolved identity on the album Work.
            if (result.MatchedBy == ResolveStrategy.MusicAlbum
                && !string.IsNullOrWhiteSpace(ctx.ResolvedQid)
                && !ctx.AdditionalClaims.Any(c => string.Equals(
                    c.Key, BridgeIdKeys.WikidataQid, StringComparison.OrdinalIgnoreCase)))
            {
                ctx.AdditionalClaims.Add(new ProviderClaim(
                    BridgeIdKeys.WikidataQid, ctx.ResolvedQid, 0.95));
            }
        }

        await _fallbacks.TryResolveComicSeriesRollupsAsync(contexts.Where(ctx => ctx.LookupFailure is null), reconAdapter, ct).ConfigureAwait(false);
        await _fallbacks.TryResolveSiblingVariantQidsAsync(contexts.Where(ctx => ctx.LookupFailure is null), lineagesByEntity, ct).ConfigureAwait(false);

        // ── Phase 5 summary ───────────────────────────────────────────────────
        {
            var resolvedCount = contexts.Count(ctx => ctx.ResolvedQid is not null);
            _logger.LogInformation(
                "Wikidata: distributing results — {Resolved} of {Total} job(s) have a resolved QID",
                resolvedCount, contexts.Count);
        }
    }
}
