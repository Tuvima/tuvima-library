using MediaEngine.Api.Services.Networking;
using MediaEngine.Application.DependencyInjection;
using MediaEngine.Application.Networking;

namespace MediaEngine.Api.DependencyInjection;

public static class TuvimaNetworkServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaNetworking(this IServiceCollection services)
    {
        services.AddTuvimaNetworkingArea();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<NetworkConnectionClassifier>();
        services.AddHttpClient<UpnpRouterPortMapper>(client => client.Timeout = TimeSpan.FromSeconds(8));
        services.AddHostedService(provider => provider.GetRequiredService<RouterPortMappingCoordinator>());
        services.AddHostedService<LocalDiscoveryHostedService>();
        services.AddHttpClient<TailscaleRemoteConnectivityProvider>(client => client.Timeout = TimeSpan.FromSeconds(5));
        services.AddHostedService<RemoteConnectivityMonitor>();
        services.AddHttpClient<INetworkDiagnosticsService, NetworkDiagnosticsService>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(10);
        });
        return services;
    }
}
