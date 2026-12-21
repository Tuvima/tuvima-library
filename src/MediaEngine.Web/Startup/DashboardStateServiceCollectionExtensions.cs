using MediaEngine.Web.Services.Companion;
using MediaEngine.Web.Services.Configuration;
using MediaEngine.Web.Services.Editing;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.MediaTiles;
using MediaEngine.Web.Services.Navigation;
using MediaEngine.Web.Services.Playback;
using MediaEngine.Web.Services.Theming;
using MediaEngine.Web.Services.Vault;

namespace MediaEngine.Web.Startup;

/// <summary>
/// The Dashboard's screen state and helpers, one set for each open screen (scoped to the live connection): navigation and
/// orchestration, the Vault, Watch Together, Live TV, editors, playback, the details overlay, providers and the device context.
/// Called from <c>Program.cs</c>.
/// </summary>
public static class DashboardStateServiceCollectionExtensions
{
    public static IServiceCollection AddDashboardState(
        this IServiceCollection collection,
        DashboardConfigurationReader dashboardConfig)
    {
        // ── State + Orchestration (scoped = one per SignalR circuit) ──────────────────
        collection.AddScoped<UniverseStateContainer>();
        collection.AddScoped<ICompanionDeviceIdStore, BrowserCompanionDeviceIdStore>();
        collection.AddScoped<CompanionState>();
        // The song table's remembered columns and widths per profile and place (music table spec D4) and the phone Songs sort (D21) live on
        // the profile, so they follow the person across devices; one shared writer keeps the two from overwriting each other.
        collection.AddScoped<SongTableProfileSettings>();
        collection.AddScoped<ISongTablePreferenceStore, ProfileSongTablePreferenceStore>();
        collection.AddScoped<ISongSortPreferenceStore, ProfileSongSortPreferenceStore>();

        // Vault mode and the Vault (Videos spec D17 to D45). NsfwModeState is the one place that decides whether anything about it is drawn.
        collection.AddScoped<IVaultPreferenceStore, BrowserVaultPreferenceStore>();
        collection.AddScoped<NsfwModeState>();
        collection.AddScoped<NsfwModeSwitching>();
        collection.AddScoped<VaultLibraryOnboarding>();
        // The Vault's lists and search come from the Engine's Vault routes (Videos spec WP14); only a session with Vault mode on is answered.
        collection.AddScoped<IVaultCatalogue, EngineVaultCatalogue>();
        // Seam until the Engine can put a folder into the Vault library (Videos spec WP11/WP12); makes no request.
        collection.AddScoped<IVaultFolderAttachment, EngineVaultFolderAttachment>();
        collection.AddScoped<ActiveProfileSessionService>();
        collection.AddScoped<ViewWorkspaceService>();
        collection.AddScoped<ViewAssetDragService>();
        collection.AddScoped<UIOrchestratorService>();
        // Watch Together: the room this circuit is in, the live pushes about it (the Dashboard's one Engine connection), and the one window that starts it.
        collection.AddSingleton(TimeProvider.System);
        collection.AddScoped<MediaEngine.Web.Services.WatchTogether.IWatchTogetherLiveSource>(services => services.GetRequiredService<UIOrchestratorService>());
        collection.AddScoped(services => new MediaEngine.Web.Services.WatchTogether.WatchTogetherState(
            services.GetRequiredService<IEngineApiClient>(),
            services.GetRequiredService<MediaEngine.Web.Services.WatchTogether.IWatchTogetherLiveSource>(),
            services.GetRequiredService<IActiveProfileAccessor>(),
            services.GetRequiredService<TimeProvider>()));
        collection.AddScoped<MediaEngine.Web.Services.WatchTogether.WatchTogetherLauncher>();
        // Watch Together chat: the room's switches and notes (never a message: the browser draws the list), and where "has read the chat card" is kept.
        collection.AddScoped<MediaEngine.Web.Services.WatchTogether.IWatchTogetherChatNoticeStore, MediaEngine.Web.Services.WatchTogether.EngineWatchTogetherChatNoticeStore>();
        collection.AddScoped<MediaEngine.Web.Services.WatchTogether.WatchTogetherChatState>();
        // Live TV and recording (spec live-tv-and-dvr WP6): whether Watch shows Live TV at all, the guide window, the player's stream and the Recordings page.
        collection.AddScoped<MediaEngine.Web.Services.LiveTv.LiveTvAvailabilityState>();
        collection.AddScoped<MediaEngine.Web.Services.LiveTv.LiveTvGuideState>();
        collection.AddScoped<MediaEngine.Web.Services.LiveTv.LiveTvPlayerState>();
        collection.AddScoped<MediaEngine.Web.Services.LiveTv.LiveTvRecordingsState>();
        collection.AddScoped<IngestionLiveDashboardState>();
        collection.AddScoped<CollectionEditorLauncherService>();
        collection.AddScoped<EditorHost>();
        collection.AddScoped<ViewEditorHost>();
        collection.AddScoped<ViewRibbonState>();
        collection.AddScoped<ViewRibbonVoice>();
        collection.AddScoped<ViewDropUploader>();
        collection.AddScoped<ViewFolderGate>();
        collection.AddScoped<ListEditLauncher>();
        collection.AddScoped<GalleryEditorLauncherService>();
        collection.AddScoped<MediaTileComposerService>();
        collection.AddScoped<RecentViewAssetAdapter>();
        collection.AddScoped<SavedItemService>();
        collection.AddScoped<MediaReactionService>();
        collection.AddSingleton(dashboardConfig.LoadPlaybackClientSettings());
        collection.AddSingleton(dashboardConfig.LoadAppStoreLinks());
        collection.AddScoped<PlaybackSessionController>();
        collection.AddScoped<MusicRadioSession>();
        collection.AddScoped<AudiobookBookmarkActionService>(services =>
        {
            var nativeOwner = services.GetRequiredService<IAudiobookBookmarkNativeOwner>();
            return new AudiobookBookmarkActionService(
                services.GetRequiredService<IEngineApiClient>(),
                (context, draft, ct) => nativeOwner.PreviewCapturedDraftAsync(context, draft, ct));
        });
        collection.AddScoped<IAudiobookBookmarkCaptureOwner>(services => services.GetRequiredService<AudiobookBookmarkActionService>());
        collection.AddScoped<IAudiobookBookmarkLeaseInvalidator>(services => services.GetRequiredService<AudiobookBookmarkActionService>());
        collection.AddScoped<IAudiobookBookmarkAuthoritySource, PlaybackAudiobookBookmarkAuthoritySource>();
        collection.AddScoped<IAudiobookBookmarkNativeOwner, PlaybackAudiobookBookmarkNativeOwner>();
        collection.AddScoped<AudiobookBookmarkCommandDispatcher>(services =>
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
        collection.AddScoped<ListenPlaybackCommandOwner>();
        collection.AddScoped<IPlaybackCommandSink, DirectPlaybackCommandSink>();
        collection.AddScoped<PlaybackLyricsSelectionOwner>();
        collection.AddScoped<PlaybackIdentityNavigationOwner>();
        collection.AddScoped<PlaybackLyricsPresenter>();
        collection.AddScoped<PlaybackTransientToolCoordinator>();
        collection.AddScoped<PlaybackCastLinkService>();
        collection.AddScoped<PlaybackRemoteController>();
        collection.AddScoped<VideoPresentationResolver>();
        collection.AddScoped<IListenPlaybackCommandChannel, BroadcastListenPlaybackCommandChannel>();
        collection.AddScoped<IAudiobookBookmarkActions>(services =>
        {
            var recipientId = services.GetRequiredService<ListenPlaybackCommandOwner>().RecipientId;
            var dispatcher = services.GetRequiredService<AudiobookBookmarkCommandDispatcher>();
            return new ListenPlaybackCommandActionsClient(recipientId, recipientId,
                new InProcessListenPlaybackCommandChannel(recipientId, dispatcher));
        });
        collection.AddScoped<ShellActivityState>();
        collection.AddScoped(sp => new PlayingNowState(sp.GetRequiredService<IEngineApiClient>(), sp.GetRequiredService<DashboardSessionAccessor>()));
        collection.AddScoped<ActivityNotificationQueue>();
        collection.AddScoped<ListenAudioDragService>();
        collection.AddScoped<SongDragDropService>();
        collection.AddScoped<ListenPageState>();
        collection.AddScoped<IUserPlaybackPreferencesAccessor, UserPlaybackPreferencesAccessor>();
        collection.AddScoped<PlayerPreferenceService>();
        collection.AddScoped<PlaybackSettingsActions>();
        collection.AddScoped<PlaybackTimelineScope>();
        collection.AddScoped<ReadingSyncTransfer>();
        collection.AddScoped<ContextSidebarPreferences>();
        collection.AddScoped<IContextSidebarPreferences>(services => services.GetRequiredService<ContextSidebarPreferences>());
        collection.AddScoped<ListenContextSidebarState>();
        collection.AddScoped<NowPlayingLauncher>();
        collection.AddScoped<ContextSidebarCoordinator>();
        collection.AddScoped<IDetailsOverlayHistory, DetailsOverlayJsHistory>();
        collection.AddScoped<DetailsOverlayState>();
        collection.AddScoped<DetailsOverlayOutletState>();

        // Provider Catalogue (scoped = one API client per SignalR circuit).
        // Caches provider UI metadata from GET /providers/catalogue in IMemoryCache while
        // keeping the circuit-scoped Engine API failure state out of the root provider.
        collection.AddScoped<ProviderCatalogueService>();
        collection.AddScoped<MetadataSettingsStateService>();

        // ── Device Context (scoped = per-tab; a TV in television mode won't affect a mobile session) ──
        // Generalised device-context model supporting web, mobile, and television classes.
        collection.AddScoped<DeviceContextService>();

        return collection;
    }
}
