using System.Collections.Concurrent;
using MediaEngine.Domain;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Providers.Adapters;
using MediaEngine.Providers.Models;
using Microsoft.Extensions.Logging;
using static MediaEngine.Providers.Workers.WikidataBridge.BridgeJobRules;

namespace MediaEngine.Providers.Workers.WikidataBridge;

/// <summary>The two answers tried after the lookup: a comic issue rolled up to its series, and a book or audiobook taking the Wikidata ID of its owned sibling.</summary>
public sealed class BridgeFallbackResolvers
{
    private readonly IWorkRepository _workRepo;
    private readonly ILogger<WikidataBridgeWorker> _logger;

    public BridgeFallbackResolvers(
        IWorkRepository workRepo,
        ILogger<WikidataBridgeWorker> logger)
    {
        _workRepo = workRepo;
        _logger = logger;
    }

    /// <summary>
    /// Series-level answers for comic issues, shared by every issue of the same run so the answer never depends on which
    /// issue reached Wikidata first or which issues shared a batch. Only found answers are kept.
    /// </summary>
    private readonly ConcurrentDictionary<string, WikidataResolveResult> _comicSeriesRollups = new(StringComparer.Ordinal);

    internal async Task TryResolveComicSeriesRollupsAsync(
        IEnumerable<BridgeJobContext> contexts,
        ReconciliationAdapter reconAdapter,
        CancellationToken ct)
    {
        foreach (var ctx in contexts)
        {
            await TryResolveComicSeriesRollupAsync(ctx, reconAdapter, ct).ConfigureAwait(false);
        }
    }

    internal async Task TryResolveSiblingVariantQidsAsync(
        IEnumerable<BridgeJobContext> contexts,
        IReadOnlyDictionary<Guid, WorkLineage?> lineagesByEntity,
        CancellationToken ct)
    {
        foreach (var ctx in contexts)
        {
            lineagesByEntity.TryGetValue(ctx.Job.EntityId, out var lineage);
            await TryResolveSiblingVariantQidAsync(ctx, lineage, ct).ConfigureAwait(false);
        }
    }

    internal async Task TryResolveSiblingVariantQidAsync(
        BridgeJobContext ctx,
        WorkLineage? lineage,
        CancellationToken ct)
    {
        if (!ShouldAttemptSiblingVariantQid(ctx))
        {
            return;
        }

        var candidateMediaTypes = GetSiblingVariantCandidateMediaTypes(ctx.MediaType);
        if (candidateMediaTypes.Count == 0)
        {
            return;
        }

        var creator = ctx.AuthorHint ?? ctx.ArtistHint;
        try
        {
            var match = await _workRepo.FindConfirmedSiblingQidAsync(
                ctx.MediaType,
                candidateMediaTypes,
                ctx.TitleHint!,
                creator,
                lineage?.TargetForSelfScope,
                ct: ct).ConfigureAwait(false);

            if (match is null || string.IsNullOrWhiteSpace(match.WikidataQid)
                || (BookEvidence.RequiresIndependentCheck(ctx) && !BookEvidence.ExactTitle(ctx.TitleHint, match.Title)))
            {
                return;
            }

            ctx.ResolvedQid = match.WikidataQid;
            ctx.MatchedBy = "sibling_variant";
            ctx.PrimaryBridgeIdType = null;
            AddDistinctAdditionalClaim(ctx, BridgeIdKeys.WikidataQid, match.WikidataQid, 0.93);
            AddDistinctAdditionalClaim(ctx, MetadataFieldConstants.QidResolutionMethod, "sibling_variant", 0.95);

            _logger.LogInformation(
                "Wikidata: resolved {MediaType} '{Title}' to QID {Qid} from owned {SiblingMediaType} sibling '{SiblingTitle}' [entity {EntityId}]",
                ctx.MediaType,
                ctx.TitleHint,
                match.WikidataQid,
                match.MediaType,
                match.Title,
                ctx.Job.EntityId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(
                ex,
                "Wikidata: sibling variant QID lookup failed for entity {EntityId} ({Title})",
                ctx.Job.EntityId,
                ctx.TitleHint);
        }
    }

    internal async Task TryResolveComicSeriesRollupAsync(
        BridgeJobContext ctx,
        ReconciliationAdapter reconAdapter,
        CancellationToken ct)
    {
        if (!ShouldAttemptComicSeriesRollup(ctx))
        {
            return;
        }

        try
        {
            var rollupKey = ComicSeriesRollupKey(ctx);
            if (!_comicSeriesRollups.TryGetValue(rollupKey, out var result))
            {
                // The question is about the series, so it is asked of the series alone: no issue author, no issue
                // number, no job in the correlation key. Two issues of one run therefore always send the same request.
                result = await reconAdapter.ResolveAsync(
                    new WikidataResolveRequest
                    {
                        CorrelationKey = $"comic-series-rollup:{rollupKey}",
                        MediaType = MediaType.Comics,
                        Strategy = ResolveStrategy.Auto,
                        IsComicRunLookup = true,
                        ComicVolume = ctx.ComicVolume,
                        ComicWriter = ctx.ComicWriter,
                        ComicPublisher = ctx.ComicPublisher,
                        ComicStartYear = ctx.ComicStartYear,
                        BridgeIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                        WikidataProperties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                        IsEditionAware = false,
                        AllowConstrainedTextFallback = true,
                        Title = ctx.SeriesHint,
                        Author = null,
                        Year = null,
                        FileLanguage = ctx.LanguageHint,
                        SeriesTitle = ctx.SeriesHint,
                        IssueNumber = null,
                    },
                    ct).ConfigureAwait(false);

                if (result.Found && !string.IsNullOrWhiteSpace(result.WorkQid ?? result.Qid) && MatchesComicRun(result, ctx.SeriesHint))
                {
                    result = _comicSeriesRollups.GetOrAdd(rollupKey, result);
                }
            }

            if (!result.Found)
            {
                ctx.LookupFailure = result.LookupFailure();
                return;
            }

            var qid = result.WorkQid ?? result.Qid;
            if (string.IsNullOrWhiteSpace(qid) || !MatchesComicRun(result, ctx.SeriesHint))
            {
                return;
            }

            ctx.ResolvedQid = qid;
            ctx.MatchedBy = "comic_series_rollup";
            ctx.PrimaryBridgeIdType =
                ctx.BridgeIds.FirstOrDefault(entry =>
                    string.Equals(entry.IdType, BridgeIdKeys.ComicVineVolumeId, StringComparison.OrdinalIgnoreCase))?.IdType
                ?? ctx.BridgeIds.FirstOrDefault(entry =>
                    string.Equals(entry.IdType, BridgeIdKeys.ComicVineId, StringComparison.OrdinalIgnoreCase))?.IdType;
            ctx.AdditionalClaims.AddRange(result.Claims.Where(IsRunFact));
            AddDistinctAdditionalClaim(ctx, BridgeIdKeys.WikidataQid, qid, 0.9);
            AddDistinctAdditionalClaim(ctx, MetadataFieldConstants.WikidataQidScope, "series", 0.95);
            AddDistinctAdditionalClaim(ctx, MetadataFieldConstants.QidResolutionMethod, "comic_series_rollup", 0.95);
            ctx.CollectedBridgeIds = null;

            _logger.LogInformation(
                "Wikidata: rolled comic issue '{Title}' up to series/run QID {Qid} using trusted ComicVine run context [entity {EntityId}]",
                ctx.TitleHint ?? ctx.SeriesHint ?? "(unknown)",
                qid,
                ctx.Job.EntityId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(
                ex,
                "Wikidata: comic series rollup failed for entity {EntityId} ({Series})",
                ctx.Job.EntityId,
                ctx.SeriesHint);
        }
    }
}
