using System.Security.Cryptography;
using System.Text;
using MediaEngine.Web.Endpoints;
using MediaEngine.Web.Services.Branding;
using MediaEngine.Web.Services.Configuration;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Integration.Clients;
using MediaEngine.Web.Services.Navigation;

namespace MediaEngine.Web.Startup;

/// <summary>
/// Every way the Dashboard talks to the Engine: the service credential and sign-in handlers, the named HTTP clients and the
/// typed clients built on them, and the app door's gate and throttles. Called from <c>Program.cs</c>.
/// </summary>
public static class DashboardEngineClientExtensions
{
    public static IServiceCollection AddDashboardEngineClients(
        this IServiceCollection collection,
        IConfiguration configuration,
        string configDir,
        DashboardConfigurationReader dashboardConfig)
    {
        // ── Engine API HTTP Client ────────────────────────────────────────────────────
        // TUVIMA_ENGINE_URL: override the Engine address — essential for Docker where
        // the Dashboard and Engine run as separate processes. The Engine only answers to
        // loopback host names (its AllowedHosts is localhost;127.0.0.1;[::1]), so use
        // "http://127.0.0.1:61495", "http://localhost:61495" or "http://[::1]:61495".
        var apiBase = Environment.GetEnvironmentVariable("TUVIMA_ENGINE_URL")
                   ?? configuration["Engine:BaseUrl"]
                   ?? "http://localhost:61495";
        var configuredMediaGrantKey = configuration["View:MediaGrantKey"];
        var mediaGrantKey = !string.IsNullOrWhiteSpace(configuredMediaGrantKey)
            ? SHA256.HashData(Encoding.UTF8.GetBytes(configuredMediaGrantKey))
            : RandomNumberGenerator.GetBytes(32);
        var mediaGrantLifetime = TimeSpan.FromSeconds(Math.Clamp(
            configuration.GetValue<int?>("View:MediaGrantLifetimeSeconds") ?? 600,
            30,
            900));

        // Shared address setup for every HttpClient that talks to the Engine. The service
        // credential is loaded at send time so startup/rotation races cannot break DI.
        void ConfigureEngineClient(HttpClient client)
        {
            client.BaseAddress = new Uri(apiBase);
        }

        // The circuit-scoped client owns a circuit-scoped active-profile accessor. Its
        // server-only handler signs eligible View/Collections requests after the final URI
        // is known; the Engine API key is never serialized into browser state.
        collection.AddScoped<ActiveProfileAccessor>();
        collection.AddScoped<IActiveProfileAccessor>(services => services.GetRequiredService<ActiveProfileAccessor>());
        collection.AddSingleton(new DashboardServiceCredentialProviderOptions(configDir));
        collection.AddSingleton<DashboardServiceCredentialProvider>();
        collection.AddScoped<DashboardSessionAccessor>();
        collection.AddTransient<DashboardServiceCredentialHandler>();
        collection.AddTransient<DashboardEngineAuthenticationHandler>();
        collection.AddSingleton<EngineBusyState>();
        collection.AddTransient<EngineBusyBackoffHandler>();
        // One shared sign-in check per burst of requests (a page load fetches dozens of assets). Anything sent through the
        // identity client that can change a sign-in empties it first.
        collection.AddSingleton(new SessionValidationCache());
        collection.AddTransient<SessionValidationInvalidationHandler>();
        collection.AddTransient<ViewProfileAssertionHandler>(services => new ViewProfileAssertionHandler(
            services.GetRequiredService<IActiveProfileAccessor>()));
        collection.AddScoped<DashboardCircuitHttpClientFactory>();
        collection.AddScoped<DashboardIdentityClient>(services =>
            ActivatorUtilities.CreateInstance<DashboardIdentityClient>(
                services, services.GetRequiredService<DashboardCircuitHttpClientFactory>()));
        collection.AddScoped<AccountNoticeState>();
        collection.AddScoped<SettingsAttentionState>();
        collection.AddScoped<DevelopmentToolsState>();
        collection.AddScoped<MediaEngine.Web.Services.Settings.ApprovalFlow>();
        collection.AddScoped<MediaEngine.Web.Services.Settings.LibraryKindsState>();
        collection.AddScoped<MediaEngine.Web.Services.Settings.ImportUploadState>();
        collection.AddScoped<MediaEngine.Web.Services.Settings.RemoteAccessFlowState>();
        collection.AddScoped<MediaEngine.Web.Services.Settings.TuvimaIdLinkState>();
        collection.AddScoped<MediaEngine.Web.Services.Settings.MobileVersionsState>();
        collection.AddScoped<MediaEngine.Web.Services.Settings.IFriendInviteService, MediaEngine.Web.Services.Settings.FriendInviteService>();
        collection.AddScoped<MediaEngine.Web.Services.MediaTiles.BrowseLibrariesState>();
        collection.AddScoped<IItsYouConfirmer, DialogItsYouConfirmer>();
        collection.AddScoped<ConfirmedActionRunner>();
        collection.AddScoped<AdministratorSurfaceAccessService>();
        collection.AddScoped<IAdministratorSurfaceAccessService>(services =>
            services.GetRequiredService<AdministratorSurfaceAccessService>());
        collection.AddSingleton(new ViewMediaGrantService(mediaGrantKey, mediaGrantLifetime));
        collection.AddScoped<UserProgressChangeNotifier>();
        collection.AddScoped<EngineApiClient>(services => new EngineApiClient(
            services.GetRequiredService<DashboardCircuitHttpClientFactory>().CreateClient("EngineApi"),
            services.GetRequiredService<ILogger<EngineApiClient>>(),
            services.GetRequiredService<UserProgressChangeNotifier>(),
            services.GetRequiredService<IActiveProfileAccessor>(),
            services.GetService<StreamingServiceLogoResolver>(),
            services.GetService<ILoggerFactory>(),
            services.GetService<EngineApiFailureState>())
        {
            CreateSpeechClient = () => services.GetRequiredService<DashboardCircuitHttpClientFactory>().CreateClient("EngineApi")
        });
        collection.AddScoped<IEngineApiClient>(services => services.GetRequiredService<EngineApiClient>());
        // What this browser measured about the video it can play, told to the Engine once per session and person (playback-path D12).
        collection.AddScoped<MediaEngine.Web.Services.Playback.BrowserPlaybackCapabilityReporter>();
        collection.AddScoped<EngineApiFailureState>();
        collection.AddHttpClient("EngineViewMedia", ConfigureEngineClient)
            .AddHttpMessageHandler<EngineBusyBackoffHandler>()
            .AddHttpMessageHandler<DashboardEngineAuthenticationHandler>()
            .AddHttpMessageHandler<ViewProfileAssertionHandler>();
        collection.AddScoped<ViewMediaEngineClient>(services => new ViewMediaEngineClient(
            services.GetRequiredService<DashboardCircuitHttpClientFactory>().CreateClient("EngineViewMedia")));
        collection.AddScoped<IViewMediaEngineClient>(services => services.GetRequiredService<ViewMediaEngineClient>());
        collection.AddHttpClient("EngineCollectionPersonalMedia", ConfigureEngineClient)
            .AddHttpMessageHandler<DashboardEngineAuthenticationHandler>()
            .AddHttpMessageHandler<ViewProfileAssertionHandler>();
        collection.AddScoped<CollectionPersonalMediaClient>(services => new CollectionPersonalMediaClient(
            services.GetRequiredService<DashboardCircuitHttpClientFactory>().CreateClient("EngineCollectionPersonalMedia"),
            services.GetRequiredService<ILogger<CollectionPersonalMediaClient>>()));
        collection.AddScoped<ICollectionPersonalMediaClient>(services => services.GetRequiredService<CollectionPersonalMediaClient>());

        // Named "EngineApi" client — same base address and API key as the scoped client above.
        // Used by ad-hoc pages (e.g. the Enrichment Tester) that need direct HttpClient access
        // without routing through IEngineApiClient.
        collection.AddHttpClient("EngineApi", ConfigureEngineClient)
            .AddHttpMessageHandler<EngineBusyBackoffHandler>()
            .AddHttpMessageHandler<DashboardEngineAuthenticationHandler>()
            .AddHttpMessageHandler<ViewProfileAssertionHandler>();
        // Resumable uploads into the Import folder (Library setup D44): the same sign-in handlers, but each piece has its own five-minute limit
        // (set per call by the relay) instead of the shared 100 seconds. No retry handler: a piece body is streamed once and sent again by the browser.
        collection.AddHttpClient(ImportUploadRelayEndpoint.EngineClientName, client =>
            {
                ConfigureEngineClient(client);
                client.Timeout = Timeout.InfiniteTimeSpan;
            })
            .AddHttpMessageHandler<DashboardEngineAuthenticationHandler>()
            .AddHttpMessageHandler<ViewProfileAssertionHandler>();
        // Artwork requests are already authorized at the same-origin Dashboard route.
        // Forward only the server-held service credential so a shelf of images does not
        // repeat user-session validation and a SQLite lookup for every image.
        collection.AddHttpClient("EngineArtwork", ConfigureEngineClient)
            .AddHttpMessageHandler<DashboardEngineAuthenticationHandler>();
        collection.AddHttpClient("EngineIdentity", ConfigureEngineClient)
            .AddHttpMessageHandler<EngineBusyBackoffHandler>()
            .AddHttpMessageHandler<SessionValidationInvalidationHandler>()
            .AddHttpMessageHandler<DashboardEngineAuthenticationHandler>();
        // The app door never carries the Dashboard's service credential. No cookies are stored or replayed
        // between apps, and Engine redirects are handed back instead of followed.
        collection.AddSingleton<INativeAppAccessGate>(new NetworkSettingsNativeAppAccessGate(dashboardConfig, configDir));
        collection.AddSingleton<NativeAppPairingThrottle>();
        collection.AddSingleton<IOutsideAddressSource, EngineOutsideAddressSource>();
        collection.AddSingleton<SignInAttemptLimiter>();
        collection.AddSingleton<SetupSignInHandoff>();
        // The chat pass from a Tuvima ID sign-in (spec watch-together-v4 D28): in memory only, by session, never stored or logged.
        collection.AddSingleton<DashboardChatPassStore>();
        collection.AddClientApiProxyClient(new Uri(apiBase));
        collection.AddHealthChecks()
            .AddCheck<DashboardEngineHealthCheck>("engine_liveness", tags: ["readiness"]);

        return collection;
    }
}
