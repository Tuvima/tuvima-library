using MediaEngine.Application.Plugins;
using MediaEngine.Application.Plugins.AiFeatures;
using MediaEngine.Application.Plugins.Declarative;
using MediaEngine.Application.Plugins.Files;
using MediaEngine.Application.Plugins.Pages;
using MediaEngine.Application.Plugins.Service;
using MediaEngine.Application.Plugins.Setup;
using MediaEngine.Application.Plugins.Sources;
using MediaEngine.Application.Plugins.Trakt;
using MediaEngine.Application.ScheduledTasks;
using MediaEngine.Domain.Contracts;
using MediaEngine.Plugins;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaPluginsAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaPluginsArea(this IServiceCollection services)
    {
        services.AddSingleton<ITuvimaPlugin, TraktPlugin>();
        services.AddSingleton<AiFeatureRetractionService>();
        services.AddSingleton<DeclarativeAiStepRunner>();
        services.AddSingleton<PluginSettingsService>();
        services.AddSingleton<IPluginApprovalCheck, PluginApprovalCheck>();
        services.AddSingleton<PluginBlocklist>();
        services.AddSingleton<PluginPageService>();
        services.AddSingleton<PluginMetadataSourceFiles>();
        services.AddSingleton<PluginCatalog>();
        services.AddSingleton<ProviderCapabilityCatalogue>();
        services.AddSingleton<ProviderListings>();
        services.AddSingleton<PluginDirectoryService>();
        services.AddSingleton<PluginSignatureVerifier>();
        services.AddSingleton<PluginPackageInstaller>();
        services.AddSingleton<ILibraryUniverseQidGate, LibraryUniverseQidGate>();
        services.AddSingleton<PluginScheduledSegmentService>();
        services.AddSingleton<PluginToolRuntime>();
        services.AddSingleton<PluginAiClient>();
        services.AddSingleton<PluginAiGateway>();
        services.AddSingleton<IPluginPermissionGate, PluginPermissionGate>();
        services.AddSingleton<IPluginExecutionContextFactory, PluginExecutionContextFactory>();
        services.AddSingleton<PluginSegmentDetectionService>();

        // Host services: own records, recurring jobs, Library events and always-on work (developer-tools WP15).
        services.AddSingleton(PluginHostLimits.Default);
        services.AddSingleton<PluginHostStatusRegistry>();
        services.AddSingleton<PluginHttpRateLimiter>();
        services.AddSingleton<PluginHostServicesReader>();

        // Activity, failure reasons, the automatic pause and the People-action log (Plugin architecture spec D10, C10, C17, C25).
        services.AddSingleton<PluginCircuitBreaker>();
        services.AddSingleton<PluginActivityLimits>();
        services.AddSingleton<IPluginActivityLimits>(provider => provider.GetRequiredService<PluginActivityLimits>());
        services.AddSingleton<PluginActivityService>();
        services.AddSingleton<PluginLibraryLimitService>();
        services.AddSingleton<IPluginAccessGate, PluginAccessGate>();
        services.AddSingleton<PluginRemovalService>();
        services.AddSingleton<PluginCheckNowService>();
        services.AddSingleton<IPluginSettingValueSource, StashBoxSettingValueSource>();
        // The Plugin file card (v5 D54): Tuvima's own copy of each shipped plugin file, the shipped descriptions of compiled-in plugins
        // (the settings JSON each compiled-in plugin embeds; read only), the read and check service and the editor's save and reset.
        services.TryAddSingleton<IShippedPluginDescriptions, CompiledPluginDescriptions>();
        services.AddSingleton<PluginFileService>();
        services.AddSingleton<PluginFileEditor>();
        services.AddSingleton<PluginRestoreService>();
        services.AddSingleton<PluginPageModelService>();
        services.AddSingleton<PluginProfileConnectionService>();
        services.AddSingleton<PluginDeviceSignInService>();
        services.AddSingleton<PluginOutboxService>();
        services.AddSingleton<PluginDisplayService>();
        services.AddSingleton<PluginPlayDetailsService>();
        services.AddSingleton<PlayerPluginActionService>();
        services.AddSingleton<PluginOutboxWorker>();
        services.AddSingleton<PluginPeopleActionLog>();
        services.AddSingleton<PluginJobScheduler>();
        services.AddSingleton<IScheduledTaskDescriptorSource>(sp => sp.GetRequiredService<PluginJobScheduler>());
        services.AddSingleton<PluginEventDispatcher>();
        services.AddSingleton<PluginBackgroundHost>();

        // Plugins that are separate programs (developer-tools WP18): the keys the supervisor hands out and the lookup call.
        services.AddSingleton<PluginKeyRegistry>();
        services.AddSingleton<PluginServiceClient>();
        return services;
    }
}
