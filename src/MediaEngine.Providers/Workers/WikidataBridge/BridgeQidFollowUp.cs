using MediaEngine.Domain;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Providers.Adapters;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Services;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Providers.Workers.WikidataBridge;

/// <summary>The steps after a job has its Wikidata ID: the property fetch, claims, Series manifest, collections, organizing, cover art and the merge of duplicate works.</summary>
public sealed class BridgeQidFollowUp
{
    private readonly BridgeOperationRecorder _operations;
    private readonly BridgeClaimWriter _claimWriter;
    private readonly BridgeWorkRouter _router;
    private readonly BridgeStructuredDiscovery _structuredDiscovery;
    private readonly WikidataSeriesManifestHydrationService _seriesManifestHydration;
    private readonly CollectionFinalizationService _collectionFinalization;
    private readonly PostPipelineService _postPipeline;
    private readonly CoverArtWorker _coverArt;
    private readonly IWorkIdentityReconciliationService _workIdentityReconciliation;
    private readonly ILogger<WikidataBridgeWorker> _logger;

    public BridgeQidFollowUp(
        BridgeOperationRecorder operations,
        BridgeClaimWriter claimWriter,
        BridgeWorkRouter router,
        BridgeStructuredDiscovery structuredDiscovery,
        WikidataSeriesManifestHydrationService seriesManifestHydration,
        CollectionFinalizationService collectionFinalization,
        PostPipelineService postPipeline,
        CoverArtWorker coverArt,
        IWorkIdentityReconciliationService workIdentityReconciliation,
        ILogger<WikidataBridgeWorker> logger)
    {
        _operations = operations;
        _claimWriter = claimWriter;
        _router = router;
        _structuredDiscovery = structuredDiscovery;
        _seriesManifestHydration = seriesManifestHydration;
        _collectionFinalization = collectionFinalization;
        _postPipeline = postPipeline;
        _coverArt = coverArt;
        _workIdentityReconciliation = workIdentityReconciliation;
        _logger = logger;
    }

    /// <summary>What follows a resolved album Qid for a music track: the album's own properties, organizing and cover art.</summary>
    internal async Task FinishMusicAsync(
        BridgeJobContext ctx,
        ReconciliationAdapter reconAdapter,
        WorkLineage? lineage,
        CancellationToken ct)
    {
        var job = ctx.Job;
        ArgumentNullException.ThrowIfNull(ctx.ResolvedQid); // the finalizer calls this only for a job that has its Wikidata ID

        if (ctx.MatchedBy == "music_album")
        {
            await _operations.UpdateBridgeOperationStageAsync(ctx.Operation, MediaOperationStage.ProviderLookup, 75, "Fetching Wikidata album properties.", ct, new
            {
                qid = ctx.ResolvedQid,
                media_type = ctx.MediaType.ToString(),
            }).ConfigureAwait(false);

            IReadOnlyList<ProviderClaim> albumClaims;
            if (ctx.PreFetchedClaims is not null)
            {
                albumClaims = ctx.PreFetchedClaims;
            }
            else
            {
                try
                {
                    albumClaims = await reconAdapter.FetchAsync(
                        new ProviderLookupRequest
                        {
                            EntityId = job.EntityId,
                            EntityType = EntityType.MediaAsset,
                            MediaType = ctx.MediaType,
                            Title = ctx.TitleHint,
                            Year = ctx.YearHint,
                            PreResolvedQid = ctx.ResolvedQid,
                            FileLanguage = ctx.LanguageHint,
                        }, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex,
                        "Music album property fetch failed for QID {Qid} (entity {EntityId})",
                        ctx.ResolvedQid, job.EntityId);
                    albumClaims = [];
                }
            }

            if (albumClaims.Count > 0)
            {
                var parentScopedAlbumClaims = albumClaims
                    .Where(c => ClaimScopeCatalog.IsParentScoped(c.Key, MediaType.Music)
                        || BridgeIdKeys.All.Contains(c.Key))
                    .ToList();

                if (parentScopedAlbumClaims.Count > 0)
                {
                    await _claimWriter.PersistAndScoreWithLineageAsync(
                        job.EntityId, parentScopedAlbumClaims, reconAdapter.ProviderId, lineage, ct);

                    await _router.RouteToWorksAsync(lineage, job.EntityId, ctx.MediaType, ctx.ResolvedQid,
                        parentScopedAlbumClaims, ct);
                }
            }
        }

        await _postPipeline.EvaluateAndOrganizeAsync(
            job.EntityId, job.Id, ctx.ResolvedQid, ct);
        await _coverArt.DownloadAndPersistAsync(job.EntityId, ctx.ResolvedQid, ct)
            .ConfigureAwait(false);
        await _operations.MarkBridgeSucceededAsync(ctx.Operation, job, ctx.ResolvedQid, ct).ConfigureAwait(false);
    }

    /// <summary>What follows a resolved Qid for every other kind: the full property fetch, the Series manifest, collections, organizing and cover art.</summary>
    internal async Task FinishAsync(
        BridgeJobContext ctx,
        ReconciliationAdapter reconAdapter,
        WorkLineage? lineage,
        CancellationToken ct)
    {
        var job = ctx.Job;
        ArgumentNullException.ThrowIfNull(ctx.ResolvedQid); // the finalizer calls this only for a job that has its Wikidata ID

        // Fetch full properties now that we have a QID.
        // Phase 6 QID dedup (E1): if a pre-fetched claims set was computed
        // for this QID group, use it directly — no HTTP call needed.
        // Otherwise fall back to FetchAsync (covers the single-job case and
        // any group whose representative FetchAsync failed).
        ctx.Step = "fetching the full Wikidata properties";
        await _operations.UpdateBridgeOperationStageAsync(ctx.Operation, MediaOperationStage.ProviderLookup, 75, "Fetching full Wikidata properties.", ct, new
        {
            qid = ctx.ResolvedQid,
            media_type = ctx.MediaType.ToString(),
        }).ConfigureAwait(false);

        IReadOnlyList<ProviderClaim> fullClaims;
        var structuredFetchCompleted = false;
        if (ctx.PreFetchedClaims is not null)
        {
            fullClaims = ctx.PreFetchedClaims;
            structuredFetchCompleted = true;
        }
        else
        {
            try
            {
                fullClaims = await reconAdapter.FetchAsync(
                    new ProviderLookupRequest
                    {
                        EntityId = job.EntityId,
                        EntityType = EntityType.MediaAsset,
                        MediaType = ctx.MediaType,
                        Title = ctx.TitleHint,
                        Year = ctx.YearHint,
                        PreResolvedQid = ctx.ResolvedQid,
                        FileLanguage = ctx.LanguageHint,
                        Isbn = ctx.FileIsbn,
                        Narrator = ctx.NarratorHint,
                    }, ct);
                structuredFetchCompleted = true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex,
                    "Full property fetch failed for QID {Qid} (entity {EntityId})",
                    ctx.ResolvedQid, job.EntityId);
                fullClaims = [];
            }
        }

        if (ctx.MediaType == MediaType.Comics && ctx.MatchedBy == "comic_series_rollup")
        {
            // A series record cannot replace an issue's title, artwork, synopsis or cast.
            fullClaims = fullClaims.Where(BridgeJobRules.IsRunFact).ToArray();
        }

        if (fullClaims.Count > 0)
        {
            await _operations.UpdateBridgeOperationStageAsync(ctx.Operation, MediaOperationStage.WritingArtifact, 85, "Persisting Wikidata claims.", ct, new
            {
                qid = ctx.ResolvedQid,
                claim_count = fullClaims.Count,
            }).ConfigureAwait(false);

            // Phase 3c: lineage-aware persist mirrors parent-scope
            // display claims (show_name, year, description, cover,
            // genre, cast) onto the parent Work — the show or series.
            await _claimWriter.PersistAndScoreWithLineageAsync(
                job.EntityId, fullClaims, reconAdapter.ProviderId, lineage, ct);

            // Phase 3b: route the QID and container fields onto the
            // correct Work, then upsert any catalog children.
            await _router.RouteToWorksAsync(lineage, job.EntityId, ctx.MediaType, ctx.ResolvedQid,
                fullClaims, ct);

            // Quick hydration runs the people pass after QID resolution. Keeping
            // it out of the bridge batch lets later media commit their QIDs
            // without waiting on person/image enrichment for earlier items.
        }

        if (structuredFetchCompleted)
        {
            await _structuredDiscovery.MarkStructuredDiscoveryObservedAsync(job.EntityId, lineage, ctx.MediaType, fullClaims, ct)
                .ConfigureAwait(false);
        }

        ctx.Step = "hydrating the Series manifest";
        await TryHydrateSeriesManifestAsync(job, ctx, lineage, ctx.ResolvedQid, fullClaims, ct);

        ctx.Step = "finalizing collections";
        await _collectionFinalization.FinalizeAsync(
            job.EntityId,
            CollectionFinalizationReason.QidResolved,
            ct).ConfigureAwait(false);

        await _postPipeline.EvaluateAndOrganizeAsync(
            job.EntityId, job.Id, ctx.ResolvedQid, ct);
        await _coverArt.DownloadAndPersistAsync(job.EntityId, ctx.ResolvedQid, ct)
            .ConfigureAwait(false);
        ctx.Step = "merging duplicate works";
        await TryMergeReadWorkIdentitiesAsync(ctx.MediaType, ct).ConfigureAwait(false);
        await _operations.MarkBridgeSucceededAsync(ctx.Operation, job, ctx.ResolvedQid, ct).ConfigureAwait(false);
    }

    private async Task TryMergeReadWorkIdentitiesAsync(MediaType mediaType, CancellationToken ct)
    {
        if (mediaType is not (MediaType.Books or MediaType.Audiobooks))
        {
            return;
        }

        try
        {
            var merged = await _workIdentityReconciliation.MergeDuplicateReadWorksByQidAsync(ct)
                .ConfigureAwait(false);
            if (merged > 0)
            {
                _logger.LogInformation(
                    "Wikidata: merged {Count} duplicate read work(s) after QID finalization.",
                    merged);
            }

            var aligned = await _workIdentityReconciliation.AlignAudiobookAuthorsWithBooksByQidAsync(ct)
                .ConfigureAwait(false);
            if (aligned > 0)
            {
                _logger.LogInformation(
                    "Wikidata: aligned author identities for {Count} audiobook work(s) after QID finalization.",
                    aligned);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Read work identity merge failed after Wikidata finalization; ingestion will continue.");
        }
    }

    internal async Task PrepareBookSeriesAsync(BridgeJobContext ctx, ReconciliationAdapter adapter, CancellationToken ct)
    {
        if (ctx.ResolvedQid is not { } qid || ctx.MediaType is not (MediaType.Books or MediaType.Audiobooks)
            || string.IsNullOrWhiteSpace(ctx.SeriesHint))
        {
            return;
        }

        ctx.Step = "checking the reading order";
        ctx.PreFetchedClaims ??= await adapter.FetchAsync(new ProviderLookupRequest
        {
            EntityId = ctx.Job.EntityId,
            EntityType = EntityType.MediaAsset,
            MediaType = ctx.MediaType,
            Title = ctx.TitleHint,
            Year = ctx.YearHint,
            PreResolvedQid = qid,
            FileLanguage = ctx.LanguageHint,
            Isbn = ctx.FileIsbn,
            Narrator = ctx.NarratorHint,
        }, ct).ConfigureAwait(false);
        await _seriesManifestHydration.PrepareBookSeriesAsync(ctx.MediaType, qid, ctx.SeriesHint,
            ctx.PreFetchedClaims, ct).ConfigureAwait(false);
    }

    private async Task TryHydrateSeriesManifestAsync(
        IdentityJob job,
        BridgeJobContext ctx,
        WorkLineage? lineage,
        string? resolvedQid,
        IReadOnlyList<ProviderClaim> fullClaims,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(resolvedQid))
        {
            return;
        }

        try
        {
            await _seriesManifestHydration.HydrateAsync(new SeriesManifestHydrationContext(
                AssetId: job.EntityId,
                WorkId: lineage?.TargetForSelfScope,
                ResolvedWorkQid: resolvedQid,
                MediaType: ctx.MediaType,
                Title: ctx.TitleHint ?? ctx.AlbumHint,
                SeriesHint: ctx.SeriesHint,
                Lineage: lineage,
                FullClaims: fullClaims), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex,
                "Series manifest hydration failed for job {JobId}; ingestion will continue",
                job.Id);
        }
    }
}
