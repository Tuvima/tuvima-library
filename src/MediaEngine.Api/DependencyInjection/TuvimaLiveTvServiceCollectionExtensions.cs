using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Services.LiveTv;
using MediaEngine.Application.DependencyInjection;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;
using MediaEngine.Storage.LiveTv;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MediaEngine.Api.DependencyInjection;

/// <summary>Live TV: tuner discovery, IPTV sources, channels and the guide (spec live-tv-and-dvr WP1, WP1b, WP2), and the shell's side of watching and recording (WP3 to WP5).</summary>
public static class TuvimaLiveTvServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaLiveTv(this IServiceCollection services)
    {
        services.AddSingleton<LiveTvSourceRepository>();
        services.AddSingleton<LiveTvChannelRepository>();
        services.AddSingleton<LiveTvGuideRepository>();
        services.AddSingleton<LiveTvRecordingRepository>();
        services.TryAddSingleton(TimeProvider.System);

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
        services.AddTuvimaLiveTvRecording();
        services.TryAddScoped<IProfileContentLimitRepository, ProfileContentLimitRepository>();
        services.AddScoped<LiveTvCallerResolver>();
        services.AddScoped<LiveTvStreamPlanner>();
        services.AddHostedService<LiveTvRefreshOperationWorker>();
        services.AddHostedService<LiveTvRefreshScheduler>();
        return services;
    }
}
