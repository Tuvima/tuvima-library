using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using MediaEngine.Contracts.Startup;
using MediaEngine.Domain.Models;
using MediaEngine.Web.Components;
using MediaEngine.Web.Components.Shared;
using MediaEngine.Web.Endpoints;
using MediaEngine.Web.Models.ViewDTOs;
using MediaEngine.Web.Services.Branding;
using MediaEngine.Web.Services.Companion;
using MediaEngine.Web.Services.Configuration;
using MediaEngine.Web.Services.Editing;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Integration.Clients;
using MediaEngine.Web.Services.MediaTiles;
using MediaEngine.Web.Services.Narration;
using MediaEngine.Web.Services.Navigation;
using MediaEngine.Web.Services.Playback;
using MediaEngine.Web.Services.Theming;
using MediaEngine.Web.Services.Ui;
using MediaEngine.Web.Services.Vault;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting.WindowsServices;

using var processInstanceLease = ProcessInstanceLease.TryAcquire(ProcessInstanceLease.DashboardLeaseName);
if (!processInstanceLease.IsAcquired)
{
    Console.WriteLine("Library Dashboard is already running; the duplicate launch will exit without replacing it.");
    return;
}

var builder = WebApplication.CreateBuilder(args);
// Started from a build folder without the Development setting, the style and script files of the app and its
// shared libraries are not found and the browser gets a page instead of a file (a white screen). Load them
// the same way Development does; a published copy has them beside the app and needs nothing.
if (!builder.Environment.IsDevelopment())
{
    builder.WebHost.UseStaticWebAssets();
}
builder.Services.AddHttpContextAccessor();
SettingsNav.ConfigureEnvironment(builder.Environment.IsProduction());

// ── Windows Service hosting ────────────────────────────────────────────────────
// Integrates with the Windows Service Control Manager when the Dashboard is
// installed as a Windows service via the .exe installer.  No-op on Linux / Docker.
builder.Host.UseWindowsService(options => options.ServiceName = "Tuvima Library Dashboard");
if (!WindowsServiceHelpers.IsWindowsService())
{
    builder.Logging.ClearProviders();
    builder.Logging.AddConfiguration(builder.Configuration.GetSection("Logging"));
    builder.Logging.AddConsole();
    builder.Logging.AddDebug();
}

// The cast grant is a secret that sits in the URL path, and the HTTP client factory prints every request address.
builder.Logging.AddFilter(MediaEngine.Web.Endpoints.CastReceiverRelayEndpoints.ProxyLogCategory, LogLevel.None);

// ── Blazor ────────────────────────────────────────────────────────────────────
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// ── Localization ──────────────────────────────────────────────────────────────
// Supported cultures (languages plus regional spellings such as en-GB) come from AppCultures.
var supportedCultures = MediaEngine.Web.Services.Localization.AppCultures.Supported.ToList();

builder.Services.AddLocalization();
builder.Services.Configure<RequestLocalizationOptions>(opts =>
{
    opts.DefaultRequestCulture = new RequestCulture(MediaEngine.Web.Services.Localization.AppCultures.Default);
    opts.SupportedCultures = supportedCultures;
    opts.SupportedUICultures = supportedCultures;
    // Cookie provider first so the Dashboard language selection takes effect.
    opts.RequestCultureProviders.Insert(0, new CookieRequestCultureProvider());
});

// ── First-party UI ─────────────────────────────────────────────────────────────────
builder.Services.AddScoped<AppPopoverService>();
builder.Services.AddScoped<AppDialogService>();
builder.Services.AddScoped<IAppDialogService>(services => services.GetRequiredService<AppDialogService>());
builder.Services.AddScoped<MediaEngine.Web.Components.Settings.LibraryFolderAddService>();
builder.Services.AddMemoryCache();
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
});

// ── Theming ───────────────────────────────────────────────────────────────────
// Singleton: dark-mode-only theme shared across all connections.
builder.Services.AddSingleton<ThemeService>();

// ── Colour Palette ────────────────────────────────────────────────────────────
// Resolve Dashboard config the same way the Engine does so UI palette tokens
// stay aligned with config/ui/palette.json in local, service, and Docker runs.
string configDir = Environment.GetEnvironmentVariable("TUVIMA_CONFIG_DIR")
                ?? builder.Configuration["MediaEngine:ConfigDirectory"]
                ?? "config";
string dataProtectionDir = Environment.GetEnvironmentVariable("TUVIMA_DATA_PROTECTION_DIR")
                        ?? Path.Combine(configDir, ".keys");
Directory.CreateDirectory(dataProtectionDir);
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionDir))
    .SetApplicationName("Tuvima.Library");
var dashboardConfig = new DashboardConfigurationReader(configDir);
builder.Services.AddSingleton(dashboardConfig);
var networkSettings = dashboardConfig.LoadNetwork();

// Installed/service deployments use the user-facing network port from the shared
// configuration. Explicit host configuration (launchSettings, ASPNETCORE_URLS,
// container settings) remains authoritative for development and orchestration.
var explicitUrls = builder.Configuration["urls"] ?? Environment.GetEnvironmentVariable("ASPNETCORE_URLS");
var tailscaleUrl = Environment.GetEnvironmentVariable("TUVIMA_TAILSCALE_URL");
var proxyPort = ProxyPortConfiguration.Resolve(
    networkSettings,
    Environment.GetEnvironmentVariable("TUVIMA_PROXY_PORT"),
    tailscaleUrl);
var proxyUrl = proxyPort is int proxyPortValue ? ProxyPortConfiguration.BindUrl(networkSettings.Remote, proxyPortValue) : null;
// The Dashboard listens on the home network by default; Settings > Network "Reach from other devices" off keeps it on
// this computer (takes effect on restart). The Engine itself always stays local.
if (DashboardBinding.Resolve(networkSettings, explicitUrls, proxyUrl, proxyPort, ContainerGateway.IsContainer()) is { } dashboardUrls)
{
    builder.WebHost.UseUrls(dashboardUrls);
}

// One answer to "is this request local?" and one list of Host names the Dashboard answers to.
builder.Services.AddSingleton(new IngressClassifier(
    proxyPort,
    dashboardConfig.LoadCore().Auth.TrustedLocalNetworks,
    networkSettings.Remote.TrustedProxies,
    networkSettings.Remote.TrustedProxyNetworks,
    ContainerGateway.Detect()));
// Windows only: the one question that opens the Dashboard port to home (Private) networks. A no-op on every other system.
if (OperatingSystem.IsWindows())
{
    builder.Services.AddSingleton<IFirewallCommandRunner, WindowsFirewallCommandRunner>();
}
else
{
    builder.Services.AddSingleton<IFirewallCommandRunner, NoFirewallCommandRunner>();
}
builder.Services.AddSingleton<IHomeNetworkFirewall, HomeNetworkFirewall>();
builder.Services.AddSingleton(new HostAllowList(
    networkSettings,
    tailscaleUrl,
    Environment.MachineName));

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    ForwardedHeaderConfiguration.Configure(
        options,
        networkSettings.Remote,
        tailscaleUrl);
});

var authSettings = dashboardConfig.LoadCore().Auth;
builder.Services.AddSingleton<PasswordResetEmailSender>();
var externalSignInAllowed =
    !string.Equals(authSettings.Mode, "Local", StringComparison.OrdinalIgnoreCase);
var configuredExternalProviders = externalSignInAllowed
    ? authSettings.ExternalProviders.Where(provider => provider.Enabled).ToArray()
    : [];
var ssoEnabled = configuredExternalProviders.Length > 0;
builder.Services.AddSingleton(new DashboardAuthUiOptions(ssoEnabled));
builder.Services.AddSingleton(new RegisteredExternalProvidersSnapshot(configuredExternalProviders));
builder.Services.AddScoped<DashboardCookieEvents>();
var authentication = builder.Services
    .AddAuthentication(options =>
    {
        options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        options.DefaultAuthenticateScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        options.DefaultSignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        options.DefaultChallengeScheme = CookieAuthenticationDefaults.AuthenticationScheme;
    })
    .AddCookie(options =>
    {
        options.Cookie.Name = "Tuvima.Auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.IsEssential = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.LoginPath = "/auth/login";
        options.AccessDeniedPath = "/auth/denied";
        options.SlidingExpiration = true;
        options.ExpireTimeSpan = TimeSpan.FromHours(12);
        options.EventsType = typeof(DashboardCookieEvents);
    });

var registeredExternalProviders = authentication.AddTuvimaExternalProviders(configuredExternalProviders);
builder.Services.AddSingleton<IReadOnlyList<RegisteredExternalAuthProvider>>(registeredExternalProviders);

builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAssertion(context =>
        {
            if (context.User.Identity?.IsAuthenticated == true)
            {
                return true;
            }

            if (context.Resource is not HttpContext http)
            {
                return false;
            }

            var path = http.Request.Path;
            return path.StartsWithSegments("/setup")
                || path.StartsWithSegments("/_blazor")
                || path.StartsWithSegments("/_framework")
                || path.StartsWithSegments("/_content")
                || path.StartsWithSegments("/assets")
                || path.StartsWithSegments("/js")
                || path.StartsWithSegments("/app.css")
                || path.StartsWithSegments("/MediaEngine.Web.styles.css")
                || path.StartsWithSegments("/favicon");
        })
        .Build();
});
builder.Services.AddCascadingAuthenticationState();
// Open screens re-check their sign-in every minute and can be closed at once after a big access change.
builder.Services.AddSingleton<OpenScreenRegistry>();
builder.Services.AddScoped<AuthenticationStateProvider, SessionRevalidatingAuthenticationStateProvider>();
builder.Services.AddScoped<CircuitHandler, OpenScreenCircuitHandler>();

PaletteProvider.Initialize(dashboardConfig.LoadPalette());
builder.Services.AddHostedService<DashboardPaletteReloadService>();

// ── Narration ─────────────────────────────────────────────────────────────────
// Singleton: config-driven phrase templates for hero subtitles and section headings.
builder.Services.AddSingleton<IPhraseTemplateService, PhraseTemplateService>();
builder.Services.AddSingleton<StreamingServiceLogoResolver>();

// ── Engine API HTTP Client ────────────────────────────────────────────────────
// TUVIMA_ENGINE_URL: override the Engine address — essential for Docker where
// the Dashboard and Engine run as separate processes. The Engine only answers to
// loopback host names (its AllowedHosts is localhost;127.0.0.1;[::1]), so use
// "http://127.0.0.1:61495", "http://localhost:61495" or "http://[::1]:61495".
var apiBase = Environment.GetEnvironmentVariable("TUVIMA_ENGINE_URL")
           ?? builder.Configuration["Engine:BaseUrl"]
           ?? "http://localhost:61495";
var configuredMediaGrantKey = builder.Configuration["View:MediaGrantKey"];
var mediaGrantKey = !string.IsNullOrWhiteSpace(configuredMediaGrantKey)
    ? SHA256.HashData(Encoding.UTF8.GetBytes(configuredMediaGrantKey))
    : RandomNumberGenerator.GetBytes(32);
var mediaGrantLifetime = TimeSpan.FromSeconds(Math.Clamp(
    builder.Configuration.GetValue<int?>("View:MediaGrantLifetimeSeconds") ?? 600,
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
builder.Services.AddScoped<ActiveProfileAccessor>();
builder.Services.AddScoped<IActiveProfileAccessor>(services => services.GetRequiredService<ActiveProfileAccessor>());
builder.Services.AddSingleton(new DashboardServiceCredentialProviderOptions(configDir));
builder.Services.AddSingleton<DashboardServiceCredentialProvider>();
builder.Services.AddScoped<DashboardSessionAccessor>();
builder.Services.AddTransient<DashboardServiceCredentialHandler>();
builder.Services.AddTransient<DashboardEngineAuthenticationHandler>();
builder.Services.AddSingleton<EngineBusyState>();
builder.Services.AddTransient<EngineBusyBackoffHandler>();
// One shared sign-in check per burst of requests (a page load fetches dozens of assets). Anything sent through the
// identity client that can change a sign-in empties it first.
builder.Services.AddSingleton(new SessionValidationCache());
builder.Services.AddTransient<SessionValidationInvalidationHandler>();
builder.Services.AddTransient<ViewProfileAssertionHandler>(services => new ViewProfileAssertionHandler(
    services.GetRequiredService<IActiveProfileAccessor>()));
builder.Services.AddScoped<DashboardCircuitHttpClientFactory>();
builder.Services.AddScoped<DashboardIdentityClient>(services =>
    ActivatorUtilities.CreateInstance<DashboardIdentityClient>(
        services, services.GetRequiredService<DashboardCircuitHttpClientFactory>()));
builder.Services.AddScoped<AccountNoticeState>();
builder.Services.AddScoped<SettingsAttentionState>();
builder.Services.AddScoped<DevelopmentToolsState>();
builder.Services.AddScoped<MediaEngine.Web.Services.Settings.ApprovalFlow>();
builder.Services.AddScoped<MediaEngine.Web.Services.Settings.LibraryKindsState>();
builder.Services.AddScoped<MediaEngine.Web.Services.Settings.ImportUploadState>();
builder.Services.AddScoped<MediaEngine.Web.Services.Settings.RemoteAccessFlowState>();
builder.Services.AddScoped<MediaEngine.Web.Services.Settings.TuvimaIdLinkState>();
builder.Services.AddScoped<MediaEngine.Web.Services.Settings.MobileVersionsState>();
builder.Services.AddScoped<MediaEngine.Web.Services.Settings.IFriendInviteService, MediaEngine.Web.Services.Settings.FriendInviteService>();
builder.Services.AddScoped<MediaEngine.Web.Services.MediaTiles.BrowseLibrariesState>();
builder.Services.AddScoped<IItsYouConfirmer, DialogItsYouConfirmer>();
builder.Services.AddScoped<ConfirmedActionRunner>();
builder.Services.AddScoped<AdministratorSurfaceAccessService>();
builder.Services.AddScoped<IAdministratorSurfaceAccessService>(services =>
    services.GetRequiredService<AdministratorSurfaceAccessService>());
builder.Services.AddSingleton(new ViewMediaGrantService(mediaGrantKey, mediaGrantLifetime));
builder.Services.AddScoped<UserProgressChangeNotifier>();
builder.Services.AddScoped<EngineApiClient>(services => new EngineApiClient(
    services.GetRequiredService<DashboardCircuitHttpClientFactory>().CreateClient("EngineApi"),
    services.GetRequiredService<ILogger<EngineApiClient>>(),
    services.GetRequiredService<UserProgressChangeNotifier>(),
    services.GetRequiredService<IActiveProfileAccessor>(),
    services.GetService<StreamingServiceLogoResolver>(),
    services.GetService<ILoggerFactory>(),
    services.GetService<EngineApiFailureState>()));
builder.Services.AddScoped<IEngineApiClient>(services => services.GetRequiredService<EngineApiClient>());
// What this browser measured about the video it can play, told to the Engine once per session and person (playback-path D12).
builder.Services.AddScoped<MediaEngine.Web.Services.Playback.BrowserPlaybackCapabilityReporter>();
builder.Services.AddScoped<EngineApiFailureState>();
builder.Services.AddHttpClient("EngineViewMedia", ConfigureEngineClient)
    .AddHttpMessageHandler<EngineBusyBackoffHandler>()
    .AddHttpMessageHandler<DashboardEngineAuthenticationHandler>()
    .AddHttpMessageHandler<ViewProfileAssertionHandler>();
builder.Services.AddScoped<ViewMediaEngineClient>(services => new ViewMediaEngineClient(
    services.GetRequiredService<DashboardCircuitHttpClientFactory>().CreateClient("EngineViewMedia")));
builder.Services.AddScoped<IViewMediaEngineClient>(services => services.GetRequiredService<ViewMediaEngineClient>());
builder.Services.AddHttpClient("EngineCollectionPersonalMedia", ConfigureEngineClient)
    .AddHttpMessageHandler<DashboardEngineAuthenticationHandler>()
    .AddHttpMessageHandler<ViewProfileAssertionHandler>();
builder.Services.AddScoped<CollectionPersonalMediaClient>(services => new CollectionPersonalMediaClient(
    services.GetRequiredService<DashboardCircuitHttpClientFactory>().CreateClient("EngineCollectionPersonalMedia"),
    services.GetRequiredService<ILogger<CollectionPersonalMediaClient>>()));
builder.Services.AddScoped<ICollectionPersonalMediaClient>(services => services.GetRequiredService<CollectionPersonalMediaClient>());

// Named "EngineApi" client — same base address and API key as the scoped client above.
// Used by ad-hoc pages (e.g. the Enrichment Tester) that need direct HttpClient access
// without routing through IEngineApiClient.
builder.Services.AddHttpClient("EngineApi", ConfigureEngineClient)
    .AddHttpMessageHandler<EngineBusyBackoffHandler>()
    .AddHttpMessageHandler<DashboardEngineAuthenticationHandler>()
    .AddHttpMessageHandler<ViewProfileAssertionHandler>();
// Resumable uploads into the Import folder (Library setup D44): the same sign-in handlers, but each piece has its own five-minute limit
// (set per call by the relay) instead of the shared 100 seconds. No retry handler: a piece body is streamed once and sent again by the browser.
builder.Services.AddHttpClient(ImportUploadRelayEndpoint.EngineClientName, client =>
    {
        ConfigureEngineClient(client);
        client.Timeout = Timeout.InfiniteTimeSpan;
    })
    .AddHttpMessageHandler<DashboardEngineAuthenticationHandler>()
    .AddHttpMessageHandler<ViewProfileAssertionHandler>();
// Artwork requests are already authorized at the same-origin Dashboard route.
// Forward only the server-held service credential so a shelf of images does not
// repeat user-session validation and a SQLite lookup for every image.
builder.Services.AddHttpClient("EngineArtwork", ConfigureEngineClient)
    .AddHttpMessageHandler<DashboardEngineAuthenticationHandler>();
builder.Services.AddHttpClient("EngineIdentity", ConfigureEngineClient)
    .AddHttpMessageHandler<EngineBusyBackoffHandler>()
    .AddHttpMessageHandler<SessionValidationInvalidationHandler>()
    .AddHttpMessageHandler<DashboardEngineAuthenticationHandler>();
// The app door never carries the Dashboard's service credential. No cookies are stored or replayed
// between apps, and Engine redirects are handed back instead of followed.
builder.Services.AddSingleton<INativeAppAccessGate>(new NetworkSettingsNativeAppAccessGate(dashboardConfig, configDir));
builder.Services.AddSingleton<NativeAppPairingThrottle>();
builder.Services.AddSingleton<IOutsideAddressSource, EngineOutsideAddressSource>();
builder.Services.AddSingleton<SignInAttemptLimiter>();
builder.Services.AddSingleton<SetupSignInHandoff>();
builder.Services.AddClientApiProxyClient(new Uri(apiBase));
builder.Services.AddHealthChecks()
    .AddCheck<DashboardEngineHealthCheck>("engine_liveness", tags: ["readiness"]);

// ── State + Orchestration (scoped = one per SignalR circuit) ──────────────────
builder.Services.AddScoped<UniverseStateContainer>();
builder.Services.AddScoped<ICompanionDeviceIdStore, BrowserCompanionDeviceIdStore>();
builder.Services.AddScoped<CompanionState>();
// The song table's remembered columns and widths per profile and place (music table spec D4) and the phone Songs sort (D21) live on
// the profile, so they follow the person across devices; one shared writer keeps the two from overwriting each other.
builder.Services.AddScoped<SongTableProfileSettings>();
builder.Services.AddScoped<ISongTablePreferenceStore, ProfileSongTablePreferenceStore>();
builder.Services.AddScoped<ISongSortPreferenceStore, ProfileSongSortPreferenceStore>();

// Vault mode and the Vault (Videos spec D17 to D45). NsfwModeState is the one place that decides whether anything about it is drawn.
builder.Services.AddScoped<IVaultPreferenceStore, BrowserVaultPreferenceStore>();
builder.Services.AddScoped<NsfwModeState>();
builder.Services.AddScoped<NsfwModeSwitching>();
builder.Services.AddScoped<VaultLibraryOnboarding>();
// The Vault's lists and search come from the Engine's Vault routes (Videos spec WP14); only a session with Vault mode on is answered.
builder.Services.AddScoped<IVaultCatalogue, EngineVaultCatalogue>();
// Seam until the Engine can put a folder into the Vault library (Videos spec WP11/WP12); makes no request.
builder.Services.AddScoped<IVaultFolderAttachment, EngineVaultFolderAttachment>();
builder.Services.AddScoped<ActiveProfileSessionService>();
builder.Services.AddScoped<ViewWorkspaceService>();
builder.Services.AddScoped<ViewAssetDragService>();
builder.Services.AddScoped<UIOrchestratorService>();
// Watch Together: the room this circuit is in, the live pushes about it (the Dashboard's one Engine connection), and the one window that starts it.
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<MediaEngine.Web.Services.WatchTogether.IWatchTogetherLiveSource>(services => services.GetRequiredService<UIOrchestratorService>());
builder.Services.AddScoped(services => new MediaEngine.Web.Services.WatchTogether.WatchTogetherState(
    services.GetRequiredService<IEngineApiClient>(),
    services.GetRequiredService<MediaEngine.Web.Services.WatchTogether.IWatchTogetherLiveSource>(),
    services.GetRequiredService<IActiveProfileAccessor>(),
    services.GetRequiredService<TimeProvider>()));
builder.Services.AddScoped<MediaEngine.Web.Services.WatchTogether.WatchTogetherLauncher>();
// Live TV and recording (spec live-tv-and-dvr WP6): whether Watch shows Live TV at all, the guide window, the player's stream and the Recordings page.
builder.Services.AddScoped<MediaEngine.Web.Services.LiveTv.LiveTvAvailabilityState>();
builder.Services.AddScoped<MediaEngine.Web.Services.LiveTv.LiveTvGuideState>();
builder.Services.AddScoped<MediaEngine.Web.Services.LiveTv.LiveTvPlayerState>();
builder.Services.AddScoped<MediaEngine.Web.Services.LiveTv.LiveTvRecordingsState>();
builder.Services.AddScoped<IngestionLiveDashboardState>();
builder.Services.AddScoped<CollectionEditorLauncherService>();
builder.Services.AddScoped<EditorHost>();
builder.Services.AddScoped<ViewEditorHost>();
builder.Services.AddScoped<ViewRibbonState>();
builder.Services.AddScoped<ViewRibbonVoice>();
builder.Services.AddScoped<ViewDropUploader>();
builder.Services.AddScoped<ViewFolderGate>();
builder.Services.AddScoped<ListEditLauncher>();
builder.Services.AddScoped<GalleryEditorLauncherService>();
builder.Services.AddScoped<MediaTileComposerService>();
builder.Services.AddScoped<RecentViewAssetAdapter>();
builder.Services.AddScoped<SavedItemService>();
builder.Services.AddScoped<MediaReactionService>();
builder.Services.AddSingleton(dashboardConfig.LoadPlaybackClientSettings());
builder.Services.AddSingleton(dashboardConfig.LoadAppStoreLinks());
builder.Services.AddScoped<PlaybackSessionController>();
builder.Services.AddScoped<MusicRadioSession>();
builder.Services.AddScoped<AudiobookBookmarkActionService>(services =>
{
    var nativeOwner = services.GetRequiredService<IAudiobookBookmarkNativeOwner>();
    return new AudiobookBookmarkActionService(
        services.GetRequiredService<IEngineApiClient>(),
        (context, draft, ct) => nativeOwner.PreviewCapturedDraftAsync(context, draft, ct));
});
builder.Services.AddScoped<IAudiobookBookmarkCaptureOwner>(services => services.GetRequiredService<AudiobookBookmarkActionService>());
builder.Services.AddScoped<IAudiobookBookmarkLeaseInvalidator>(services => services.GetRequiredService<AudiobookBookmarkActionService>());
builder.Services.AddScoped<IAudiobookBookmarkAuthoritySource, PlaybackAudiobookBookmarkAuthoritySource>();
builder.Services.AddScoped<IAudiobookBookmarkNativeOwner, PlaybackAudiobookBookmarkNativeOwner>();
builder.Services.AddScoped<AudiobookBookmarkCommandDispatcher>(services =>
{
    var nativeOwner = services.GetRequiredService<IAudiobookBookmarkNativeOwner>();
    var actionService = services.GetRequiredService<AudiobookBookmarkActionService>();
    return new AudiobookBookmarkCommandDispatcher(
        services.GetRequiredService<ListenPlaybackCommandOwner>().RecipientId,
        actionService,
        actionService,
        actionService,
        nativeOwner,
        services.GetRequiredService<IAudiobookBookmarkAuthoritySource>());
});
builder.Services.AddScoped<ListenPlaybackCommandOwner>();
builder.Services.AddScoped<IPlaybackCommandSink, DirectPlaybackCommandSink>();
builder.Services.AddScoped<PlaybackLyricsSelectionOwner>();
builder.Services.AddScoped<PlaybackIdentityNavigationOwner>();
builder.Services.AddScoped<PlaybackLyricsPresenter>();
builder.Services.AddScoped<PlaybackTransientToolCoordinator>();
builder.Services.AddScoped<PlaybackCastLinkService>();
builder.Services.AddScoped<PlaybackRemoteController>();
builder.Services.AddScoped<VideoPresentationResolver>();
builder.Services.AddScoped<IListenPlaybackCommandChannel, BroadcastListenPlaybackCommandChannel>();
builder.Services.AddScoped<IAudiobookBookmarkActions>(services =>
{
    var recipientId = services.GetRequiredService<ListenPlaybackCommandOwner>().RecipientId;
    var dispatcher = services.GetRequiredService<AudiobookBookmarkCommandDispatcher>();
    return new ListenPlaybackCommandActionsClient(recipientId, recipientId,
        new InProcessListenPlaybackCommandChannel(recipientId, dispatcher));
});
builder.Services.AddScoped<ShellActivityState>();
builder.Services.AddScoped<MediaEngine.Web.Services.Integration.PlayingNowState>();
builder.Services.AddScoped<ActivityNotificationQueue>();
builder.Services.AddScoped<ListenAudioDragService>();
builder.Services.AddScoped<SongDragDropService>();
builder.Services.AddScoped<ListenPageState>();
builder.Services.AddScoped<IUserPlaybackPreferencesAccessor, UserPlaybackPreferencesAccessor>();
builder.Services.AddScoped<PlayerPreferenceService>();
builder.Services.AddScoped<PlaybackSettingsActions>();
builder.Services.AddScoped<PlaybackTimelineScope>();
builder.Services.AddScoped<ContextSidebarPreferences>();
builder.Services.AddScoped<IContextSidebarPreferences>(services => services.GetRequiredService<ContextSidebarPreferences>());
builder.Services.AddScoped<ListenContextSidebarState>();
builder.Services.AddScoped<NowPlayingLauncher>();
builder.Services.AddScoped<ContextSidebarCoordinator>();
builder.Services.AddScoped<IDetailsOverlayHistory, DetailsOverlayJsHistory>();
builder.Services.AddScoped<DetailsOverlayState>();
builder.Services.AddScoped<DetailsOverlayOutletState>();
builder.Services.AddScoped<DetailPreviewState>();

// Provider Catalogue (scoped = one API client per SignalR circuit).
// Caches provider UI metadata from GET /providers/catalogue in IMemoryCache while
// keeping the circuit-scoped Engine API failure state out of the root provider.
builder.Services.AddScoped<ProviderCatalogueService>();
builder.Services.AddScoped<MetadataSettingsStateService>();

// ── Device Context (scoped = per-tab; a TV in television mode won't affect a mobile session) ──
// Generalised device-context model supporting web, mobile, and television classes.
builder.Services.AddScoped<DeviceContextService>();

// ── Build ─────────────────────────────────────────────────────────────────────
var app = builder.Build();

if (proxyPort is null
    && (networkSettings.Remote.TrustedProxies.Count > 0 || networkSettings.Remote.TrustedProxyNetworks.Count > 0))
{
    app.Logger.LogWarning(
        "Trusted proxies are configured but no proxy port is set (remote.proxy_port). Forwarded headers are ignored " +
        "on the main port, so point the reverse proxy at a proxy port or its visitors will look like one shared address " +
        "(the reverse proxy's own).");
}

// Forwarded scheme/client information must be established before HSTS,
// redirection, authentication, and URL generation. Forwarded headers are honoured
// only on the dedicated proxy port (remote.proxy_port), from loopback plus the
// explicitly configured proxy addresses/networks; the main port ignores them.
app.UseForwardedHeadersOnProxyPort(proxyPort);
app.UseHostAllowList();
// Packaged TV apps (null or app-scheme origin) may call the app door cross-origin; nothing else gets CORS.
app.UseNativeAppCors();
app.UseWebSockets();
app.UseResponseCompression();
if (app.Environment.IsDevelopment() && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TUVIMA_HOME_MEDIA_QA")))
{
    app.UseMiddleware<MediaEngine.Web.Services.HomeMediaQaTextMiddleware>();
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStatusCodePagesExceptDoors("/not-found");
app.UseHttpsRedirection();
app.UseRequestLocalization();
app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<PasswordChangeRedirectMiddleware>();
app.UseAntiforgery();

app.MapFaviconIco();
app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = _ => false,
}).AllowAnonymous();
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains("readiness"),
    ResponseWriter = async (context, report) =>
    {
        context.Response.ContentType = "text/plain";
        await context.Response.WriteAsync(report.Status.ToString().ToLowerInvariant());
    },
}).AllowAnonymous();

app.MapGet("/_tuvima/remote-probe", (HttpContext context, string? nonce) => Results.Ok(new
{
    product = "Tuvima Library",
    nonce = nonce ?? string.Empty,
    secure = context.Request.IsHttps,
})).AllowAnonymous();

// ── Culture cookie setter ─────────────────────────────────────────────────────
// Sets the ASP.NET Core culture cookie and redirects back to the requested page.
// Called by the Dashboard layout via forceLoad navigation after saving a new language.
app.MapGet("/culture/set", (string culture, string redirectUri, HttpContext ctx) =>
{
    if (supportedCultures.Any(c => string.Equals(c.Name, culture, StringComparison.OrdinalIgnoreCase)))
    {
        ctx.Response.Cookies.Append(
            CookieRequestCultureProvider.DefaultCookieName,
            CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(culture)),
            new CookieOptions { Expires = DateTimeOffset.UtcNow.AddYears(1), IsEssential = true });
    }
    return Results.Redirect(redirectUri);
}).AllowAnonymous();

app.MapMethods("/engine-stream/{assetId:guid}", [HttpMethods.Get, HttpMethods.Head], ProxyEngineStreamAsync)
    .WithName("ProxyEngineMediaStream")
    .WithSummary("Proxies Engine media bytes through the Dashboard origin for browser media playback.")
    .RequireAuthorization();

app.MapMethods("/engine-extra/{extraId:guid}/file", [HttpMethods.Get, HttpMethods.Head],
        (Guid extraId, HttpContext ctx, IHttpClientFactory httpFactory, CancellationToken ct) =>
            ProxyEngineExtraAsync($"/api/v1/extras/{extraId:D}/file", ctx, httpFactory, ct))
    .WithName("ProxyEngineExtraFile")
    .WithSummary("Proxies one Extras file (guidebook, clip or picture) through the Dashboard origin so the browser can range-read it.")
    .RequireAuthorization();

// Theme music (small extras D3): the theme tune next to a title, through the Dashboard origin. The Engine opens it only for a profile that
// has theme music on and may open the title, and answers 404 otherwise.
app.MapMethods("/engine-theme-music/{titleId:guid}", [HttpMethods.Get, HttpMethods.Head],
        (Guid titleId, HttpContext ctx, IHttpClientFactory httpFactory, CancellationToken ct) =>
            ProxyEngineExtraAsync($"/api/v1/theme-music/{titleId:D}/file", ctx, httpFactory, ct))
    .WithName("ProxyEngineThemeMusic")
    .WithSummary("Proxies a title's theme tune through the Dashboard origin so the browser can read it.")
    .RequireAuthorization();

app.MapGet("/engine-extra/{extraId:guid}/thumbnail",
        (Guid extraId, HttpContext ctx, IHttpClientFactory httpFactory, CancellationToken ct) =>
            ProxyEngineExtraAsync($"/api/v1/extras/{extraId:D}/thumbnail", ctx, httpFactory, ct))
    .WithName("ProxyEngineExtraThumbnail")
    .WithSummary("Proxies an Extras card thumbnail through the Dashboard origin.")
    .RequireAuthorization();

app.MapGet("/engine-subtitles/{assetId:guid}", async (Guid assetId, string? language, HttpContext ctx, IHttpClientFactory factory, CancellationToken ct) =>
{
    using var request = new HttpRequestMessage(HttpMethod.Get, $"/stream/{assetId:D}/subtitles?language={Uri.EscapeDataString(language ?? "en")}");
    using var response = await factory.CreateClient("EngineApi").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    ctx.Response.StatusCode = (int)response.StatusCode;
    CopyResponseHeaders(response, ctx.Response);
    await response.Content.CopyToAsync(ctx.Response.Body, ct);
}).RequireAuthorization();

// A subtitle stream inside the video file, as WebVTT (subtitle menu fix). The Engine extracts it once and keeps it.
app.MapGet("/engine-embedded-subtitle/{assetId:guid}/{streamIndex:int}", async (Guid assetId, int streamIndex, HttpContext ctx, IHttpClientFactory factory, CancellationToken ct) =>
{
    using var request = new HttpRequestMessage(HttpMethod.Get, $"/stream/{assetId:D}/subtitles/embedded/{streamIndex}");
    using var response = await factory.CreateClient("EngineApi").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    ctx.Response.StatusCode = (int)response.StatusCode;
    CopyResponseHeaders(response, ctx.Response);
    await response.Content.CopyToAsync(ctx.Response.Body, ct);
}).WithName("ProxyEngineEmbeddedSubtitle")
  .WithSummary("Proxies one embedded subtitle stream as WebVTT through the Dashboard origin.")
  .RequireAuthorization();

// Scrub previews (Unified player v2 D9a): the index and sprite sheets of a video, through the Dashboard origin. The Engine applies the
// same access checks as streaming the file and answers 404 when the profile may not play it.
app.MapGet("/engine-scrub/{assetId:guid}/{file:regex(^(index\\.json|sheet-\\d{{3}}\\.jpg)$)}", async (Guid assetId, string file, HttpContext ctx, IHttpClientFactory factory, CancellationToken ct) =>
{
    using var request = new HttpRequestMessage(HttpMethod.Get, $"/stream/{assetId:D}/scrub/{Uri.EscapeDataString(file)}");
    using var response = await factory.CreateClient("EngineApi").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    ctx.Response.StatusCode = (int)response.StatusCode;
    CopyResponseHeaders(response, ctx.Response);
    await response.Content.CopyToAsync(ctx.Response.Body, ct);
}).WithName("ProxyEngineScrubPreview")
  .WithSummary("Proxies one scrub-preview index or sprite sheet through the Dashboard origin.")
  .RequireAuthorization();

// Video bookmark frames (Unified player v2 D21a): the still taken at a bookmark's time, through the Dashboard origin. The Engine shows it
// only to a profile that may see the bookmark and answers 404 otherwise. The bookmark id is the only thing the route accepts.
app.MapGet("/engine-bookmark-frame/{bookmarkId:guid}", async (Guid bookmarkId, HttpContext ctx, IHttpClientFactory factory, CancellationToken ct) =>
{
    using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/player/bookmarks/{bookmarkId:D}/frame");
    using var response = await factory.CreateClient("EngineApi").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    ctx.Response.StatusCode = (int)response.StatusCode;
    CopyResponseHeaders(response, ctx.Response);
    await response.Content.CopyToAsync(ctx.Response.Body, ct);
}).WithName("ProxyEngineBookmarkFrame")
  .WithSummary("Proxies one video bookmark frame through the Dashboard origin.")
  .RequireAuthorization();

app.MapGet("/engine-text-track/{assetId:guid}/{trackId:guid}", async (Guid assetId, Guid trackId, HttpContext ctx, IHttpClientFactory factory, CancellationToken ct) =>
{
    using var request = new HttpRequestMessage(HttpMethod.Get, $"/stream/{assetId:D}/text-tracks/{trackId:D}");
    using var response = await factory.CreateClient("EngineApi").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    ctx.Response.StatusCode = (int)response.StatusCode;
    CopyResponseHeaders(response, ctx.Response);
    await response.Content.CopyToAsync(ctx.Response.Body, ct);
}).RequireAuthorization();

// The log of every file an organising job moved, as a CSV download. The browser only ever talks to the Dashboard; the Engine
// checks that the signed-in person is an administrator.
app.MapGet("/engine-folder-log/{operationId:guid}", async (Guid operationId, HttpContext ctx, IHttpClientFactory factory, CancellationToken ct) =>
{
    using var request = new HttpRequestMessage(HttpMethod.Get, $"/settings/libraries/folders/jobs/{operationId:D}/log/export");
    using var response = await factory.CreateClient("EngineApi").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    ctx.Response.StatusCode = (int)response.StatusCode;
    CopyResponseHeaders(response, ctx.Response);
    await response.Content.CopyToAsync(ctx.Response.Body, ct);
}).RequireAuthorization();

// The small pictures kept with a person's activity are private to them, so the Engine is asked as the signed-in person.
app.MapGet("/engine-activity-artwork/{key}", async (string key, string? scope, HttpContext ctx, IHttpClientFactory factory, CancellationToken ct) =>
{
    if (!PersonalActivityArtworkPath.IsValidKey(key))
    {
        return Results.NotFound();
    }

    var path = PersonalActivityArtworkPath.EnginePath(key)
        + (string.IsNullOrWhiteSpace(scope) ? string.Empty : "?scope=" + Uri.EscapeDataString(scope));
    using var request = new HttpRequestMessage(HttpMethod.Get, path);
    using var response = await factory.CreateClient("EngineApi").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    ctx.Response.StatusCode = (int)response.StatusCode;
    CopyResponseHeaders(response, ctx.Response);
    await response.Content.CopyToAsync(ctx.Response.Body, ct);
    return Results.Empty;
}).RequireAuthorization();

// The CSV of exactly what the Activity filters show. Only the filters are passed on, never paging, and the Engine decides
// whose activity the signed-in person may export.
app.MapGet("/engine-activity-export", async (HttpContext ctx, IHttpClientFactory factory, CancellationToken ct) =>
{
    var filters = ctx.Request.Query
        .Where(pair => PersonalActivityRequest.FilterKeys.Contains(pair.Key))
        .SelectMany(pair => pair.Value.Select(value => $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(value ?? string.Empty)}"))
        .ToArray();
    var path = "/api/v1/activity/export.csv" + (filters.Length == 0 ? string.Empty : "?" + string.Join('&', filters));
    using var request = new HttpRequestMessage(HttpMethod.Get, path);
    using var response = await factory.CreateClient("EngineApi").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    ctx.Response.StatusCode = (int)response.StatusCode;
    CopyResponseHeaders(response, ctx.Response);
    await response.Content.CopyToAsync(ctx.Response.Body, ct);
}).RequireAuthorization();

app.MapMethods(
        "/engine-hls/{grant}/{packageId:guid}/{**resourcePath}",
        [HttpMethods.Get, HttpMethods.Head],
        ProxyEngineHlsAsync)
    .WithName("ProxyEngineAdaptiveHls")
    .WithSummary("Proxies one signed adaptive HLS package through the Dashboard origin.")
    .RequireAuthorization();

app.MapMethods("/engine-image/{**enginePath}", [HttpMethods.Get, HttpMethods.Head], ProxyEngineImageAsync)
    .WithName("ProxyEngineImage")
    .WithSummary("Proxies authenticated Engine artwork through the Dashboard origin.")
    .RequireAuthorization();

app.MapEngineBookProxy();
app.MapImportUploadRelay();
app.MapViewMediaProxy();

app.MapDashboardAuthenticationEndpoints(registeredExternalProviders);
app.MapClientApiEdge();
app.MapCastReceiverRelay();

if (registeredExternalProviders.Count > 0)
{
    app.MapGet("/auth/external/{providerId}", (string providerId, string? returnUrl) =>
        {
            var provider = registeredExternalProviders.FirstOrDefault(
                candidate => candidate.Id.Equals(providerId, StringComparison.OrdinalIgnoreCase));
            if (provider is null)
            {
                return Results.NotFound();
            }

            var safeReturnUrl = !string.IsNullOrWhiteSpace(returnUrl)
                && returnUrl.StartsWith('/')
                && !returnUrl.StartsWith("//", StringComparison.Ordinal)
                    ? returnUrl
                    : "/";
            return Results.Challenge(
                new Microsoft.AspNetCore.Authentication.AuthenticationProperties { RedirectUri = safeReturnUrl },
                [provider.AuthenticationScheme]);
        })
        .AllowAnonymous();
}

app.MapStaticAssets().AllowAnonymous();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

try
{
    app.Run();
}
catch (IOException ex) when (StartupFailureClassifier.IsAddressAlreadyInUse(ex))
{
    app.Logger.LogError(ex, "Library Dashboard could not start because one of its configured addresses is already in use");
    Console.Error.WriteLine("Library Dashboard could not start because port 5016 is already in use. Stop the process using that port, then start Library again.");
    Environment.ExitCode = 98;
}

static async Task ProxyEngineStreamAsync(
    Guid assetId,
    HttpContext ctx,
    IHttpClientFactory httpFactory,
    CancellationToken ct)
{
    var client = httpFactory.CreateClient("EngineApi");
    using var request = new HttpRequestMessage(HttpMethod.Get, $"/stream/{assetId:D}");
    CopyRequestHeader(ctx, request, "Range");
    CopyRequestHeader(ctx, request, "If-Range");

    using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    ctx.Response.StatusCode = (int)response.StatusCode;
    CopyResponseHeaders(response, ctx.Response);

    if (HttpMethods.IsHead(ctx.Request.Method))
    {
        return;
    }

    await response.Content.CopyToAsync(ctx.Response.Body, ct);
}

static async Task ProxyEngineExtraAsync(
    string enginePath,
    HttpContext ctx,
    IHttpClientFactory httpFactory,
    CancellationToken ct)
{
    var client = httpFactory.CreateClient("EngineApi");
    using var request = new HttpRequestMessage(
        HttpMethods.IsHead(ctx.Request.Method) ? HttpMethod.Head : HttpMethod.Get,
        enginePath);
    CopyRequestHeader(ctx, request, "Range");
    CopyRequestHeader(ctx, request, "If-Range");

    using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    ctx.Response.StatusCode = (int)response.StatusCode;
    CopyResponseHeaders(response, ctx.Response);
    if (!HttpMethods.IsHead(ctx.Request.Method))
    {
        await response.Content.CopyToAsync(ctx.Response.Body, ct);
    }
}

static async Task ProxyEngineHlsAsync(
    string grant,
    Guid packageId,
    string? resourcePath,
    HttpContext ctx,
    IHttpClientFactory httpFactory,
    CancellationToken ct)
{
    var normalizedPath = (resourcePath ?? string.Empty).Replace('\\', '/').TrimStart('/');
    if (string.IsNullOrWhiteSpace(normalizedPath)
        || normalizedPath.Split('/').Any(segment => segment is ".." or "." || string.IsNullOrWhiteSpace(segment)))
    {
        ctx.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    var client = httpFactory.CreateClient("EngineApi");
    using var request = new HttpRequestMessage(
        HttpMethods.IsHead(ctx.Request.Method) ? HttpMethod.Head : HttpMethod.Get,
        $"/stream/hls/{Uri.EscapeDataString(grant)}/{packageId:D}/{normalizedPath}");
    using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    ctx.Response.StatusCode = (int)response.StatusCode;
    CopyResponseHeaders(response, ctx.Response);
    if (!HttpMethods.IsHead(ctx.Request.Method))
    {
        await response.Content.CopyToAsync(ctx.Response.Body, ct);
    }
}

static Task ProxyEngineImageAsync(
    string enginePath,
    HttpContext ctx,
    IHttpClientFactory httpFactory,
    CancellationToken ct) =>
    EngineImageProxyEndpoint.HandleAsync(enginePath, ctx, httpFactory.CreateClient("EngineArtwork"), ct);

static void CopyRequestHeader(HttpContext ctx, HttpRequestMessage request, string headerName)
{
    if (ctx.Request.Headers.TryGetValue(headerName, out var values))
    {
        request.Headers.TryAddWithoutValidation(headerName, values.ToArray());
    }
}

static void CopyResponseHeaders(HttpResponseMessage source, HttpResponse target)
{
    foreach (var header in source.Headers)
    {
        target.Headers[header.Key] = header.Value.ToArray();
    }

    foreach (var header in source.Content.Headers)
    {
        target.Headers[header.Key] = header.Value.ToArray();
    }

    target.Headers.Remove("transfer-encoding");
}

sealed class DashboardEngineHealthCheck(IHttpClientFactory httpClientFactory) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var client = httpClientFactory.CreateClient("EngineApi");
            using var response = await client.GetAsync("/health/live", cancellationToken);
            return response.IsSuccessStatusCode
                ? HealthCheckResult.Healthy("The Dashboard can reach the Engine liveness endpoint.")
                : HealthCheckResult.Unhealthy($"The Engine liveness endpoint returned HTTP {(int)response.StatusCode}.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy("The Dashboard cannot reach the Engine liveness endpoint.", ex);
        }
    }
}
