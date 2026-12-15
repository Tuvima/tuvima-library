using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Providers.Adapters;
using MediaEngine.Providers.Helpers;
using Microsoft.Extensions.Logging;
using static MediaEngine.Providers.Workers.WikidataBridge.BridgeJobRules;
using static MediaEngine.Providers.Workers.WikidataBridge.BridgeResolutionRules;

namespace MediaEngine.Providers.Workers.WikidataBridge;

/// <summary>Finishes one job once its Wikidata lookup has run: drops what a person turned down, records the candidate, writes the claims and bridge IDs, and hands on to the follow-up or to the no-match path.</summary>
public sealed class BridgeJobFinalizer
{
    private readonly IIdentityJobRepository _jobRepo;
    private readonly StageOutcomeFactory _outcomeFactory;
    private readonly TimelineRecorder _timeline;
    private readonly IBridgeIdRepository _bridgeIdRepo;
    private readonly BridgeIdHelper _bridgeIdHelper;
    private readonly IWorkRepository _workRepo;
    private readonly BridgeClaimWriter _claimWriter;
    private readonly BridgeWorkRouter _router;
    private readonly BridgeOperationRecorder _operations;
    private readonly BridgeIdentityDecisions _decisions;
    private readonly BridgeFallbackResolvers _fallbacks;
    private readonly BridgeRetainedIdentity _retainedIdentity;
    private readonly BridgeQidFollowUp _followUp;
    private readonly ILogger<WikidataBridgeWorker> _logger;

    public BridgeJobFinalizer(
        IIdentityJobRepository jobRepo,
        StageOutcomeFactory outcomeFactory,
        TimelineRecorder timeline,
        IBridgeIdRepository bridgeIdRepo,
        BridgeIdHelper bridgeIdHelper,
        IWorkRepository workRepo,
        BridgeClaimWriter claimWriter,
        BridgeWorkRouter router,
        BridgeOperationRecorder operations,
        BridgeIdentityDecisions decisions,
        BridgeFallbackResolvers fallbacks,
        BridgeRetainedIdentity retainedIdentity,
        BridgeQidFollowUp followUp,
        ILogger<WikidataBridgeWorker> logger)
    {
        _jobRepo = jobRepo;
        _outcomeFactory = outcomeFactory;
        _timeline = timeline;
        _bridgeIdRepo = bridgeIdRepo;
        _bridgeIdHelper = bridgeIdHelper;
        _workRepo = workRepo;
        _claimWriter = claimWriter;
        _router = router;
        _operations = operations;
        _decisions = decisions;
        _fallbacks = fallbacks;
        _retainedIdentity = retainedIdentity;
        _followUp = followUp;
        _logger = logger;
    }

    internal async Task FinaliseJobAsync(
        BridgeJobContext ctx,
        ReconciliationAdapter reconAdapter,
        List<WikidataBridgeCandidate> allCandidates,
        CancellationToken ct)
    {
        var job = ctx.Job;
        var leasedStore = job.LeaseOwner is null ? null : _jobRepo as ILeasedBridgeJobRepository;
        if (leasedStore is not null)
        {
            var current = await _jobRepo.GetByIdAsync(job.Id, ct);
            if (current?.LeaseOwner != job.LeaseOwner || current?.State != nameof(IdentityJobState.BridgeSearching))
            {
                return;
            }
        }

        // Phase 3c: fetch lineage once for this job. Used by both
        // ScoringHelper (parent-scope claim mirroring into the parent Work's
        // canonical_values) and RouteToWorksAsync (writing the resolved QID
        // and bridge IDs to works.external_identifiers). One DB round-trip
        // per job, reused throughout finalisation.
        WorkLineage? lineage = null;
        ctx.Step = "reading the work's lineage";
        try { lineage = await _workRepo.GetLineageByAssetAsync(job.EntityId, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex,
                "Phase 3c: lineage lookup failed for asset {EntityId} — parent-scope mirror and Work routing skipped",
                job.EntityId);
        }

        if (ctx.ResolvedQid is null && !ctx.LookupSkipped)
        {
            await _fallbacks.TryResolveSiblingVariantQidAsync(ctx, lineage, ct).ConfigureAwait(false);
        }

        // An item a person turned down is never used, whichever way it was found.
        _decisions.DropRejectedQid(ctx);

        if (ctx.ResolvedQid is not null && ctx.MediaType == MediaType.Music
            && !MusicAlbumIdentityEvidence.Corroborates(ctx.ArtistHint, ctx.BridgeDict,
                ctx.AdditionalClaims.Concat(ctx.PreFetchedClaims ?? [])))
        {
            _logger.LogWarning("Discarding uncorroborated album QID {Qid} for {Album} by {Artist}; retaining retail identity.",
                ctx.ResolvedQid, ctx.AlbumHint, ctx.ArtistHint);
            ctx.ResolvedQid = null;
            ctx.AdditionalClaims.Clear();
            ctx.CollectedBridgeIds = null;
        }

        if (ctx.ResolvedQid is not null)
        {
            await _followUp.PrepareBookSeriesAsync(ctx, reconAdapter, ct).ConfigureAwait(false);
            // Build candidate record.
            var (scoreTotal, isExact) = ctx.MatchedBy switch
            {
                "music_album" => (0.95, true),
                "bridge_id" => (1.0, true),
                "comic_series_rollup" => (0.90, true),
                "sibling_variant" => (0.93, true),
                QidResolutionMethods.OwnedBookNoRetail => (0.93, true),
                QidResolutionMethods.PersonLinked => (1.0, true),
                _ => (0.75, false)
            };

            var candidate = new WikidataBridgeCandidate
            {
                JobId = job.Id,
                Qid = ctx.ResolvedQid,
                Label = ctx.AlbumHint ?? ctx.TitleHint ?? ctx.ResolvedQid,
                MatchedBy = ctx.MatchedBy ?? "unknown",
                BridgeIdType = ctx.PrimaryBridgeIdType,
                IsExactMatch = isExact,
                ScoreTotal = scoreTotal,
                Outcome = "AutoAccepted",
            };

            // Persist claims accumulated during group resolution.
            if (ctx.AdditionalClaims.Count > 0)
            {
                ctx.Step = "saving the claims found on Wikidata";
                // Phase 3c: lineage-aware persist mirrors parent-scope display
                // claims (album, year, cover) onto the parent Work.
                await _claimWriter.PersistAndScoreWithLineageAsync(
                    job.EntityId, ctx.AdditionalClaims, reconAdapter.ProviderId, lineage, ct);

                ctx.Step = "routing identifiers to the work";
                // Phase 3b: route any container-level structural data (the album
                // QID, child entity manifests) onto the parent Work.
                await _router.RouteToWorksAsync(lineage, job.EntityId, ctx.MediaType, ctx.ResolvedQid,
                    ctx.AdditionalClaims, ct);
            }

            // Persist collected bridge IDs (non-music bridge resolution only).
            // ReconciliationAdapter.BuildClaimsForResolvedQidAsync now emits the dictionary
            // keyed by bridge claim key (e.g. "isbn_13", "tmdb_id"), not raw P-code.
            if (ctx.CollectedBridgeIds is { Count: > 0 })
            {
                var collectedEntries = ctx.CollectedBridgeIds
                    .Select(kvp => new BridgeIdEntry
                    {
                        EntityId = ResolveBridgeIdEntityId(lineage, job.EntityId, kvp.Key),
                        IdType = kvp.Key,
                        IdValue = kvp.Value,
                        ProviderId = reconAdapter.ProviderId.ToString(),
                        WikidataProperty = _bridgeIdHelper.GetPCode(kvp.Key),
                    }).ToList();

                ctx.Step = "saving bridge IDs";
                await _bridgeIdRepo.UpsertBatchAsync(collectedEntries, ct);
            }

            ctx.Step = "recording the timeline event";
            // Record timeline event.
            if (ctx.MatchedBy == QidResolutionMethods.OwnedBookNoRetail)
            {
                await _timeline.RecordOwnedBookQidKeptAsync(job.EntityId, ctx.ResolvedQid, ct);
            }
            else
            {
                var timelineMethod = ctx.PrimaryBridgeIdType ?? ctx.MatchedBy ?? "bridge_id";
                await _timeline.RecordBridgeResolvedAsync(job.EntityId, ctx.ResolvedQid, timelineMethod, ct);
            }

            _logger.LogInformation(
                "Wikidata: '{Title}' identified as {Qid} via {Method} [entity {EntityId}]",
                ctx.TitleHint ?? ctx.AlbumHint ?? "(unknown)", ctx.ResolvedQid, ctx.MatchedBy, job.EntityId);

            ctx.Step = "saving the resolved item";
            if (leasedStore is not null)
            {
                if (!await leasedStore.TryFinishBridgeAsync(job, candidate, ct))
                {
                    return;
                }
            }
            else
            {
                await _jobRepo.SetResolvedQidAsync(job.Id, ctx.ResolvedQid, ct);
                await _jobRepo.UpdateStateAsync(job.Id, IdentityJobState.QidResolved, ct: ct);
                allCandidates.Add(candidate);
            }

            // Skip post-resolve property fetch for music — the resolved QID is the
            // ALBUM, not the track. Fetching its properties would overwrite the
            // track's title/duration/artist with album-level values.
            if (ctx.MediaType == MediaType.Music)
            {
                await _followUp.FinishMusicAsync(ctx, reconAdapter, lineage, ct);
                return;
            }

            await _followUp.FinishAsync(ctx, reconAdapter, lineage, ct);
        }
        else
        {
            // No QID found at all.
            if (leasedStore is not null)
            {
                if (!await leasedStore.TryFinishBridgeAsync(job, null, ct))
                {
                    return;
                }
            }
            else
            {
                await _jobRepo.UpdateStateAsync(job.Id, IdentityJobState.QidNoMatch, ct: ct);
            }
            await _timeline.RecordBridgeNoMatchAsync(
                job.EntityId, ct);

            var reviewCreated = ShouldCreateReviewForBridgeNoMatch(ctx);
            if (reviewCreated)
            {
                await _outcomeFactory.CreateWikidataBridgeFailedAsync(
                    job.EntityId,
                    "Wikidata bridge resolution did not find a confirmed identity after the item had already been marked for review.",
                    ct).ConfigureAwait(false);
            }

            await _retainedIdentity.TryOrganizeRetainedRetailIdentityAsync(job, ct);
            await _operations.MarkBridgeNoResultAsync(ctx.Operation, job, "No Wikidata candidate matched the retail bridge IDs or title hints.", ct).ConfigureAwait(false);

            _logger.LogInformation(
                "Wikidata: no match for '{Title}' ({MediaType}) — {BridgeCount} bridge ID(s) tried; retaining retail identity; review_created={ReviewCreated} [entity {EntityId}]",
                ctx.TitleHint ?? "(unknown)", ctx.MediaType, ctx.BridgeIds.Count, reviewCreated, job.EntityId);
        }
    }
}
