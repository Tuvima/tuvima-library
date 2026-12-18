using MediaEngine.Application.Playback;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaPlaybackAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaPlaybackArea(this IServiceCollection services)
    {
        services.AddScoped<IPhotoDownloadAccess, ViewPhotoDownloadAccess>();
        services.AddScoped<DeviceDownloadService>();
        // What the Dashboard's browsers measured about themselves this session, and what failed for them (playback-path D12, D13).
        services.AddSingleton<BrowserPlaybackAbilityRegistryService>();
        // The one "Video quality and devices" list and its saved values (playback-path D15).
        services.AddSingleton<VideoOptionsService>();
        services.AddSingleton<PlaybackCapacityBenchmark>();
        services.AddSingleton<PlaybackActivityRegistry>();
        services.AddSingleton<IEncodeLoadSampler, FfmpegProcessLoadSampler>();
        services.AddSingleton<EncodeSlotGate>(sp => new EncodeSlotGate(() => sp.GetRequiredService<PlaybackCapacityBenchmark>().EffectiveMaxEncodes(sp.GetRequiredService<IConfigurationLoader>().LoadTranscoding())));
        services.AddSingleton<IPlayingNowNames, PlayingNowNames>();
        services.AddSingleton<PlayingNowReadService>();
        services.AddSingleton<MediaEngine.Storage.Playback.DeliveryHistoryStore>();
        services.AddSingleton<DeliveryDiagnostics>();
        services.AddSingleton<AdaptiveHlsService>();
        // Scrub previews (Unified player v2 D9a): frames made ahead of time, in the Library's own cache.
        services.AddSingleton<MediaEngine.Processors.VideoFrameExtractor>();
        services.AddSingleton<ScrubPreviewCache>();
        services.AddSingleton<ScrubPreviewQueue>();
        services.AddSingleton<ScrubPreviewGenerator>();
        services.AddSingleton<ScrubPreviewSettingsService>();
        services.AddSingleton<MediaEngine.Storage.ScrubPreviewCandidateRepository>();
        services.AddSingleton<ITranscodeActivitySignal, TranscodeActivitySignal>();
        services.AddSingleton<MediaEngine.Storage.Playback.ReadingSyncRepository>();
        services.AddSingleton<ReadingSyncProcessor>();
        services.AddSingleton<ReadingSyncService>();
        // Bookmark frames (Unified player v2 D21a): one still per video bookmark, made right after the save, in the same cache family.
        services.AddSingleton<BookmarkFrameCache>();
        services.AddSingleton<BookmarkFrameService>();
        services.AddSingleton<AdaptiveHlsCleanupService>();
        services.AddSingleton<BookmarkClosenessProvider>();
        services.AddSingleton<PlayerBookmarkVisibility>();
        services.AddSingleton<AudiobookChapterNamingService>();
        services.AddSingleton<IUserPlaybackSettingsService, UserPlaybackSettingsService>();
        services.AddSingleton<IEncodeLanguageSource, EncodeLanguageSource>();
        return services;
    }
}
