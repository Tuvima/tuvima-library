#if DEBUG
using MediaEngine.Api.DevSupport;
#endif
using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Realtime;
using MediaEngine.Api.Security;
using MediaEngine.Domain;

namespace MediaEngine.Api.DependencyInjection;

public static class ApiEndpointRouteBuilderExtensions
{
    public static WebApplication MapEngineEndpoints(this WebApplication app)
    {
        app.MapHub<Intercom>(SignalREvents.IntercomPath)
            .RequireRateLimiting(LiveUpdatesRateLimitPolicies.IntercomHub)
            .AllowAnonymous();
        app.MapHub<ApplicationEventsHub>(MediaEngine.Contracts.Authentication.ApplicationEventClientMethods.HubPath)
            .RequireRateLimiting(LiveUpdatesRateLimitPolicies.ApplicationEventsHub)
            .RequireAuthorization(AuthPolicies.Authenticated);
        app.MapSystemEndpoints();
        app.MapSetupEndpoints();
        app.MapAuthenticationEndpoints();
        app.MapAccountEndpoints();
        app.MapApplicationEndpoints();
        app.MapApplicationWebhookEndpoints();
        app.MapClientAuthorizationEndpoints();
        app.MapMaintenanceEndpoints();
        app.MapCollectionEndpoints();
        app.MapImportEndpoints();
        app.MapLibraryEndpoints();
        app.MapUnmatchedEndpoints();
        app.MapLibraryFolderActionEndpoints();
        app.MapFolderFirstCheckEndpoints();
        app.MapStreamEndpoints();
        app.MapScrubPreviewEndpoints();
        app.MapHlsStreamEndpoints();
        app.MapCastEndpoints();
        app.MapViewEndpoints();
        app.MapViewDiscoveryEndpoints();
        app.MapViewClientEndpoints();
        app.MapViewTransfers();
        app.MapPlaybackEndpoints();
        app.MapPlayerEndpoints();
        app.MapBookmarkFrameEndpoints();
        app.MapEditorBookmarkEndpoints();
        app.MapCompanionEndpoints();
        app.MapPrivateWorldEndpoints();
        app.MapWatchTogetherEndpoints();
        app.MapWatchTogetherChatEndpoints();
        app.MapWatchTogetherAnnouncementEndpoints();
        app.MapOpdsEndpoints();
        app.MapOfflineReading();
        app.MapReadEndpoints();
        app.MapReaderEndpoints();
        app.MapNotebookEndpoints();
        app.MapIngestionEndpoints();
        app.MapImportUploadEndpoints();
        app.MapEnrichmentRefreshEndpoints();
        app.MapOperationsEndpoints();
        app.MapCapabilityEndpoints();
        app.MapMetadataEndpoints();
        app.MapReviewEndpoints();
        app.MapSettingsEndpoints();
        app.MapStashBoxEndpoints();
        app.MapOcrSettingsEndpoints();
        app.MapToolRequirementsEndpoints();
        app.MapSettingsNoticeEndpoints();
        app.MapNetworkEndpoints();
        app.MapServerFolderEndpoints();
        app.MapFolderJobEndpoints();
        app.MapProviderCatalogueEndpoints();
        app.MapUISettingsEndpoints();
        app.MapProfileEndpoints();
        app.MapProfileStateEndpoints();
        app.MapVaultEndpoints();
        app.MapPersonEndpoints();
        app.MapWorkEndpoints();
        app.MapProgressEndpoints();
        app.MapActivityEndpoints();
        app.MapLibraryActivity();
        app.MapAreaReadiness();
        app.MapPlayingNow();
        app.MapActivityRuns();
        app.MapPersonalActivityEndpoints();
        app.MapPersonalReviewEndpoints();
        app.MapPersonalTasteEndpoints();
        app.MapLogEndpoints();
        app.MapDisplayEndpoints();
        app.MapDisplayGridPreferenceEndpoints();
        app.MapDisplayLanePreferenceEndpoints();
        app.MapCollectionClientEndpoints();
        app.MapClientPlaylistEditEndpoints();
        app.MapDetailEndpoints();
        app.MapExtrasEndpoints();
        app.MapSupportingFileEndpoints();
        app.MapUniverseGraphEndpoints();
        app.MapUniverseAppearanceEndpoints();
        app.MapSharedEntityEditorEndpoints();
        app.MapUniverseLoreEndpoints();
        app.MapCharacterEndpoints();
        app.MapLibraryItemEndpoints();
        app.MapExcludedFileEndpoints();
        app.MapItemCanonicalEndpoints();
        app.MapSearchEndpoints();
        app.MapAiEndpoints();
        app.MapCloudAiEndpoints();
        app.MapPluginEndpoints();
        app.MapPluginSourceEndpoints();
        app.MapNotificationEndpoints();
        app.MapReleaseEndpoints();
        app.MapSmallExtrasEndpoints();
        app.MapTuvimaIdEndpoints();
        app.MapTuvimaIdSignInEndpoints();
        app.MapPlayerConvenienceEndpoints();
        app.MapMusicRadioEndpoints();
        app.MapMobileVersionEndpoints();
        app.MapBackupDestinationEndpoints();
        app.MapLiveTvEndpoints();
        app.MapLiveTvChannelEndpoints();
        app.MapLiveTvStreamEndpoints();
        app.MapLiveTvRecordingEndpoints();
        app.MapPluginHostEndpoints();
        app.MapPluginPageEndpoints();
        app.MapApprovalEndpoints();
        app.MapPluginApplicationServiceEndpoints();

        return app;
    }

    /// <summary>
    /// Whether this Engine maps the development-only actions (<c>/debug/*</c> and <c>/dev/*</c>): only a DEBUG build
    /// running in the Development environment does. <see cref="MapDevelopmentEngineEndpoints"/> and the
    /// <c>GET /system/development-tools</c> answer both read this, so what the Dashboard is told can never drift from
    /// what is actually mapped.
    /// </summary>
    public static bool OffersDevelopmentEndpoints(this IHostEnvironment environment)
    {
#if DEBUG
        return environment.IsDevelopment();
#else
        ArgumentNullException.ThrowIfNull(environment);
        return false;
#endif
    }

    public static WebApplication MapDevelopmentEngineEndpoints(this WebApplication app)
    {
        if (app.Environment.OffersDevelopmentEndpoints())
        {
#if DEBUG
            app.MapDebugEndpoints();
            app.MapDevSeedEndpoints();
            app.MapIntegrationTestEndpoints();
            app.MapMediaOperationDevEndpoints();
            app.MapRealMediaEndpoints();
#endif
        }

        return app;
    }
}
