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
using MediaEngine.Providers.Workers.WikidataBridge;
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
            new MusicBrainzReleaseClient(new UnavailableHttpClientFactory(), rateLimiter, NullLogger<MusicBrainzReleaseClient>.Instance, new MediaEngine.TestSupport.DiscardedResponses()),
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
        var concurrency = concurrencyLimiter ?? NoopEnrichmentConcurrencyLimiter.Instance;
        var arrays = arrayRepo ?? EmptyRepositories.ValueArrays();
        var guard = lookupGuard ?? new AllowingExternalLookupGuard();
        var cover = coverArt;
        var images = imageEnrichment ?? new FindsNoImagesEnrichment();
        var finalization = collectionFinalization ?? new CollectionFinalizationService(
            new CollectionAssignmentService(collections, canonicalRepo, workRepo, NullLogger<CollectionAssignmentService>.Instance),
            new NothingToResolveParentCollection(),
            new SystemActivityRepository(db),
            NullLogger<CollectionFinalizationService>.Instance);
        var capability = capabilityStates ?? EmptyRepositories.CapabilityStates();

        // The parts are built the way the Engine's ingredient list builds them (health pass WP20).
        var settings = new BridgeResolutionSettings(configurationSnapshots ?? new LoaderBackedSnapshotProvider(configLoader), configLoader, new RetailCandidateRepository(db), claimRepo);
        var operations = new BridgeOperationRecorder(operationTracker ?? new NotRecordingOperationTracker(), capability, logger);
        var structured = new BridgeStructuredDiscovery(capability);
        var claimWriter = new BridgeClaimWriter(claimRepo, canonicalRepo, scoringEngine, configLoader, providers, arrays, logger);
        var router = new BridgeWorkRouter(claimRouter, workRepo, catalogUpsert, logger);
        var decisions = new BridgeIdentityDecisions(itemCanonical ?? EmptyRepositories.ItemCanonical(), logger);
        var fallbacks = new BridgeFallbackResolvers(workRepo, logger);
        var people = personEnrichment ?? new PersonEnrichmentWorker(
            claimRepo,
            canonicalRepo,
            new NothingToIdentifyRecursively(),
            new NothingToHarvest(),
            new PersonRepository(db),
            new FictionalEntityRepository(db),
            collections,
            NullLogger<PersonEnrichmentWorker>.Instance);
        var retained = new BridgeRetainedIdentity(jobRepo, people, cover, concurrency, images, postPipeline, finalization, logger);
        var followUp = new BridgeQidFollowUp(
            operations,
            claimWriter,
            router,
            structured,
            seriesManifestHydration ?? new WikidataSeriesManifestHydrationService(
                new WikidataReconciler(new HttpClient(new UnavailableHandler())),
                new SeriesManifestRepository(db),
                collections,
                configLoader,
                NullLogger<WikidataSeriesManifestHydrationService>.Instance),
            finalization,
            postPipeline,
            cover,
            workIdentityReconciliation ?? new NothingToReconcileWorkIdentities(),
            logger);
        var finalizer = new BridgeJobFinalizer(
            jobRepo, outcomeFactory, timeline, bridgeIdRepo, bridgeIdHelper, workRepo, claimWriter, router, operations, decisions, fallbacks, retained, followUp, logger);
        var contextLoader = new BridgeContextLoader(workRepo, bridgeIdRepo, canonicalRepo, arrays, bridgeIdHelper, settings, decisions, logger);
        var batchResolver = new BridgeBatchResolver(settings, operations, fallbacks, logger);
        var batchFinisher = new BridgeBatchFinisher(finalizer, settings, operations, jobRepo, candidateRepo, logger);
        var poller = new BridgeBatchPoller(
            jobRepo, guard, providers, operations, settings, contextLoader, batchResolver, batchFinisher, retained, logger);
        var singleJob = new BridgeSingleJobResolver(
            providers, jobRepo, candidateRepo, workRepo, bridgeIdRepo, canonicalRepo, arrays, bridgeIdHelper, settings, decisions, fallbacks, finalizer, retained, logger);
        var propertyFetch = new BridgeManualPropertyFetch(providers, canonicalRepo, workRepo, claimWriter, structured, logger);
        var preview = new BridgeMatchPreview(
            providers, jobRepo, workRepo, bridgeIdRepo, canonicalRepo, bridgeIdHelper, settings, retailMatchScoring ?? new NoMatchRetailScoring());
        return new WikidataBridgeWorker(concurrency, poller, singleJob, propertyFetch, preview);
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
