using MediaEngine.Api.Endpoints;
using MediaEngine.Application.DependencyInjection;
using MediaEngine.Application.LiveTv;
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

        services.AddTuvimaLiveTvArea();
        services.AddTuvimaLiveTvRecording();
        services.TryAddScoped<IProfileContentLimitRepository, ProfileContentLimitRepository>();
        services.AddScoped<LiveTvCallerResolver>();
        services.AddScoped<LiveTvStreamPlanner>();
        services.AddHostedService<LiveTvRefreshOperationWorker>();
        services.AddHostedService<LiveTvRefreshScheduler>();
        return services;
    }
}
