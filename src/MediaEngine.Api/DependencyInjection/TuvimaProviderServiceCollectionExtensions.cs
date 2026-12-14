using MediaEngine.Api.Services;
using MediaEngine.Api.Services.Plugins.Sources;
using MediaEngine.Api.Services.Review;
using MediaEngine.Application.DependencyInjection;
using MediaEngine.Application.Enrichment;
using MediaEngine.Application.Metadata;
using MediaEngine.Application.Pipeline;
using MediaEngine.Application.Plugins.Sources;
using MediaEngine.Application.ProviderStatus;
using MediaEngine.Application.Review;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Services;
using MediaEngine.Identity.Contracts;
using MediaEngine.Providers.Adapters;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Providers.Providers;
using MediaEngine.Providers.Services;
using MediaEngine.Providers.Services.StashBox;
using MediaEngine.Providers.Services.Vault;
using MediaEngine.Providers.Workers;
using MediaEngine.Providers.Workers.Retail;
using MediaEngine.Providers.Workers.WikidataBridge;

namespace MediaEngine.Api.DependencyInjection;

public static class TuvimaProviderServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaProviders(
        this IServiceCollection services,
        IConfigurationLoader configLoader)
    {
        foreach (var clientName in new[] { BundledProviderPlugins.MovieDatabase, "list_source_" + BundledProviderPlugins.MovieDatabase })
        {
            services.AddHttpClient(clientName).AddHttpMessageHandler(() => new ProviderReadTokenHandler());
        }

        AddHttpClientsAndConfiguredProviders(services, configLoader);
        AddWikidataReconciler(services, configLoader);
        AddReconciliationProvider(services, configLoader);

        services.AddSingleton<MetadataHarvestQueue>();
        services.AddSingleton<IMetadataHarvestQueueAdmission>(sp =>
            sp.GetRequiredService<MetadataHarvestQueue>());
        services.AddSingleton<MetadataHarvestingService>();
        services.AddSingleton<IMetadataHarvestingService>(sp =>
            sp.GetRequiredService<MetadataHarvestingService>());
        services.AddSingleton<IRecursiveIdentityService, RecursiveIdentityService>();
        services.AddSingleton<PipelineExecutionSnapshotProvider>();
        services.AddSingleton<IPipelineExecutionSnapshotProvider>(sp =>
            sp.GetRequiredService<PipelineExecutionSnapshotProvider>());
        services.AddSingleton<IPersonReconciliationService, PersonReconciliationService>();

        services.AddSingleton<INarrativeRootResolver, NarrativeRootResolver>();
        services.AddSingleton<IRecursiveFictionalEntityService, RecursiveFictionalEntityService>();
        services.AddSingleton<IRelationshipPopulationService, RelationshipPopulationService>();
        services.AddSingleton<IWorkAdaptationEdgeService, WorkAdaptationEdgeService>();
        services.AddSingleton<IUniverseGraphQueryService, UniverseGraphQueryService>();
        services.AddSingleton<IArtworkPaletteService, ArtworkPaletteService>();
        services.AddSingleton<ILoreDeltaService, LoreDeltaService>();
        services.AddSingleton<IEraActorResolverService, EraActorResolverService>();
        services.AddSingleton<ImageDownloadCoordinator>();
        services.AddSingleton<IEpisodeFrameSource, MediaEngine.Application.Enrichment.EpisodeFrameSource>();
        // The editor's "Frames from the video" strip (review mock-ups 2026-11-18, D2): frames cached beside the other derived pictures.
        services.AddSingleton(sp => new MediaEngine.Processors.VideoFrameCandidateService(
            sp.GetRequiredService<MediaEngine.Processors.VideoFrameExtractor>(),
            sp.GetService<IFFmpegService>(),
            Path.Combine(sp.GetRequiredService<AssetPathService>().DerivedRoot, "video-frame-strip"),
            sp.GetService<Microsoft.Extensions.Logging.ILogger<MediaEngine.Processors.VideoFrameCandidateService>>()));
        services.AddSingleton<VideoFrameArtworkService>();
        services.AddSingleton<ImageEnrichmentService>();
        services.AddSingleton<IImageEnrichmentService>(sp => sp.GetRequiredService<ImageEnrichmentService>());
        services.AddSingleton<IHydrationPipelineService, SynchronousIdentityPipelineService>();
        services.AddTuvimaReviewArea();
        services.AddScoped<MediaTypeReclassifyService>();
        services.AddScoped<IReviewChoiceApplier, ReviewChoiceApplier>();

        services.AddSingleton<BridgeIdHelper>();
        services.AddSingleton<StageOutcomeFactory>();
        services.AddSingleton<TimelineRecorder>();
        // The explicit "no outside contact" check every worker and sweep makes for a library that never looks anything up (Library setup D38).
        services.AddSingleton<IExternalLookupGuard, ConfiguredExternalLookupGuard>();
        // A match a person applied is never re-identified by a scan or an automatic job (universal editor v5, D8).
        services.AddSingleton<IPinnedMatchGuard, PinnedMatchGuard>();
        services.AddSingleton<CoverArtWorker>();
        services.AddSingleton<PersonImageEnrichmentWorker>();
        services.AddSingleton<PersonEnrichmentWorker>();
        services.AddSingleton<ChildEntityWorker>();
        services.AddSingleton<FictionalEntityWorker>();
        services.AddSingleton<DescriptionEnrichmentWorker>();
        services.AddSingleton<TextTrackEnrichmentWorker>();
        services.AddSingleton<ILocalTextTrackImporter>(sp => sp.GetRequiredService<TextTrackEnrichmentWorker>());
        services.AddSingleton<IEnrichmentService, EnrichmentService>();
        services.AddSingleton<IUniverseEnrichmentScheduler>(sp =>
            sp.GetRequiredService<UniverseEnrichmentService>());
        services.AddSingleton<SeriesAmbiguityReviewer>();
        services.AddSingleton<SeriesPlacementChoiceService>();
        services.AddSingleton<CollectionAssignmentService>();
        services.AddSingleton<CollectionFinalizationService>();
        services.AddSingleton<WikidataSeriesManifestHydrationService>();
        services.AddSingleton<RetailRequestBuilder>();
        services.AddSingleton<IProviderRateLimiterCoordinator, ProviderRateLimiterCoordinator>();
        services.AddSingleton<AppleRetailClient>();
        services.AddSingleton<MusicBrainzReleaseClient>();
        // Retail-match services that still name TMDB; they move with the Plugins work (WP20).
        services.AddSingleton<TmdbRetailClient>();
        services.AddSingleton<TmdbTvSuggestionService>();
        services.AddSingleton<ITmdbSeasonEpisodeCatalogue, TmdbSeasonEpisodeCatalogue>();
        services.AddSingleton<ITvEpisodeCrosswalk, TvEpisodeCrosswalk>();
        services.AddSingleton<ProviderApiClient>();
        // The TV episode list the retail worker checks a multi-episode file against.
        services.AddSingleton<ITvEpisodeRangeCatalogue>(sp => TvEpisodeRangeCatalogues.FromProviderClient(sp.GetRequiredService<ProviderApiClient>()));
        AddOrderedProviders(services, configLoader);
        services.AddSingleton<RetailCandidateScorer>();
        // The retail matcher's steps (health pass WP20): each part owns one step and takes only the helpers that step uses.
        services.AddSingleton<RetailExecutionSettings>();
        services.AddSingleton<RetailFileHints>();
        services.AddSingleton<RetailClaimWriter>();
        services.AddSingleton<RetailPeopleEnrichment>();
        services.AddSingleton<TvEpisodeRangeLinker>();
        services.AddSingleton<MovieAsTvSuggester>();
        services.AddSingleton<OwnedBookFallbackLinker>();
        services.AddSingleton<MusicAlbumManifestWriter>();
        services.AddSingleton<RetailProviderAttempts>();
        services.AddSingleton<RetailOutcomeWriter>();
        services.AddSingleton<RetailJobProcessor>();
        services.AddSingleton<RetailJobRunner>();
        services.AddSingleton<RetailMusicTrackApplier>();
        services.AddSingleton<RetailMusicBatch>();
        services.AddSingleton<RetailTvBatch>();
        services.AddSingleton<RetailMatchWorker>();
        // The Wikidata matcher's steps (health pass WP20): each part owns one step and takes only the helpers that step uses.
        services.AddSingleton<BridgeResolutionSettings>();
        services.AddSingleton<BridgeOperationRecorder>();
        services.AddSingleton<BridgeStructuredDiscovery>();
        services.AddSingleton<BridgeClaimWriter>();
        services.AddSingleton<BridgeWorkRouter>();
        services.AddSingleton<BridgeIdentityDecisions>();
        services.AddSingleton<BridgeFallbackResolvers>();
        services.AddSingleton<BridgeRetainedIdentity>();
        services.AddSingleton<BridgeQidFollowUp>();
        services.AddSingleton<BridgeJobFinalizer>();
        services.AddSingleton<BridgeContextLoader>();
        services.AddSingleton<BridgeBatchResolver>();
        services.AddSingleton<BridgeBatchFinisher>();
        services.AddSingleton<BridgeBatchPoller>();
        services.AddSingleton<BridgeSingleJobResolver>();
        services.AddSingleton<BridgeManualPropertyFetch>();
        services.AddSingleton<BridgeMatchPreview>();
        services.AddSingleton<WikidataBridgeWorker>();
        services.AddSingleton<WikidataMatchPreviewService>();
        services.AddSingleton<QuickHydrationWorker>();
        services.AddSingleton<IIdentityPipelineSignal, IdentityPipelineSignal>();
        services.AddSingleton<PostPipelineService>();

        services.AddTuvimaProviderStatusArea();
        services.AddSingleton<InitialSweepCommandService>();
        services.AddSingleton<IInitialSweepCommandService>(sp =>
            sp.GetRequiredService<InitialSweepCommandService>());
        services.AddSingleton<UniverseEnrichmentService>();
        services.AddSingleton<EnrichmentRefreshScheduleService>();
        return services;
    }

    private static void AddHttpClientsAndConfiguredProviders(
        IServiceCollection services,
        IConfigurationLoader configLoader)
    {
        services.AddTuvimaHttpClient(
            "wikidata_reconciliation",
            TimeSpan.FromSeconds(30));
        services.AddTuvimaHttpClient("cover_download", TimeSpan.FromSeconds(20));
        // The YouTube lookup follows no redirects, so a thumbnail address can never lead to another host.
        services.AddTuvimaHttpClient(YoutubeVideoLookup.HttpClientName, TimeSpan.FromSeconds(10), addStandardResilience: false)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddSingleton<IVideoOnlineLookup, YoutubeVideoLookup>();
        // Stash-box (the Official adult-only plugin): no redirects, so the account key and a cover address can never lead to another host.
        // IProviderAudienceGate is the one place that keeps Vault items to adult-only providers and every other provider away from them.
        services.AddTuvimaHttpClient(StashBoxClient.HttpClientName, TimeSpan.FromSeconds(15), addStandardResilience: false)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddTuvimaHttpClient(StashBoxClient.CoverHttpClientName, TimeSpan.FromSeconds(15), addStandardResilience: false)
            .ConfigurePrimaryHttpMessageHandler(StashBoxPublicConnect.CreateHandler);
        services.AddSingleton<StashBoxClient>();
        services.AddSingleton<IStashBoxSettings, StashBoxSettings>();
        services.AddSingleton<StashBoxVideoLookup>();
        services.AddSingleton<IAdultVideoLookup>(sp => sp.GetRequiredService<StashBoxVideoLookup>());
        services.AddSingleton<IAdultVideoSearch>(sp => sp.GetRequiredService<StashBoxVideoLookup>());
        services.AddSingleton<IProviderAudienceGate, ProviderAudienceGate>();
        // The Vault ingestion path (WP12): name patterns from config/vault_naming.json, field and artwork checks, Identify, and the
        // hook the ingestion engine calls for each file registered in a Vault library.
        services.AddSingleton<VaultNamingConfigurationProvider>();
        services.AddSingleton<VaultFileNameReader>();
        services.AddSingleton<VaultRecordApplier>();
        services.AddSingleton<VaultVideoDetailsService>();
        services.AddSingleton<VaultIdentifyService>();
        services.AddSingleton<IVaultIngestionHook, VaultIngestionHook>();
        services.AddTuvimaHttpClient("headshot_download", TimeSpan.FromSeconds(20));
        // Plugin tools can legitimately run for several minutes. The standard
        // resilience pipeline's much shorter attempt timeout would silently
        // change that contract, so retain the original long-running client.
        services.AddTuvimaHttpClient(
            "plugin_tools",
            TimeSpan.FromMinutes(10),
            addStandardResilience: false);
        services.AddTuvimaHttpClient("plugin_catalog", TimeSpan.FromSeconds(15));
        // Plugin packages (install and update): a larger file than the directory list, fetched once, so no automatic retry.
        services.AddTuvimaHttpClient("plugin_package", TimeSpan.FromMinutes(2), addStandardResilience: false);
        // The plugin web connection. Redirects are not followed by the handler: the Library follows them itself, one hop at
        // a time, so every hop is checked against the places the plugin declared. The standard retry pipeline is left off
        // because a hidden retry would send more requests than the plugin's requests-a-minute limit counts.
        services.AddTuvimaHttpClient("plugin_http", TimeSpan.FromSeconds(30), addStandardResilience: false)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });

        services.AddTuvimaHttpClient(BundledProviderPlugins.Fanart, TimeSpan.FromSeconds(12), addStandardResilience: false)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .ConfigureHttpClient(client => client.MaxResponseContentBufferSize = 2 * 1024 * 1024)
            .RedactLoggedHeaders(["api-key", "client-key"]);
        services.AddSingleton<FanartArtworkProvider>();

        var providerConfigurations = configLoader.LoadAllProviders();

        // The sources of switched-on plugins are built by LiveMetadataProviders so they can join while the Engine runs.
        services.AddSingleton(new ProviderStartupSnapshot(
            LiveMetadataProviders.IsPluginSource(providerConfigurations).Where(config => config.Enabled).Select(config => config.Name)));
        services.AddSingleton<LiveMetadataProviders>();
        services.AddSingleton<IMetadataSourceRefresher>(sp => sp.GetRequiredService<LiveMetadataProviders>());
        services.AddSingleton<IEnumerable<IExternalMetadataProvider>>(sp => sp.GetRequiredService<LiveMetadataProviders>());
        foreach (var providerConfig in ConfigDrivenProviders(providerConfigurations).Where(config => config.RegistrationOrder <= 0))
        {
            RegisterConfigDrivenProvider(services, providerConfig);
        }

        foreach (var providerConfig in providerConfigurations
                     .Where(config => string.Equals(
                         config.AdapterType,
                         "text_track",
                         StringComparison.OrdinalIgnoreCase)))
        {
            var clientRegistration = services.AddTuvimaHttpClient(
                providerConfig.Name,
                TimeSpan.FromSeconds(providerConfig.HttpClient?.TimeoutSeconds ?? 15),
                providerConfig.HttpClient?.UserAgent);
            var http = providerConfig.TextTrack?.Http;
            if (http is { AllowAutoRedirect: false })
            {
                // Credentials must never follow an unverified download redirect.
                clientRegistration.ConfigurePrimaryHttpMessageHandler(() =>
                    new HttpClientHandler { AllowAutoRedirect = false });
            }

            if (http is { MaxResponseBufferBytes: > 0 })
            {
                clientRegistration.ConfigureHttpClient(client =>
                    client.MaxResponseContentBufferSize = http.MaxResponseBufferBytes);
            }

            var capturedConfig = providerConfig;
            services.AddSingleton<ITextTrackProvider>(sp =>
                new TextTrackProviderAdapter(
                    capturedConfig,
                    sp.GetRequiredService<IHttpClientFactory>(),
                    sp.GetRequiredService<IProviderHealthMonitor>(),
                    sp.GetRequiredService<ILogger<TextTrackProviderAdapter>>(),
                    sp.GetRequiredService<IProviderRateLimiterCoordinator>(),
                    sp.GetRequiredService<IProviderResponseCacheRepository>()));
        }
    }

    private static IEnumerable<ProviderConfiguration> ConfigDrivenProviders(IEnumerable<ProviderConfiguration> configurations) =>
        configurations.Where(config => config.PluginId is null
            && string.Equals(config.AdapterType, "config_driven", StringComparison.OrdinalIgnoreCase));

    private static void RegisterConfigDrivenProvider(IServiceCollection services, ProviderConfiguration providerConfig)
    {
        var budget = ProviderResourceBudget.Create(providerConfig, TimeProvider.System);
        var client = services.AddTuvimaHttpClient(
            providerConfig.Name,
            TimeSpan.FromSeconds(providerConfig.HttpClient?.TimeoutSeconds ?? 10),
            providerConfig.HttpClient?.UserAgent, addStandardResilience: budget is null);
        if (budget is not null)
        {
            // The job runner owns retry deadlines. Preserve ordinary HTTP retries for other failures.
            client.AddStandardResilienceHandler(options =>
            {
                var retry = options.Retry.ShouldHandle;
                options.Retry.ShouldHandle = args =>
                    args.Outcome.Exception is MediaEngine.Domain.Jobs.RateLimitedDependencyException
                    || (int?)args.Outcome.Result?.StatusCode is 429 or 420
                        ? ValueTask.FromResult(false) : retry(args);
            });
            client.AddHttpMessageHandler(() => new ProviderResourceLimitHandler(budget));
        }

        var capturedConfig = providerConfig;
        services.AddKeyedSingleton<IExternalMetadataProvider>(LiveMetadataProviders.StartupKey, (sp, _) =>
            new ConfigDrivenAdapter(
                capturedConfig,
                sp.GetRequiredService<IHttpClientFactory>(),
                sp.GetRequiredService<ILogger<ConfigDrivenAdapter>>(),
                sp.GetRequiredService<IProviderHealthMonitor>(),
                sp.GetRequiredService<IProviderResponseCacheRepository>(),
                sp.GetRequiredService<IProviderRateLimiterCoordinator>(),
                sp.GetRequiredService<ProviderApiClient>()));
    }

    /// <summary>
    /// Providers whose file sets <c>registration_order</c> above 0: they register after the ordinary
    /// file-based providers and the built-in reconciliation provider, lowest number first.
    /// Registration order decides enumeration order, which decides which provider answers first.
    /// </summary>
    private static void AddOrderedProviders(IServiceCollection services, IConfigurationLoader configLoader)
    {
        foreach (var providerConfig in ConfigDrivenProviders(configLoader.LoadAllProviders())
                     .Where(config => config.RegistrationOrder > 0)
                     .OrderBy(config => config.RegistrationOrder))
        {
            RegisterConfigDrivenProvider(services, providerConfig);
        }
    }

    private static void AddWikidataReconciler(
        IServiceCollection services,
        IConfigurationLoader configLoader)
    {
        var coreConfig = configLoader.LoadCore();
        var durableCache = new MediaEngine.Providers.Services.DurableWikidataResponseCache();
        var options = new Tuvima.Wikidata.WikidataReconcilerOptions
        {
            ResponseCache = durableCache,
            MaxInlineRetryAfter = TimeSpan.FromSeconds(2),
            ResponseCacheTtl = TimeSpan.FromHours(24),
            UserAgent = TuvimaHttpClientRegistration.CanonicalUserAgent,
            Language = coreConfig.Language.Metadata,
            MaxLag = 0,
            // Titles being processed at the same time share item lookups; a longer wait fills batches better
            // and costs nothing while the 3-a-second Wikidata limit is the bottleneck.
            EntityBatchWindow = TimeSpan.FromMilliseconds(400),
            TypeHierarchyDepth = 3,
            WikidataRateLimit = new Tuvima.Wikidata.ProviderRateLimitOptions
            {
                MaxConcurrentRequests = 3,
                RequestsPerSecond = 3,
                MaxBatchSize = 50,
            },
            WikipediaRateLimit = new Tuvima.Wikidata.ProviderRateLimitOptions
            {
                MaxConcurrentRequests = 3,
                RequestsPerSecond = 3,
                MaxBatchSize = 50,
            },
            CommonsRateLimit = new Tuvima.Wikidata.ProviderRateLimitOptions
            {
                MaxConcurrentRequests = 2,
                RequestsPerSecond = 2,
                MaxBatchSize = 50,
            },
            IncludeSitelinkLabels = true,
            UniqueIdProperties = new HashSet<string>
            {
                "P213", "P214", "P227", "P244", "P268", "P269", "P349",
                "P496", "P906", "P1006", "P1015", "P1566", "P2427",
                "P212", "P957", "P345", "P4947", "P5749", "P434", "P436",
            },
        };

        // Tuvima.Wikidata owns retries and concurrency, so this one intentionally
        // skips the app-level resilience handler.
        services.AddTuvimaHttpClient(
            "WikidataReconciliation",
            options.Timeout,
            options.UserAgent,
            addStandardResilience: false);
        services.AddSingleton(sp =>
        {
            var client = sp.GetRequiredService<IHttpClientFactory>()
                .CreateClient("WikidataReconciliation");
            durableCache.Attach(
                sp.GetService<IProviderResponseCacheRepository>(),
                sp.GetService<ILoggerFactory>()?.CreateLogger("DurableWikidataResponseCache"));
            return new Tuvima.Wikidata.WikidataReconciler(client, options);
        });
        services.AddSingleton(sp => sp.GetRequiredService<Tuvima.Wikidata.WikidataReconciler>().Reconcile);
        services.AddSingleton(sp => sp.GetRequiredService<Tuvima.Wikidata.WikidataReconciler>().Entities);
        services.AddSingleton(sp => sp.GetRequiredService<Tuvima.Wikidata.WikidataReconciler>().Wikipedia);
        services.AddSingleton(sp => sp.GetRequiredService<Tuvima.Wikidata.WikidataReconciler>().Editions);
        services.AddSingleton(sp => sp.GetRequiredService<Tuvima.Wikidata.WikidataReconciler>().Children);
        services.AddSingleton(sp => sp.GetRequiredService<Tuvima.Wikidata.WikidataReconciler>().Authors);
        services.AddSingleton(sp => sp.GetRequiredService<Tuvima.Wikidata.WikidataReconciler>().Labels);
        services.AddSingleton(sp => sp.GetRequiredService<Tuvima.Wikidata.WikidataReconciler>().Persons);
        services.AddSingleton(sp => sp.GetRequiredService<Tuvima.Wikidata.WikidataReconciler>().Bridge);
    }

    private static void AddReconciliationProvider(
        IServiceCollection services,
        IConfigurationLoader configLoader)
    {
        var reconciliationConfig =
            configLoader.LoadConfig<ReconciliationProviderConfig>(
                "providers",
                "wikidata_reconciliation");
        if (reconciliationConfig is null)
        {
            Console.Error.WriteLine(
                "[WARN] config/providers/wikidata_reconciliation.json not found - " +
                "ReconciliationAdapter will not be registered.");
            return;
        }

        services.AddSingleton(sp =>
            new CommonsImageResolver(
                reconciliationConfig,
                sp.GetRequiredService<IHttpClientFactory>(),
                sp.GetRequiredService<ILogger<CommonsImageResolver>>()));
        services.AddSingleton(sp =>
            new ReconciliationAdapter(
                reconciliationConfig,
                sp.GetRequiredService<IHttpClientFactory>(),
                sp.GetRequiredService<ILogger<ReconciliationAdapter>>(),
                sp.GetRequiredService<IFuzzyMatchingService>(),
                sp.GetRequiredService<IProviderResponseCacheRepository>(),
                sp.GetRequiredService<IConfigurationLoader>(),
                sp.GetService<Tuvima.Wikidata.WikidataReconciler>(),
                sp.GetRequiredService<CommonsImageResolver>()));
        services.AddKeyedSingleton<IExternalMetadataProvider>(LiveMetadataProviders.StartupKey, (sp, _) =>
            sp.GetRequiredService<ReconciliationAdapter>());
    }
}
