using MediaEngine.Application.Networking;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaNetworkingAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaNetworkingArea(this IServiceCollection services)
    {
        services.AddSingleton<NetworkRuntimeState>();
        services.AddSingleton<IUdpGatewayTransport, UdpGatewayTransport>();
        services.AddSingleton<IRouterNonceSource, RouterNonceSource>();
        services.AddSingleton<IUpnpDiscoveryTransport, UpnpDiscoveryTransport>();
        services.AddSingleton<ICommandRunner, SystemCommandRunner>();
        services.AddSingleton<INetworkEnvironmentService, NetworkEnvironmentService>();
        services.AddSingleton<IGatewayDiscoveryService, GatewayDiscoveryService>();
        services.AddSingleton(NetworkTopologyProbe.Capture());
        services.AddSingleton<INetworkTopologyService, NetworkTopologyService>();
        services.AddSingleton<NetworkStatusService>();
        services.AddSingleton<IRemoteAddressProbe, RemoteAddressProbe>();
        services.AddSingleton<IRemoteSignInReadinessReader, RemoteSignInReadinessReader>();
        services.AddSingleton<IOutsideSignInHistory, OutsideSignInHistory>();
        services.AddSingleton<IOutsideAccessGate, OutsideAccessGate>();
        services.AddSingleton<IRemoteCheckService, RemoteCheckService>();
        services.AddSingleton<IRemoteFixService, RemoteFixService>();
        services.AddSingleton<IRouterPortMapper, PcpRouterPortMapper>();
        services.AddSingleton<IRouterPortMapper, NatPmpRouterPortMapper>();
        services.AddSingleton<IRouterPortMapper>(provider => provider.GetRequiredService<UpnpRouterPortMapper>());
        services.AddSingleton<RouterPortMappingCoordinator>();
        services.AddSingleton<ISecureConnectionProbe, LoopbackSecureConnectionProbe>();
        services.AddSingleton<ILocalPortChecker, SocketLocalPortChecker>();
        services.AddSingleton<RouterDoorService>();
        services.AddSingleton<ITuvimaAddressService, TuvimaAddressService>();
        services.AddSingleton<ProbeTokenRegister>();
        services.AddSingleton<AwayConnectionService>();
        services.AddSingleton<IRemoteConnectivityProvider>(provider => provider.GetRequiredService<TailscaleRemoteConnectivityProvider>());
        return services;
    }
}
