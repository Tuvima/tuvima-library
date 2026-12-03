using MediaEngine.Api.Services.Plugins;
using MediaEngine.Api.Services.Plugins.AiFeatures;
using MediaEngine.Api.Services.Plugins.Files;
using MediaEngine.Api.Services.Vault;
using MediaEngine.Application.DependencyInjection;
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
using MediaEngine.Application.Vault;
using MediaEngine.Domain.Contracts;
using MediaEngine.Plugin.CommercialSkip;
using MediaEngine.Plugin.FandomLore;
using MediaEngine.Plugin.ListenBrainz;
using MediaEngine.Plugin.MediaSegments;
using MediaEngine.Plugins;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MediaEngine.Api.DependencyInjection;

public static class TuvimaPluginServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaPlugins(this IServiceCollection services)
    {
        // Registered in name order, ahead of the assembly scan, so the plugin list is deterministic.
        services.AddSingleton<ITuvimaPlugin, DescriptionInsightsPlugin>();
        services.AddSingleton<ITuvimaPlugin, SeriesOrderPlugin>();
        services.AddSingleton<ITuvimaPlugin, SmartFilingPlugin>();
        services.AddSingleton<ITuvimaPlugin, TasteSummaryPlugin>();
        services.AddTuvimaPluginsArea();
        services.AddSingletonImplementations<ITuvimaPlugin>(
            expectedCount: 4,
            typeof(CommercialSkipPlugin).Assembly,
            typeof(FandomLorePlugin).Assembly,
            typeof(ListenBrainzPlugin).Assembly,
            typeof(SkipMarkersPlugin).Assembly);
        services.AddSingleton<MediaEngine.Application.Settings.LibraryKindListService>();
        // The one merged list of kinds (built-in plus switched-on plugins) that ingestion, the lookup guard, text tracks and artwork read.
        services.AddSingleton<ILibraryKindSource>(sp => sp.GetRequiredService<MediaEngine.Application.Settings.LibraryKindListService>());
        services.AddSingleton<MediaEngine.Api.Services.Settings.PipelineFlowEditor>();
        services.AddSingleton<PluginUniverseLoreService>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IVaultSectionOnlineLookup, VaultSectionOnlineLookup>();
        // The Plugin file card (v5 D54): Tuvima's own copy of each shipped plugin file (reads the files shipped inside the Engine and its install folder).
        services.TryAddSingleton<IShippedPluginFiles>(_ => new ShippedPluginFiles());
        services.AddTuvimaHttpClient(PluginDeviceSignInService.HttpClientName, TimeSpan.FromSeconds(20), addStandardResilience: false);
        services.AddHostedService(sp => sp.GetRequiredService<PluginOutboxWorker>());
        services.AddHostedService<PluginOrphanSweepHostedService>();

        // Plugins that are separate programs (developer-tools WP18): the supervisor, the keys it hands out and the lookup call.
        services.AddSingleton(sp => new PluginServiceHost(
            sp.GetRequiredService<PluginCatalog>(),
            sp.GetRequiredService<PluginHostStatusRegistry>(),
            sp.GetRequiredService<PluginKeyRegistry>(),
            sp.GetRequiredService<PluginHostLimits>(),
            sp.GetRequiredService<TimeProvider>(),
            () => LibraryAddress(sp),
            sp.GetRequiredService<ILogger<PluginServiceHost>>()));
        return services;
    }

    /// <summary>The address programs reach the Library on: this machine, on the port the Engine listens on.</summary>
    private static string? LibraryAddress(IServiceProvider services)
    {
        var address = services.GetService<IServer>()?.Features.Get<IServerAddressesFeature>()?.Addresses
            .FirstOrDefault(candidate => candidate.StartsWith("http", StringComparison.OrdinalIgnoreCase));
        if (address is null)
        {
            return null;
        }

        return Uri.TryCreate(
            address.Replace("://+", "://localhost", StringComparison.Ordinal)
                .Replace("://*", "://localhost", StringComparison.Ordinal)
                .Replace("://0.0.0.0", "://localhost", StringComparison.Ordinal)
                .Replace("://[::]", "://localhost", StringComparison.Ordinal),
            UriKind.Absolute,
            out var parsed)
            ? parsed.GetLeftPart(UriPartial.Authority)
            : null;
    }
}
