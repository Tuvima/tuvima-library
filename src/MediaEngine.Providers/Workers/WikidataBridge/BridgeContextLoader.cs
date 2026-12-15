using MediaEngine.Domain;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Providers.Helpers;
using Microsoft.Extensions.Logging;
using static MediaEngine.Providers.Workers.WikidataBridge.BridgeLookupHints;
using static MediaEngine.Providers.Workers.WikidataBridge.BridgeResolutionRules;

namespace MediaEngine.Providers.Workers.WikidataBridge;

/// <summary>Builds the working state of every job in a batch with shared data store reads for the whole batch.</summary>
public sealed class BridgeContextLoader
{
    private readonly IWorkRepository _workRepo;
    private readonly IBridgeIdRepository _bridgeIdRepo;
    private readonly ICanonicalValueRepository _canonicalRepo;
    private readonly ICanonicalValueArrayRepository _arrayRepo;
    private readonly BridgeIdHelper _bridgeIdHelper;
    private readonly BridgeResolutionSettings _settings;
    private readonly BridgeIdentityDecisions _decisions;
    private readonly ILogger<WikidataBridgeWorker> _logger;

    public BridgeContextLoader(
        IWorkRepository workRepo,
        IBridgeIdRepository bridgeIdRepo,
        ICanonicalValueRepository canonicalRepo,
        ICanonicalValueArrayRepository arrayRepo,
        BridgeIdHelper bridgeIdHelper,
        BridgeResolutionSettings settings,
        BridgeIdentityDecisions decisions,
        ILogger<WikidataBridgeWorker> logger)
    {
        _workRepo = workRepo;
        _bridgeIdRepo = bridgeIdRepo;
        _canonicalRepo = canonicalRepo;
        _arrayRepo = arrayRepo;
        _bridgeIdHelper = bridgeIdHelper;
        _settings = settings;
        _decisions = decisions;
        _logger = logger;
    }

    /// <summary>Phases 2 and 3 of a batch: reads each job's lineage, bridge IDs and canonical values and builds its working state.</summary>
    internal async Task<(List<BridgeJobContext> Contexts, Dictionary<Guid, WorkLineage?> LineagesByEntity)> LoadAsync(
        IReadOnlyList<IdentityJob> jobs,
        IReadOnlyDictionary<Guid, MediaOperation?> operationByJobId,
        CancellationToken ct)
    {
        var contexts = new List<BridgeJobContext>(jobs.Count);

        // ── Phase 2: Load context (batch SQL) ─────────────────────────────────
        // Two queries replace N×2 individual reads.
        var lineagesByEntity = new Dictionary<Guid, WorkLineage?>();
        var contextEntityIds = new HashSet<Guid>(jobs.Select(j => j.EntityId));
        foreach (var job in jobs)
        {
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

            lineagesByEntity[job.EntityId] = lineage;
            if (lineage is not null)
            {
                contextEntityIds.Add(lineage.TargetForSelfScope);
                contextEntityIds.Add(lineage.TargetForParentScope);
            }
        }

        var entityIds = contextEntityIds.ToList();
        var allBridgeIds = await _bridgeIdRepo.GetByEntitiesAsync(entityIds, ct);
        var allCanonicals = await _canonicalRepo.GetByEntitiesAsync(entityIds, ct);
        var credits = jobs.Any(job => job.MediaType is nameof(MediaType.Music) or nameof(MediaType.Comics) or nameof(MediaType.Audiobooks))
            ? await _arrayRepo.GetAllByEntitiesAsync(entityIds, ct).ConfigureAwait(false) : null;

        // ── Phase 3: Build job contexts ───────────────────────────────────────
        foreach (var job in jobs)
        {
            if (!Enum.TryParse<MediaType>(job.MediaType, true, out var mediaType))
            {
                mediaType = MediaType.Unknown;
            }

            var lineage = lineagesByEntity.GetValueOrDefault(job.EntityId);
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
                    // Media-type aware: TMDB uses P4947 (movies) or P4983 (TV)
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
            if (mediaType == MediaType.Music && credits is not null)
            {
                artistHint = AlbumCredit(credits, job.EntityId, lineage?.TargetForSelfScope, lineage?.TargetForParentScope) ?? artistHint;
                authorHint = artistHint;
            }
            authorHint ??= await ReadAuthorFromArraysAsync(_arrayRepo, _logger, mediaType, job.EntityId, lineage, ct).ConfigureAwait(false);

            var context = new BridgeJobContext(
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
                FileIsbn = BridgeResolutionRules.LocalIsbn(canonicals, job.EntityId),
                NarratorHint = mediaType == MediaType.Audiobooks
                    ? credits?.GetValueOrDefault(job.EntityId)?.GetValueOrDefault("narrator")?.FirstOrDefault()?.Value : null,
                ComicVolume = ComicVolumeOf(canonicals, mediaType, lineage?.TargetForParentScope),
                ComicWriter = mediaType == MediaType.Comics
                    ? credits?.GetValueOrDefault(job.EntityId)?.GetValueOrDefault("author")?.FirstOrDefault()?.Value : null,
                ComicPublisher = ComicPublisherOf(credits, mediaType, lineage?.TargetForParentScope),
                ComicStartYear = canonicals.FirstOrDefault(c => c.Key == "series_start_year" && c.EntityId == lineage?.TargetForParentScope)?.Value,
                SeriesPosition = canonicals.FirstOrDefault(c => c.Key == MetadataFieldConstants.SeriesPosition)?.Value,
                Operation = operationByJobId.GetValueOrDefault(job.Id)
            };

            // An audiobook that took its Wikidata ID from an owned, confirmed book keeps it: no
            // bridge-ID or text lookup runs for it.
            // A Wikidata item a person linked is never replaced, a removed link is not brought back, and a turned-down item is never chosen.
            var personDecision = await _decisions.ReadPersonDecisionAsync(mediaType, lineage, ct).ConfigureAwait(false);
            var ownedBookQid = BridgeIdentityDecisions.FindOwnedBookHandoffQid(job);
            if (ownedBookQid is not null)
            {
                context.RejectedQids = personDecision.RejectedQids;
                _decisions.ApplyOwnedBookHandoff(context, ownedBookQid);
            }
            else
            {
                _decisions.ApplyPersonDecision(context, personDecision);
            }

            contexts.Add(context);
        }

        await _settings.CheckBookSourcesAsync(contexts, ct);
        return (contexts, lineagesByEntity);
    }
}
