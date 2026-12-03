using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Networking;
using MediaEngine.Application.DependencyInjection;
using MediaEngine.Application.Networking;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Services.ServerCertificates;

namespace MediaEngine.Api.DependencyInjection;

public static class TuvimaNetworkServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaNetworking(this IServiceCollection services)
    {
        services.AddTuvimaNetworkingArea();
        services.AddSingleton(TimeProvider.System);
        // Built-in HTTPS: the key and certificate live in the protected key folder (never in a backup), shared with the Dashboard.
        services.AddSingleton(provider => new ServerCertificateStore(Path.Combine(
            Environment.GetEnvironmentVariable("TUVIMA_DATA_PROTECTION_DIR")
                ?? Path.Combine(provider.GetRequiredService<IConfigurationLoader>().ConfigDirectoryPath, ".keys"),
            "server-certificate")));
        // Tuvima ID orders the certificate (away connection spec C1). Tuvima's address and certificate service ships in its wave 4: until
        // Tuvima ID is configured in this build the source says so plainly, and a development build with no Tuvima ID gets a stand-in so
        // the secure connection and the router door can be tried end to end with a test certificate.
        services.AddSingleton<ICertificateSource>(provider =>
        {
            var configured = provider.GetRequiredService<MediaEngine.Application.TuvimaId.TuvimaIdConfigurationProvider>().Current.IsEnabled;
            if (configured)
            {
                return ActivatorUtilities.CreateInstance<TuvimaCertificateSource>(provider);
            }

            return provider.GetService<Microsoft.Extensions.Hosting.IHostEnvironment>()?.IsDevelopment() == true
                ? new StandInCertificateSource(provider.GetRequiredService<TimeProvider>())
                : new UnavailableCertificateSource();
        });
        services.AddHostedService<CertificateRenewalHostedService>();
        services.AddSingleton<ITuvimaAddressService, TuvimaAddressService>();
        services.AddSingleton<ServerCertificateService>();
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
