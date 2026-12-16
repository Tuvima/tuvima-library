using MediaEngine.Domain;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Providers.Adapters;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Providers.Models;
using Microsoft.Extensions.Logging;
using static MediaEngine.Providers.Workers.WikidataBridge.BridgeJobRules;
using static MediaEngine.Providers.Workers.WikidataBridge.BridgeLookupHints;
using static MediaEngine.Providers.Workers.WikidataBridge.BridgeResolutionRules;

namespace MediaEngine.Providers.Workers.WikidataBridge;

/// <summary>Resolves one job on its own, outside the polling batch (the synchronous identity pipeline).</summary>
public sealed class BridgeSingleJobResolver
{
    private readonly IEnumerable<IExternalMetadataProvider> _providers;
    private readonly IIdentityJobRepository _jobRepo;
    private readonly IWikidataCandidateRepository _candidateRepo;
    private readonly IWorkRepository _workRepo;
    private readonly IBridgeIdRepository _bridgeIdRepo;
    private readonly ICanonicalValueRepository _canonicalRepo;
    private readonly ICanonicalValueArrayRepository _arrayRepo;
    private readonly BridgeIdHelper _bridgeIdHelper;
    private readonly BridgeResolutionSettings _settings;
    private readonly BridgeIdentityDecisions _decisions;
    private readonly BridgeFallbackResolvers _fallbacks;
    private readonly BridgeJobFinalizer _finalizer;
    private readonly BridgeRetainedIdentity _retainedIdentity;
    private readonly ILogger<WikidataBridgeWorker> _logger;

    public BridgeSingleJobResolver(
        IEnumerable<IExternalMetadataProvider> providers,
        IIdentityJobRepository jobRepo,
        IWikidataCandidateRepository candidateRepo,
        IWorkRepository workRepo,
        IBridgeIdRepository bridgeIdRepo,
        ICanonicalValueRepository canonicalRepo,
        ICanonicalValueArrayRepository arrayRepo,
        BridgeIdHelper bridgeIdHelper,
        BridgeResolutionSettings settings,
        BridgeIdentityDecisions decisions,
        BridgeFallbackResolvers fallbacks,
        BridgeJobFinalizer finalizer,
        BridgeRetainedIdentity retainedIdentity,
        ILogger<WikidataBridgeWorker> logger)
    {
        _providers = providers;
        _jobRepo = jobRepo;
        _candidateRepo = candidateRepo;
        _workRepo = workRepo;
        _bridgeIdRepo = bridgeIdRepo;
        _canonicalRepo = canonicalRepo;
        _arrayRepo = arrayRepo;
        _bridgeIdHelper = bridgeIdHelper;
        _settings = settings;
        _decisions = decisions;
        _fallbacks = fallbacks;
        _finalizer = finalizer;
        _retainedIdentity = retainedIdentity;
        _logger = logger;
    }

    internal async Task ProcessJobAsync(IdentityJob job, CancellationToken ct)
    {
        var reconAdapter = _providers
            .OfType<ReconciliationAdapter>()
            .FirstOrDefault();

        if (reconAdapter is null)
        {
            _logger.LogWarning("No ReconciliationAdapter available — cannot resolve bridge IDs");
            await _jobRepo.UpdateStateAsync(job.Id, IdentityJobState.QidNoMatch,
                "No reconciliation adapter configured", ct);
            await _retainedIdentity.TryOrganizeRetainedRetailIdentityAsync(job, ct);
            return;
        }

        await _jobRepo.UpdateStateAsync(job.Id, IdentityJobState.BridgeSearching, ct: ct);

        if (!Enum.TryParse<MediaType>(job.MediaType, true, out var mediaType))
        {
            mediaType = MediaType.Unknown;
        }

        WorkLineage? lineage = null;
        if (string.Equals(job.EntityType, "MediaAsset", StringComparison.OrdinalIgnoreCase))
        {
            try { lineage = await _workRepo.GetLineageByAssetAsync(job.EntityId, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex,
                    "Wikidata context: lineage lookup failed for asset {EntityId}; using asset-scoped bridge IDs only",
                    job.EntityId);
            }
        }

        // Load context for the single job. Include work-level IDs because
        // retail routes bridge IDs to the asset's own Work or parent Work.
        var contextEntityIds = new HashSet<Guid> { job.EntityId };
        if (lineage is not null)
        {
            contextEntityIds.Add(lineage.TargetForSelfScope);
            contextEntityIds.Add(lineage.TargetForParentScope);
        }

        var allBridgeIds = await _bridgeIdRepo.GetByEntitiesAsync(contextEntityIds.ToList(), ct);
        var allCanonicals = await _canonicalRepo.GetByEntitiesAsync(contextEntityIds.ToList(), ct);
        var bridgeIds = CollectScopedBridgeIdsForResolution(
            job.EntityId,
            mediaType,
            lineage,
            allBridgeIds);
        var canonicals = CollectScopedCanonicalsForResolution(
            job.EntityId,
            lineage,
            allCanonicals);
        bridgeIds = MergeCanonicalBridgeIdsForResolution(
            job.EntityId,
            mediaType,
            lineage,
            bridgeIds,
            canonicals);
        var resolutionScope = ResolveBridgeResolutionScope(mediaType);
        bridgeIds = _settings.OrderBridgeIdsForResolution(mediaType, resolutionScope, bridgeIds);

        var bridgeDict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var wikidataProps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var bridge in bridgeIds)
        {
            bridgeDict.TryAdd(bridge.IdType, bridge.IdValue);
            var pCode = _bridgeIdHelper.GetPCode(bridge.IdType);
            if (pCode is not null)
            {
                if (string.Equals(bridge.IdType, BridgeIdKeys.TmdbId, StringComparison.OrdinalIgnoreCase)
                    && mediaType == MediaType.TV)
                {
                    pCode = "P4983";
                }

                wikidataProps.TryAdd(bridge.IdType, pCode);
            }
        }

        var (
            titleHint,
            authorHint,
            yearHint,
            albumHint,
            artistHint,
            seriesHint,
            languageHint,
            seasonNumber,
            episodeNumber,
            issueNumber) = BuildLookupHints(
                mediaType,
                canonicals,
                lineage?.TargetForParentScope);
        string? publisher = null, writer = null, narrator = null;
        if (mediaType is MediaType.Music or MediaType.Comics or MediaType.Audiobooks && _arrayRepo is not null)
        {
            var ids = new Guid?[] { job.EntityId, lineage?.TargetForSelfScope, lineage?.TargetForParentScope };
            var credits = await _arrayRepo.GetAllByEntitiesAsync(ids.OfType<Guid>().Distinct().ToArray(), ct).ConfigureAwait(false);
            if (mediaType == MediaType.Comics)
            {
                writer = credits.GetValueOrDefault(job.EntityId)?.GetValueOrDefault("author")?.FirstOrDefault()?.Value;
            }

            if (mediaType == MediaType.Audiobooks)
            {
                narrator = credits.GetValueOrDefault(job.EntityId)?.GetValueOrDefault("narrator")?.FirstOrDefault()?.Value;
            }

            publisher = ComicPublisherOf(credits, mediaType, lineage?.TargetForParentScope);
            if (mediaType == MediaType.Music)
            {
                artistHint = AlbumCredit(credits, job.EntityId, lineage?.TargetForSelfScope, lineage?.TargetForParentScope) ?? artistHint;
                authorHint = artistHint;
            }
        }
        authorHint ??= await ReadAuthorFromArraysAsync(_arrayRepo, _logger, mediaType, job.EntityId, lineage, ct).ConfigureAwait(false);

        var ctx = new BridgeJobContext(
            Job: job,
            MediaType: mediaType,
            BridgeIds: bridgeIds,
            BridgeDict: bridgeDict,
            WikidataProps: wikidataProps,
            TitleHint: await _settings.ResolveBookTitleAsync(job, mediaType, titleHint, seriesHint, ct).ConfigureAwait(false),
            AuthorHint: authorHint,
            YearHint: yearHint,
            AlbumHint: albumHint,
            ArtistHint: artistHint,
            SeriesHint: seriesHint,
            LanguageHint: languageHint,
            SeasonNumber: seasonNumber,
            EpisodeNumber: episodeNumber,
            IssueNumber: issueNumber)
        {
            ComicVolume = ComicVolumeOf(canonicals, mediaType, lineage?.TargetForParentScope),
            FileIsbn = BridgeResolutionRules.LocalIsbn(canonicals, job.EntityId),
            NarratorHint = narrator,
            ComicWriter = writer,
            ComicPublisher = publisher,
            ComicStartYear = canonicals.FirstOrDefault(c => c.Key == "series_start_year" && c.EntityId == lineage?.TargetForParentScope)?.Value,
            SeriesPosition = canonicals.FirstOrDefault(c => c.Key == MetadataFieldConstants.SeriesPosition)?.Value,
        };

        // An audiobook that took its Wikidata ID from an owned, confirmed book keeps it: no lookup runs.
        // A Wikidata item a person linked is never replaced, a removed link is not brought back, and a turned-down item is never chosen.
        var personDecision = await _decisions.ReadPersonDecisionAsync(mediaType, lineage, ct).ConfigureAwait(false);
        var ownedBookQid = BridgeIdentityDecisions.FindOwnedBookHandoffQid(job);
        if (ownedBookQid is not null)
        {
            ctx.RejectedQids = personDecision.RejectedQids;
            _decisions.ApplyOwnedBookHandoff(ctx, ownedBookQid);
        }
        else
        {
            _decisions.ApplyPersonDecision(ctx, personDecision);
        }

        // Resolve QID for this single job via the unified facade.
        try
        {
            await _settings.CheckBookSourcesAsync([ctx], ct);
            var result = ctx.ResolvedQid is null && !ctx.LookupSkipped && !ctx.BookSourceConflict
                ? await reconAdapter.ResolveAsync(_settings.BuildResolveRequest(ctx, job.Id.ToString()), ct)
                : null;

            ctx.LookupFailure = result?.LookupFailure();
            if (result is { Found: true })
            {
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

                // Persist the resolution method as a canonical value (mirrors batch path).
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
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ctx.LookupFailure = ex;
        }

        if (ctx.LookupFailure is null)
        {
            await _fallbacks.TryResolveComicSeriesRollupAsync(ctx, reconAdapter, ct).ConfigureAwait(false);
        }

        if (ctx.LookupFailure is { } failure)
        {
            var resume = job.State == nameof(IdentityJobState.RetailMatchedNeedsReview)
                ? IdentityJobState.RetailMatchedNeedsReview : IdentityJobState.RetailMatched;
            await IdentityJobRetryPolicy.ScheduleRetryOrDeadLetterAsync(
                _jobRepo, job, resume, failure, _settings.GetExecutionSnapshot().Hydration, ct).ConfigureAwait(false);
            return;
        }
        await _fallbacks.TryResolveSiblingVariantQidAsync(ctx, lineage, ct).ConfigureAwait(false);

        var allCandidates = new List<WikidataBridgeCandidate>();
        await _finalizer.FinaliseJobAsync(ctx, reconAdapter, allCandidates, ct);

        if (allCandidates.Count > 0)
        {
            await _candidateRepo.InsertBatchAsync(allCandidates, ct);
        }
    }
}
