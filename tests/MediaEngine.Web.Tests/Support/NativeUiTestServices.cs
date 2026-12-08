using MediaEngine.Web.Services.Theming;
using MediaEngine.Web.Services.Ui;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MediaEngine.Web.Tests;

internal static class NativeUiTestServices
{
    public static IServiceCollection AddNativeUiServices(this IServiceCollection services)
    {
        services.TryAddScoped<AppPopoverService>();
        // The universal editor is one service per circuit; pages bind to it and the layout draws it (render EditorPopover to see it).
        services.TryAddScoped<MediaEngine.Web.Services.Editing.EditorHost>();
        services.TryAddScoped<MediaEngine.Web.Services.Editing.ListEditLauncher>();
        // The photos, videos, documents and galleries editor: one window per circuit, and the ribbon the quick actions speak through.
        services.TryAddScoped<MediaEngine.Web.Services.Editing.ViewRibbonState>();
        services.TryAddScoped<MediaEngine.Web.Services.Editing.ViewRibbonVoice>();
        services.TryAddScoped<MediaEngine.Web.Services.Editing.ViewDropUploader>();
        services.TryAddScoped<MediaEngine.Web.Services.Editing.ViewFolderGate>();
        services.TryAddScoped(provider =>
        {
            var api = provider.GetService<MediaEngine.Web.Services.Integration.IEngineApiClient>() ?? EngineApiClientStub.CreateDefault();
            return new MediaEngine.Web.Services.Editing.ViewEditorHost(
                api,
                provider.GetRequiredService<DeviceContextService>(),
                provider.GetService<MediaEngine.Web.Services.Integration.ViewWorkspaceService>() ?? new MediaEngine.Web.Services.Integration.ViewWorkspaceService(api),
                provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<MediaEngine.Web.Services.Editing.ViewEditorHost>>());
        });
        services.TryAddScoped<AppDialogService>();
        services.TryAddScoped<IAppDialogService>(provider => provider.GetRequiredService<AppDialogService>());
        // Components that vary by form factor read it; tests that care register their own, initialised service first.
        services.TryAddScoped(_ => new DeviceContextService(EngineApiClientStub.CreateDefault()));
        // Mobile versions: shared by Settings, the Tools row and setup, so any page that draws the Tools features row needs it.
        // A page that does not register its own Engine stub gets the default one, which answers nothing, so the row stays hidden.
        services.AddLogging();
        services.TryAddScoped(provider => new MediaEngine.Web.Services.Settings.MobileVersionsState(
            provider.GetService<MediaEngine.Web.Services.Integration.IEngineApiClient>() ?? EngineApiClientStub.CreateDefault(),
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<MediaEngine.Web.Services.Settings.MobileVersionsState>>()));
        services.TryAddScoped<MediaEngine.Web.Services.Settings.ApprovalFlow>();
        services.TryAddScoped<MediaEngine.Web.Services.Settings.ImportUploadState>();
        // Vault mode and the Vault. The state asks the page's own IEngineApiClient; a stub that does not know the route leaves it
        // off, which is what every other profile gets.
        services.AddLogging();
        services.TryAddScoped<MediaEngine.Web.Services.Vault.IVaultPreferenceStore, InMemoryVaultPreferenceStore>();
        services.TryAddScoped(provider => new MediaEngine.Web.Services.Vault.NsfwModeState(
            provider.GetService<MediaEngine.Web.Services.Integration.IEngineApiClient>() ?? EngineApiClientStub.CreateDefault(),
            provider.GetRequiredService<MediaEngine.Web.Services.Vault.IVaultPreferenceStore>(),
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<MediaEngine.Web.Services.Vault.NsfwModeState>>(),
            provider.GetService<TimeProvider>()));
        services.TryAddScoped<MediaEngine.Web.Services.Vault.NsfwModeSwitching>();
        services.TryAddScoped<MediaEngine.Web.Services.Vault.VaultLibraryOnboarding>();
        services.TryAddScoped<MediaEngine.Web.Services.Vault.IVaultCatalogue, MediaEngine.Web.Services.Vault.PendingVaultCatalogue>();
        services.TryAddScoped<MediaEngine.Web.Services.Vault.IVaultFolderAttachment, MediaEngine.Web.Services.Vault.EngineVaultFolderAttachment>();
        services.TryAddScoped<MediaEngine.Web.Services.Integration.IItsYouConfirmer>(_ => new ConfirmedActionRunnerTests.SpyConfirmer(confirmed: false));
        services.TryAddScoped<MediaEngine.Web.Components.Settings.LibraryFolderAddService>();
        services.TryAddScoped<MediaEngine.Web.Services.Navigation.SettingsAttentionState>();
        // The Libraries page's status line and Activity list follow the Engine's live ingestion state.
        services.TryAddScoped(provider => new MediaEngine.Web.Services.Integration.IngestionLiveDashboardState(
            provider.GetRequiredService<MediaEngine.Web.Services.Integration.IEngineApiClient>(),
            provider.GetRequiredService<MediaEngine.Web.Services.Integration.UIOrchestratorService>(),
            provider.GetRequiredService<MediaEngine.Web.Services.Integration.UniverseStateContainer>()));
        // Watch together: the layout and the video player draw its strip and invitation card; with no live channel there is never a room.
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<MediaEngine.Web.Services.WatchTogether.IWatchTogetherLiveSource, FakeLive>();
        services.TryAddScoped(provider => new MediaEngine.Web.Services.WatchTogether.WatchTogetherState(
            provider.GetService<MediaEngine.Web.Services.Integration.IEngineApiClient>() ?? EngineApiClientStub.CreateDefault(),
            provider.GetRequiredService<MediaEngine.Web.Services.WatchTogether.IWatchTogetherLiveSource>(),
            provider.GetService<MediaEngine.Web.Services.Integration.IActiveProfileAccessor>()));
        services.TryAddScoped(provider => new MediaEngine.Web.Services.WatchTogether.WatchTogetherLauncher(
            provider.GetRequiredService<IAppDialogService>(),
            provider.GetService<MediaEngine.Web.Services.Integration.IEngineApiClient>() ?? EngineApiClientStub.CreateDefault(),
            provider.GetRequiredService<MediaEngine.Web.Services.WatchTogether.WatchTogetherState>(),
            provider.GetService<MediaEngine.Web.Services.Playback.PlaybackSessionController>()
                ?? new MediaEngine.Web.Services.Playback.PlaybackSessionController(null!, null!),
            provider.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>()));
        // Watch together chat: the strip offers it only when the Engine says the server can; the default stub says nothing, so nothing shows.
        services.TryAddScoped<MediaEngine.Web.Services.WatchTogether.IWatchTogetherChatNoticeStore, MediaEngine.Web.Services.WatchTogether.SessionWatchTogetherChatNoticeStore>();
        services.TryAddScoped(provider => new MediaEngine.Web.Services.WatchTogether.WatchTogetherChatState(
            provider.GetService<MediaEngine.Web.Services.Integration.IEngineApiClient>() ?? EngineApiClientStub.CreateDefault(),
            provider.GetRequiredService<MediaEngine.Web.Services.WatchTogether.WatchTogetherState>(),
            provider.GetRequiredService<MediaEngine.Web.Services.WatchTogether.IWatchTogetherChatNoticeStore>()));
        // Live TV: Watch draws its menu entries from whether a source exists; by default the stub says the Engine cannot be reached, so nothing shows.
        services.TryAddScoped(provider => new MediaEngine.Web.Services.LiveTv.LiveTvAvailabilityState(
            provider.GetService<MediaEngine.Web.Services.Integration.IEngineApiClient>() ?? EngineApiClientStub.CreateDefault()));
        services.TryAddScoped(provider => new MediaEngine.Web.Services.LiveTv.LiveTvGuideState(
            provider.GetService<MediaEngine.Web.Services.Integration.IEngineApiClient>() ?? EngineApiClientStub.CreateDefault(),
            provider.GetRequiredService<TimeProvider>()));
        services.TryAddScoped(provider => new MediaEngine.Web.Services.LiveTv.LiveTvPlayerState(
            provider.GetService<MediaEngine.Web.Services.Integration.IEngineApiClient>() ?? EngineApiClientStub.CreateDefault(),
            provider.GetRequiredService<TimeProvider>()));
        services.TryAddScoped(provider => new MediaEngine.Web.Services.LiveTv.LiveTvRecordingsState(
            provider.GetService<MediaEngine.Web.Services.Integration.IEngineApiClient>() ?? EngineApiClientStub.CreateDefault()));
        return services;
    }
}
