using MediaEngine.Application.LiveTv;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MediaEngine.Application.DependencyInjection;

/// <summary>Live TV watching and recording (spec live-tv-and-dvr WP3, WP4, WP5). The sources, channels and guide stay in the shell's own Live TV module until their move.</summary>
public static class TuvimaLiveTvServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaLiveTvRecording(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IDiskSpaceProbe, DriveDiskSpaceProbe>();
        services.TryAddSingleton<ILiveStreamProbe, FfprobeLiveStreamProbe>();
        services.TryAddSingleton<ILiveStreamPackager, FfmpegLiveStreamPackager>();
        services.TryAddSingleton<IStreamRecorder, FfmpegStreamRecorder>();

        services.AddSingleton<LiveTvTunerLedger>();
        services.AddSingleton<LiveTvRecordingPermissions>();
        services.AddSingleton<LiveStreamService>();
        services.AddSingleton<LiveTvRecordingSettingsService>();
        services.AddSingleton<RecordingLibraryHandoff>();
        services.AddSingleton<LiveTvRecordingBooker>();
        services.AddSingleton<LiveTvRecordingEngine>();
        services.AddSingleton<LiveTvRecordingService>();
        services.AddHostedService<LiveStreamReaper>();
        services.AddHostedService<LiveTvRecordingScheduler>();
        return services;
    }
}
