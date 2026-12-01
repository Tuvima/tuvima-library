// Linked into the Ingestion and Providers test projects (see each .csproj).
using System.Net;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Intelligence.Contracts;
using MediaEngine.Intelligence.Models;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Providers.Services;
using MediaEngine.Providers.Workers;
using MediaEngine.Providers.Workers.Retail;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Tuvima.Wikidata;

namespace MediaEngine.TestSupport;

/// <summary>
/// Builds the retail-match and Wikidata-bridge workers the way the Engine does: every service helper is present (health pass WP5).
/// A test passes the helpers it cares about by name; the rest are explicit stand-ins from <c>tests/Shared/RequiredHelperDoubles.cs</c>
/// that record nothing, block nothing and find nothing.
/// </summary>
internal static class PipelineWorkerFactory
{
    public static RetailMatchWorker RetailMatch(
        IIdentityJobRepository jobRepo,
        IRetailCandidateRepository candidateRepo,
        StageOutcomeFactory outcomeFactory,
        TimelineRecorder timeline,
        IEnumerable<IExternalMetadataProvider> providers,
        IRetailMatchScoringService retailScoring,
        IMetadataClaimRepository claimRepo,
        ICanonicalValueRepository canonicalRepo,
        IScoringEngine scoringEngine,
        IConfigurationLoader configLoader,
        IBridgeIdRepository bridgeIdRepo,
        IWorkRepository workRepo,
        WorkClaimRouter claimRouter,
        IHttpClientFactory httpFactory,
        PostPipelineService postPipeline,
        ILogger<RetailMatchWorker> logger,
        IEnrichmentConcurrencyLimiter? concurrencyLimiter = null,
        ICanonicalValueArrayRepository? arrayRepo = null,
        CoverArtWorker? coverArtWorker = null,
        IPipelineExecutionSnapshotProvider? configurationSnapshots = null,
        IMediaOperationRepository? operations = null,
        TmdbTvSuggestionService? tvSuggestions = null,
        IMediaAssetCoverageRepository? coverageRepo = null,
        ITvEpisodeRangeCatalogue? rangeCatalogue = null,
        IExternalLookupGuard? lookupGuard = null,
        IPinnedMatchGuard? pinnedGuard = null)
    {
        var rateLimiter = new ProviderRateLimiterCoordinator();
        var tmdbClient = new TmdbRetailClient(httpFactory, new RetailRequestBuilder(), rateLimiter, NullLogger<TmdbRetailClient>.Instance);
        var tvdbClient = new ProviderApiClient(configLoader, httpFactory, rateLimiter);
        var concurrency = concurrencyLimiter ?? NoopEnrichmentConcurrencyLimiter.Instance;
        var arrays = arrayRepo ?? EmptyRepositories.ValueArrays();
        var cover = coverArtWorker ?? NewCoverArtWorker(canonicalRepo, workRepo);
        var appleClient = new AppleRetailClient(httpFactory, new RetailRequestBuilder(), rateLimiter, NullLogger<AppleRetailClient>.Instance);
        var candidateScorer = new RetailCandidateScorer();

        // The parts are built the way the Engine's ingredient list builds them (health pass WP20).
        var settings = new RetailExecutionSettings(configurationSnapshots ?? new LoaderBackedSnapshotProvider(configLoader), providers);
        var fileHints = new RetailFileHints(claimRepo, canonicalRepo, arrays);
        var claimWriter = new RetailClaimWriter(claimRepo, canonicalRepo, arrays, scoringEngine, configLoader, providers, bridgeIdRepo, claimRouter, workRepo, logger);
        var people = new RetailPeopleEnrichment(operations ?? EmptyRepositories.Operations());
        var rangeLinker = new TvEpisodeRangeLinker(
            bridgeIdRepo,
            coverageRepo ?? EmptyRepositories.Coverage(),
            rangeCatalogue ?? new TvdbEpisodeRangeCatalogue(tvdbClient),
            workRepo,
            logger);
        var tvSuggester = new MovieAsTvSuggester(
            tvSuggestions ?? new TmdbTvSuggestionService(tmdbClient, NullLogger<TmdbTvSuggestionService>.Instance),
            settings);
        var ownedBook = new OwnedBookFallbackLinker(jobRepo, workRepo, timeline, logger);
        var manifestWriter = new MusicAlbumManifestWriter(
            appleClient,
            canonicalRepo,
            new MusicBrainzReleaseClient(new UnavailableHttpClientFactory(), rateLimiter, NullLogger<MusicBrainzReleaseClient>.Instance),
            providers,
            logger);
        var attempts = new RetailProviderAttempts(providers, retailScoring, candidateScorer, claimWriter, settings, logger);
        var outcomeWriter = new RetailOutcomeWriter(
            jobRepo, outcomeFactory, timeline, postPipeline, cover, claimWriter, ownedBook, people, tvSuggester, logger);
        var processor = new RetailJobProcessor(
            jobRepo, candidateRepo, workRepo, providers, settings, fileHints, attempts, manifestWriter, rangeLinker, outcomeWriter, logger);
        var jobRunner = new RetailJobRunner(jobRepo, settings, processor, logger);
        var trackApplier = new RetailMusicTrackApplier(
            candidateRepo, jobRepo, workRepo, outcomeFactory, timeline, retailScoring, candidateScorer, postPipeline, cover, claimWriter, people, logger);
        var musicBatch = new RetailMusicBatch(
            concurrency, jobRepo, workRepo, appleClient, providers, settings, fileHints, processor, trackApplier, manifestWriter, logger);
        var tvBatch = new RetailTvBatch(concurrency, jobRepo, settings, fileHints, processor, logger);
        return new RetailMatchWorker(
            jobRepo,
            lookupGuard ?? new AllowingExternalLookupGuard(),
            pinnedGuard ?? new NothingPinnedMatchGuard(),
            concurrency,
            settings,
            processor,
            jobRunner,
            musicBatch,
            tvBatch,
            logger);
    }

    public static WikidataBridgeWorker WikidataBridge(
        IIdentityJobRepository jobRepo,
        IWikidataCandidateRepository candidateRepo,
        StageOutcomeFactory outcomeFactory,
        TimelineRecorder timeline,
        BridgeIdHelper bridgeIdHelper,
        IEnumerable<IExternalMetadataProvider> providers,
        IBridgeIdRepository bridgeIdRepo,
        IMetadataClaimRepository claimRepo,
        ICanonicalValueRepository canonicalRepo,
        IScoringEngine scoringEngine,
        IConfigurationLoader configLoader,
        IWorkRepository workRepo,
        WorkClaimRouter claimRouter,
        CatalogUpsertService catalogUpsert,
        PostPipelineService postPipeline,
        CoverArtWorker coverArt,
        ILogger<WikidataBridgeWorker> logger,
        IEnrichmentConcurrencyLimiter? concurrencyLimiter = null,
        ICanonicalValueArrayRepository? arrayRepo = null,
        WikidataSeriesManifestHydrationService? seriesManifestHydration = null,
        PersonEnrichmentWorker? personEnrichment = null,
        IMediaOperationTracker? operationTracker = null,
        IEntityCapabilityStateRepository? capabilityStates = null,
        CollectionFinalizationService? collectionFinalization = null,
        IWorkIdentityReconciliationService? workIdentityReconciliation = null,
        IPipelineExecutionSnapshotProvider? configurationSnapshots = null,
        IRetailMatchScoringService? retailMatchScoring = null,
        IImageEnrichmentService? imageEnrichment = null,
        IExternalLookupGuard? lookupGuard = null,
        IItemCanonicalRepository? itemCanonical = null)
    {
        var db = EmptyDataStore.Connection;
        var collections = new CollectionRepository(db);
        return new WikidataBridgeWorker(
            jobRepo,
            candidateRepo,
            outcomeFactory,
            timeline,
            bridgeIdHelper,
            providers,
            bridgeIdRepo,
            claimRepo,
            canonicalRepo,
            scoringEngine,
            configLoader,
            workRepo,
            claimRouter,
            catalogUpsert,
            postPipeline,
            coverArt,
            logger,
            concurrencyLimiter ?? NoopEnrichmentConcurrencyLimiter.Instance,
            arrayRepo ?? EmptyRepositories.ValueArrays(),
            seriesManifestHydration ?? new WikidataSeriesManifestHydrationService(
                new WikidataReconciler(new HttpClient(new UnavailableHandler())),
                new SeriesManifestRepository(db),
                collections,
                configLoader,
                NullLogger<WikidataSeriesManifestHydrationService>.Instance),
            personEnrichment ?? new PersonEnrichmentWorker(
                claimRepo,
                canonicalRepo,
                new NothingToIdentifyRecursively(),
                new NothingToHarvest(),
                new PersonRepository(db),
                new FictionalEntityRepository(db),
                collections,
                NullLogger<PersonEnrichmentWorker>.Instance),
            operationTracker ?? new NotRecordingOperationTracker(),
            capabilityStates ?? EmptyRepositories.CapabilityStates(),
            collectionFinalization ?? new CollectionFinalizationService(
                new CollectionAssignmentService(collections, canonicalRepo, workRepo, NullLogger<CollectionAssignmentService>.Instance),
                new NothingToResolveParentCollection(),
                new SystemActivityRepository(db),
                NullLogger<CollectionFinalizationService>.Instance),
            workIdentityReconciliation ?? new NothingToReconcileWorkIdentities(),
            configurationSnapshots ?? new LoaderBackedSnapshotProvider(configLoader),
            retailMatchScoring ?? new NoMatchRetailScoring(),
            imageEnrichment ?? new FindsNoImagesEnrichment(),
            lookupGuard ?? new AllowingExternalLookupGuard(),
            itemCanonical ?? EmptyRepositories.ItemCanonical());
    }

    /// <summary>A cover-art worker over the empty data store whose downloads go nowhere (every server answers "unavailable").</summary>
    internal static CoverArtWorker NewCoverArtWorker(ICanonicalValueRepository canonicalRepo, IWorkRepository workRepo) =>
        new(
            new MediaAssetRepository(EmptyDataStore.Connection),
            canonicalRepo,
            workRepo,
            new ImageCacheRepository(EmptyDataStore.Connection),
            new UnavailableHttpClientFactory(),
            new AssetPathService(Path.Combine(Path.GetTempPath(), "tuvima-provider-tests")),
            NullLogger<CoverArtWorker>.Instance);

    /// <summary>A provider server that is down: every request is answered "service unavailable" and nothing leaves the machine.</summary>
    private sealed class UnavailableHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new UnavailableHandler());
    }

    private sealed class UnavailableHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }

    private sealed class NothingToIdentifyRecursively : IRecursiveIdentityService
    {
        public Task<IReadOnlyList<HarvestRequest>> EnrichAsync(Guid mediaAssetId, IReadOnlyList<PersonReference> persons, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<HarvestRequest>>([]);
    }

    private sealed class NothingToHarvest : IMetadataHarvestingService
    {
        public int PendingCount => 0;

        public ValueTask EnqueueAsync(HarvestRequest request, CancellationToken ct = default) => ValueTask.CompletedTask;

        public Task ProcessSynchronousAsync(HarvestRequest request, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NothingToResolveParentCollection : IParentCollectionResolver
    {
        public Task ResolveParentCollectionAsync(Guid collectionId, CancellationToken ct = default) => Task.CompletedTask;
    }
}
