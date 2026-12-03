using MediaEngine.Application.LiveTv;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaLiveTvAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaLiveTvArea(this IServiceCollection services)
    {
        services.AddSingleton<ILiveTvHttp, LiveTvHttp>();
        services.AddSingleton<ITunerDiscoveryTransport, UdpTunerDiscoveryTransport>();
        services.AddSingleton<IUsbDeviceLister, SystemUsbDeviceLister>();
        services.AddSingleton<LiveTvContentReader>();
        services.AddSingleton<HdHomeRunClient>();
        services.AddSingleton<LiveTvSourceSecrets>();
        services.AddSingleton<TunerDiscoveryService>();
        services.AddSingleton<UsbTunerService>();
        services.AddSingleton<LiveTvRefreshQueue>();
        services.AddSingleton<LiveTvRefreshService>();
        services.AddSingleton<LiveTvSourceService>();
        services.AddSingleton<LiveTvChannelService>();
        services.AddSingleton<LiveTvGuideReadService>();
        return services;
    }
}
