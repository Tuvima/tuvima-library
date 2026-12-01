using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Services;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Providers.Workers.WikidataBridge;

/// <summary>Finishes an item whose Wikidata lookup found nothing: people, artwork and organizing run on the retail identity it keeps.</summary>
public sealed class BridgeRetainedIdentity
{
    private readonly IIdentityJobRepository _jobRepo;
    private readonly PersonEnrichmentWorker _personEnrichment;
    private readonly CoverArtWorker _coverArt;
    private readonly IEnrichmentConcurrencyLimiter _concurrency;
    private readonly IImageEnrichmentService _imageEnrichment;
    private readonly PostPipelineService _postPipeline;
    private readonly CollectionFinalizationService _collectionFinalization;
    private readonly ILogger<WikidataBridgeWorker> _logger;

    public BridgeRetainedIdentity(
        IIdentityJobRepository jobRepo,
        PersonEnrichmentWorker personEnrichment,
        CoverArtWorker coverArt,
        IEnrichmentConcurrencyLimiter concurrencyLimiter,
        IImageEnrichmentService imageEnrichment,
        PostPipelineService postPipeline,
        CollectionFinalizationService collectionFinalization,
        ILogger<WikidataBridgeWorker> logger)
    {
        _jobRepo = jobRepo;
        _personEnrichment = personEnrichment;
        _coverArt = coverArt;
        _concurrency = concurrencyLimiter;
        _imageEnrichment = imageEnrichment;
        _postPipeline = postPipeline;
        _collectionFinalization = collectionFinalization;
        _logger = logger;
    }

    internal async Task TryOrganizeRetainedRetailIdentityAsync(
        IdentityJob job,
        CancellationToken ct)
    {
        try
        {
            try
            {
                await _personEnrichment.EnrichFromClaimsAsync(job.EntityId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(
                    ex,
                    "Retained retail identity person enrichment failed for {EntityId}; continuing with artwork and organization",
                    job.EntityId);
            }

            // Retained retail identity still deserves the same cover-art sidecars
            // as QID-resolved items. Run artwork against the current media path
            // before promotion so AutoOrganize can carry poster/thumb/hero into
            // the final library folder.
            await _coverArt.DownloadAndPersistAsync(job.EntityId, wikidataQid: null, ct);

            // A retained TMDB identity still owns show, season, and episode
            // artwork even when Wikidata has no matching QID. Keep this in the
            // normal ingestion path so a clean ingest produces complete art.
            await _concurrency.RunAsync(
                EnrichmentWorkKind.TmdbArtwork,
                token => _imageEnrichment.EnrichWorkImagesAsync(job.EntityId, workQid: null, token),
                ct).ConfigureAwait(false);

            var organized = await _postPipeline.EvaluateAndOrganizeAsync(
                job.EntityId, job.Id, wikidataQid: null, ct,
                retainedRetailIdentity: true);
            if (organized)
            {
                await _collectionFinalization.FinalizeAsync(
                    job.EntityId,
                    CollectionFinalizationReason.RetainedRetailIdentity,
                    ct).ConfigureAwait(false);

                await _jobRepo.UpdateStateAsync(job.Id, IdentityJobState.ReadyWithoutUniverse, ct: ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "Post-bridge organization failed for retained retail identity {EntityId} — pipeline continues",
                job.EntityId);
        }
    }
}
