using MediaEngine.Api.DependencyInjection;
using MediaEngine.Api.Realtime;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services;
using MediaEngine.Api.Services.Display;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Ingestion.DependencyInjection;
using MediaEngine.Plugins;
using MediaEngine.Providers.Contracts;
using MediaEngine.Storage;
using MediaEngine.Storage.Configuration;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Secrets;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;

namespace MediaEngine.Api.Tests;

public sealed class EngineCompositionValidationTests
{
    [Fact]
    public async Task FullCompositionGraph_GivesTheMutationGateTheMergeLedger()
    {
        var repoRoot = FindRepoRoot();
        var configuration = new ConfigurationManager();
        var configLoader = new ConfigurationDirectoryLoader(Path.Combine(repoRoot, "config"));
        var databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_di_gate_{Guid.NewGuid():N}.db");
        var database = new DatabaseConnection(databasePath);
        try
        {
            DapperConfiguration.Configure();
            database.InitializeSchema();
            database.RunStartupChecks();

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IConfiguration>(configuration);
            services.AddSingleton<IConfigurationLoader>(configLoader);
            services.AddSingleton<IDatabaseConnection>(database);
            services.AddTuvimaStorage();
            services.AddMediaEngineIngestion(configuration, configLoader);
            using var provider = services.BuildServiceProvider();

            // The Engine's own gate must read the merge ledger: with it, a merge original is never deleted by ordinary code.
            var root = Path.Combine(Path.GetTempPath(), "tuvima_gate_root");
            var original = Path.Combine(root, "Dune.2021.mkv");
            await provider.GetRequiredService<IFolderOrganiseLogRepository>().UpsertAsync(new FolderOrganiseLogEntry(
                Guid.NewGuid(), Guid.NewGuid(), original, Path.Combine(root, "copy.mkv"), FolderOrganiseOutcomes.Copied, DateTimeOffset.UtcNow));
            var source = new MediaEngine.Domain.Configuration.LibrarySourceConfig
            {
                Id = Guid.NewGuid().ToString("D"),
                Path = root,
                ManagementMode = MediaEngine.Domain.Configuration.LibrarySourceManagementModes.ManagedByTuvima,
                AccessMode = MediaEngine.Domain.Configuration.LibrarySourceAccessModes.Writable,
            };
            var library = new MediaEngine.Domain.Configuration.LibraryFolderConfig { Id = "lib", Sources = [source] };
            var gate = provider.GetRequiredService<MediaEngine.Ingestion.Contracts.ISourceMutationPolicyGate>();

            var decision = gate.Evaluate(new MediaEngine.Ingestion.Models.SourceMutationRequest
            {
                Source = MediaEngine.Ingestion.Services.FileSourceMutationPolicyFactory.Create(library, source, allowDelete: true),
                Mutation = MediaEngine.Ingestion.Models.SourceMutationKind.Delete,
                Path = original,
            });

            Assert.False(decision.Allowed);
        }
        finally
        {
            database.Dispose();
            foreach (var leftover in new[] { databasePath, databasePath + "-wal", databasePath + "-shm" })
            {
                try
                {
                    File.Delete(leftover);
                }
                catch (IOException)
                {
                    // A temporary data store that is still locked is left for the operating system's temp clean-up.
                }
            }
        }
    }

    [Fact]
    public void FullCompositionGraph_ValidatesWithoutConstructingRuntimeResources()
    {
        var services = BuildFullComposition();

        using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions
            {
                ValidateOnBuild = true,
                ValidateScopes = true,
            });

        Assert.Contains(
            services,
            descriptor => descriptor.ServiceType == typeof(IHostedService));
    }

    // Registered services that cannot be constructed in a test, each with the reason. A reason is required, the list is
    // kept as short as it can be, and the test below fails when an entry is stale (not registered, or constructs fine now).
    private static readonly Dictionary<string, string> NotConstructibleInTests = new(StringComparer.Ordinal)
    {
    };

    [Fact]
    public async Task EveryRegisteredService_IsActuallyConstructed()
    {
        var services = BuildFullComposition();
        await using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();

        var failures = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var constructed = 0;
        foreach (var descriptor in services.Where(candidate => !candidate.ServiceType.IsGenericTypeDefinition))
        {
            var name = descriptor.IsKeyedService
                ? $"{descriptor.ServiceType.FullName} [key {descriptor.ServiceKey}]"
                : descriptor.ServiceType.FullName ?? descriptor.ServiceType.Name;
            try
            {
                // Every registration of the service type (not only the last one) is built.
                _ = descriptor.IsKeyedService
                    ? scope.ServiceProvider.GetKeyedServices(descriptor.ServiceType, descriptor.ServiceKey).ToArray()
                    : scope.ServiceProvider.GetServices(descriptor.ServiceType).ToArray();
                constructed++;
            }
            catch (Exception exception)
            {
                failures.TryAdd(name, exception.GetBaseException().Message);
            }
        }

        Assert.True(constructed > 1000, $"Only {constructed} registrations were constructed; the composition looks incomplete.");

        var unexpected = failures.Where(failure => !NotConstructibleInTests.ContainsKey(failure.Key)).ToList();
        Assert.True(unexpected.Count == 0,
            "These registered services could not be constructed (fix the registration, or, if a test genuinely cannot build one, "
            + "add it to NotConstructibleInTests with the reason):\n"
            + string.Join('\n', unexpected.Select(failure => $"{failure.Key}: {failure.Value}")));

        var stale = NotConstructibleInTests.Keys.Where(name => !failures.ContainsKey(name)).ToList();
        Assert.True(stale.Count == 0,
            "These NotConstructibleInTests entries are stale (the service constructs now, or is no longer registered); remove them:\n"
            + string.Join('\n', stale));
        Assert.All(NotConstructibleInTests.Values, reason => Assert.False(string.IsNullOrWhiteSpace(reason)));
    }

    [Fact]
    public void RestoreServices_AreInTheEngineGraph()
    {
        var services = BuildFullComposition();

        using var provider = services.BuildServiceProvider();

        // A restore puts settings back and parks a person's state; the worker puts it back on its title as the title arrives.
        Assert.NotNull(provider.GetRequiredService<MediaEngine.Storage.Backup.BackupRestoreRepository>());
        Assert.NotNull(provider.GetRequiredService<MediaEngine.Storage.Backup.WaitingPersonalStateRepository>());
        Assert.NotNull(provider.GetRequiredService<MediaEngine.Api.Services.Backups.IPendingRestoreImportService>());
        Assert.NotNull(provider.GetRequiredService<DatabaseBackupService>());
        Assert.Contains(
            services,
            descriptor => descriptor.ServiceType == typeof(IHostedService)
                && descriptor.ImplementationType == typeof(MediaEngine.Api.Services.Backups.WaitingStateReattachHostedService));
    }

    internal static ServiceCollection BuildFullComposition()
    {
        var repoRoot = FindRepoRoot();
        var configuration = new ConfigurationManager();
        var configLoader = new ConfigurationDirectoryLoader(
            Path.Combine(repoRoot, "config"));
        var database = new DatabaseConnection(
            Path.Combine(Path.GetTempPath(), $"tuvima_di_{Guid.NewGuid():N}.db"));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMemoryCache();
        services.AddDataProtection();
        services.AddSignalR();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<IConfigurationLoader>(configLoader);
        services.AddSingleton<IDatabaseConnection>(database);
        services.AddSingleton<IHostApplicationLifetime, TestHostApplicationLifetime>();
        services.AddSingleton<IEventPublisher, SignalREventPublisher>();
        services.AddSingleton<ISecretStore, DataProtectionSecretStore>();
        // Program.cs builds this one before the container (the config loader shares it), so it is registered by hand here too.
        services.AddSingleton<IConfigSecretsStore>(new ConfigFolderSecretsStore(Path.Combine(repoRoot, "config")));

        services.AddTuvimaStorage();
        services.AddSingleton<IPermissionRegistry, PermissionRegistry>();
        services.AddScoped<IRequestAuthorityResolver, RequestAuthorityResolver>();
        services.AddScoped<CatalogueResourceAuthorizationService>();
        services.AddScoped<DashboardAuthorityProjector>();
        services.AddScoped<IAccountAccessMutationService, AccountAccessMutationService>();
        services.AddScoped<ApplicationAdministrationService>();
        services.AddScoped<IntegrationHealthService>();
        services.AddScoped<IGrantAdminUnlockService, GrantAdminUnlockService>();
        services.AddSingleton<LibraryVisibilityRule>();
        services.AddScoped<IAccountAccessDecisionService, AccountAccessDecisionService>();
        services.AddScoped<ISelfServiceAuthorizationService>(provider =>
            (AccountAccessDecisionService)provider.GetRequiredService<IAccountAccessDecisionService>());
        services.AddScoped<MediaEngine.Domain.Contracts.IAuthorizationEvaluator, AuthorizationEvaluator>();
        services.AddSingleton<IAuthorizationAuditWriter, AuthorizationAuditWriter>();
        services.AddSingleton<MediaEngine.Identity.Contracts.ITwoStepSecretProtector, DataProtectionTwoStepSecretProtector>();
        services.AddScoped<IAuthorizationHandler, EffectiveAdministratorHandler>();
        services.AddScoped<IAuthorizationHandler, HumanSelfServiceHandler>();
        services.AddScoped<IAuthorizationHandler, ApplicationPermissionHandler>();
        services.AddScoped<IAuthorizationHandler, AdministratorOrApplicationHandler>();
        services.AddScoped<IAuthorizationHandler, HumanOrApplicationPermissionHandler>();
        // Program.cs's own registrations that sit between the modules, in the same order (the hosted-service start order depends on it).
        services.AddSingleton(new DashboardServiceCredentialOptions(Path.Combine(repoRoot, "config")));
        services.AddSingleton<DashboardServiceCredentialRecognizer>();
        services.AddSingleton<DashboardServiceCredentialBootstrapper>();
        services.AddSingleton<IntercomTokenService>();
        services.AddSingleton<IntercomConnectionLimiter>();
        services.AddTuvimaPlayback();
        services.AddTuvimaNetworking();
        services.AddMediaEngineIngestion(configuration, configLoader);
        services.AddSingleton(sp => new SystemResourcesService(sp.GetRequiredService<MediaEngine.AI.Infrastructure.ResourceMonitorService>(),
            sp.GetRequiredService<IOptions<MediaEngine.Ingestion.Models.IngestionOptions>>(), Path.Combine(Path.GetTempPath(), "tuvima_di_resources.db")));
        services.AddTuvimaDisplay();
        services.AddTuvimaLibraryMoves();
        services.AddTuvimaIntelligence();
        services.AddTuvimaProviders(configLoader);
        services.AddTuvimaAi(configLoader);
        services.AddTuvimaPlugins();
        services.AddTuvimaImport();
        services.AddTuvimaScheduledTasks();
        services.AddPluginApplicationServices();
        services.AddApplicationEvents();
        services.AddApplicationWebhooks();
        services.AddTuvimaApprovals();
        services.AddTuvimaHostedServices();
        services.AddTuvimaToolRequirements();
        services.AddTuvimaNotifications();
        services.AddTuvimaBackupDestinations();
        services.AddHealthChecks();
        services.AddSingleton<StartupReadinessService>();
        services.AddSingleton(sp => new DatabaseBackupService(sp.GetRequiredService<MediaEngine.Storage.Backup.PersonalStateBackupRepository>(), Path.GetTempPath()));
        services.AddSingleton<MediaEngine.Api.Services.Backups.IPendingRestoreImportService>(sp => new MediaEngine.Api.Services.Backups.PendingRestoreImportService(
            sp.GetRequiredService<MediaEngine.Storage.Backup.BackupRestoreRepository>(),
            sp.GetRequiredService<MediaEngine.Storage.Backup.IBackupPortableValueCodec>(),
            Path.GetTempPath(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<MediaEngine.Api.Services.Backups.PendingRestoreImportService>>()));

        return services;
    }

    [Fact]
    public void ProviderRegistrationOrder_IsPinned()
    {
        var services = BuildFullComposition();

        using var provider = services.BuildServiceProvider();

        // Order is behaviour: it decides which provider answers first and how settings list them.
        Assert.Equal(
            string.Join(", ", ExpectedMetadataProviderOrder),
            string.Join(", ", provider.GetServices<IExternalMetadataProvider>().Select(candidate => candidate.Name)));
        Assert.Equal(
            string.Join(", ", ExpectedTextTrackProviderOrder),
            string.Join(", ", provider.GetServices<ITextTrackProvider>().Select(candidate => candidate.Name)));
    }

    [Fact]
    public void ProviderHttpClients_KeepTheirTimeoutAndCanonicalUserAgent()
    {
        var services = BuildFullComposition();

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>();

        // TVDB keeps the 20 s timeout and the shared user agent whether or not its file names one.
        // The resilience handler later lifts the client-wide timeout, so read the registration's own action.
        using var tvdb = new HttpClient();
        options.Get("tvdb").HttpClientActions[0](tvdb);
        Assert.Equal(TimeSpan.FromSeconds(20), tvdb.Timeout);
        Assert.Equal(
            TuvimaHttpClientRegistration.CanonicalUserAgent,
            tvdb.DefaultRequestHeaders.UserAgent.ToString());

        // SubDL never follows redirects with credentials and caps buffered responses at 1 MiB.
        using var subdl = new HttpClient();
        foreach (var action in options.Get("subdl").HttpClientActions)
        {
            action(subdl);
        }

        Assert.Equal(1024 * 1024, subdl.MaxResponseContentBufferSize);
    }

    [Fact]
    public async Task EveryWorkerThatAsksAProviderIsGivenTheLookupGuard()
    {
        var services = BuildFullComposition();

        await using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        Assert.IsType<MediaEngine.Providers.Services.ConfiguredExternalLookupGuard>(provider.GetRequiredService<IExternalLookupGuard>());
        // The one merged kinds list (plugins included) is what ingestion's folder list and the guard read.
        Assert.IsType<MediaEngine.Api.Services.Settings.LibraryKindListService>(provider.GetRequiredService<ILibraryKindSource>());
        Assert.NotNull(provider.GetRequiredService<IOptionsMonitor<MediaEngine.Ingestion.Models.IngestionOptions>>().CurrentValue);
        var guardKinds = typeof(MediaEngine.Providers.Services.ConfiguredExternalLookupGuard)
            .GetField("_kindSource", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(provider.GetRequiredService<IExternalLookupGuard>());
        Assert.NotNull(guardKinds);
        // These take the guard as an optional argument; a missing registration would leave them unguarded without any error.
        object[] guarded =
        [
            provider.GetRequiredService<MediaEngine.Providers.Workers.RetailMatchWorker>(),
            provider.GetRequiredService<MediaEngine.Providers.Workers.WikidataBridgeWorker>(),
            provider.GetRequiredService<MediaEngine.Providers.Workers.QuickHydrationWorker>(),
            provider.GetRequiredService<MediaEngine.Providers.Workers.CoverArtWorker>(),
            provider.GetRequiredService<MediaEngine.Providers.Workers.PersonEnrichmentWorker>(),
            provider.GetRequiredService<MediaEngine.Providers.Workers.FictionalEntityWorker>(),
            provider.GetRequiredService<MediaEngine.Providers.Workers.DescriptionEnrichmentWorker>(),
            provider.GetRequiredService<IHydrationPipelineService>(),
            provider.GetServices<IHostedService>().OfType<MissingUniverseSweepService>().Single(),
            provider.GetServices<IHostedService>().OfType<MusicBrainzEnrichmentHostedService>().Single(),
            provider.GetServices<IHostedService>().OfType<MusicAlbumManifestHostedService>().Single(),
        ];
        foreach (var worker in guarded)
        {
            var field = worker.GetType()
                .GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .SingleOrDefault(candidate => candidate.FieldType == typeof(IExternalLookupGuard));
            Assert.True(field is not null, worker.GetType().Name);
            Assert.NotNull(field.GetValue(worker));
        }
    }

    private static readonly string[] ExpectedMetadataProviderOrder =
        ["apple_api", "comicvine", "musicbrainz", "tmdb", "wikidata_reconciliation", "tvdb"];
    private static readonly string[] ExpectedTextTrackProviderOrder = ["lrclib", "subdl"];

    [Fact]
    public void ConventionRegisteredStrategiesAndPlugins_ResolveAsDeterministicSingletons()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTuvimaIntelligence();
        services.AddTuvimaPlugins();

        using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true });

        var strategies = provider
            .GetServices<IMediaTypeIdentityStrategy>()
            .ToArray();
        var plugins = provider
            .GetServices<ITuvimaPlugin>()
            .ToArray();

        Assert.Equal(6, strategies.Length);
        Assert.Equal(9, plugins.Length);
        Assert.Equal(
            strategies.Select(strategy => strategy.GetType().FullName).Order(),
            strategies.Select(strategy => strategy.GetType().FullName));
        Assert.Equal(
            plugins.Select(plugin => plugin.GetType().FullName).Order(),
            plugins.Select(plugin => plugin.GetType().FullName));
        Assert.Same(
            strategies[0],
            provider.GetServices<IMediaTypeIdentityStrategy>().First());
        Assert.Same(
            plugins[0],
            provider.GetServices<ITuvimaPlugin>().First());
    }

    [Fact]
    public void CompositionEntryPoints_RegisterExpectedServiceLifetimes()
    {
        var services = new ServiceCollection();
        services.AddTuvimaDisplay();
        services.AddTuvimaPlayback();

        var displayAndDetail = services.Where(descriptor =>
                descriptor.ServiceType.Namespace?.StartsWith(
                    "MediaEngine.Api.Services.Display",
                    StringComparison.Ordinal) == true
                || descriptor.ServiceType.Namespace?.StartsWith(
                    "MediaEngine.Api.Services.Details",
                    StringComparison.Ordinal) == true).ToList();
        var requestScoped = new HashSet<Type>
        {
            typeof(IDisplayProjectionReadService),
            typeof(ContributorShelfReadService),
            typeof(DisplayComposerService),
            // The browse tab list reads the request's library grants through the request-scoped projection.
            typeof(BrowseLibraryListService),
            // Recent reads reapply the request's profile authority and Mine View scope.
            typeof(RecentCatalogueReadService),
            typeof(DisplayRecentComposerService),
        };
        Assert.All(
            displayAndDetail.Where(descriptor => !requestScoped.Contains(descriptor.ServiceType)),
            descriptor => Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime));
        Assert.All(
            displayAndDetail.Where(descriptor => requestScoped.Contains(descriptor.ServiceType)),
            descriptor => Assert.Equal(ServiceLifetime.Scoped, descriptor.Lifetime));
        Assert.Contains(
            services,
            descriptor =>
                descriptor.ServiceType.Name == "PlayerService"
                && descriptor.Lifetime == ServiceLifetime.Singleton);
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
               && !File.Exists(Path.Combine(directory.FullName, "MediaEngine.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new DirectoryNotFoundException("Could not find repository root.");
    }

    private sealed class TestHostApplicationLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication()
        {
        }
    }
}
