using MediaEngine.Api.Services.Playback;
using MediaEngine.Application.DependencyInjection;
using MediaEngine.Application.Playback;
using MediaEngine.Application.Taste;
using MediaEngine.Domain.Contracts;
using MediaEngine.Processors;
using MediaEngine.Processors.Contracts;
using MediaEngine.Processors.Extractors;
using MediaEngine.Processors.Processors;
using MediaEngine.Storage.Playback;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MediaEngine.Api.DependencyInjection;

public static class TuvimaPlaybackServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaPlayback(this IServiceCollection services)
    {
        services.AddSingleton<IFFmpegService, FFmpegService>();
        services.AddSingleton<PlaybackStateRepository>();
        services.AddSingleton<DeviceDownloadRepository>();
        services.AddTuvimaPlaybackArea();
        services.AddSingleton<AdaptiveHlsPackageRepository>();
        services.AddSingleton<PlaybackCapabilitiesService>();
        // The player conveniences (spec player-conveniences): the services live in the Application project; this adds the reader of subtitle lines.
        services.AddTuvimaPlayerConveniencesServices();
        services.AddScoped<MediaEngine.Application.PlayerConveniences.ISubtitleCueSource, MediaEngine.Api.Http.SubtitleCueSource>();
        services.AddSingleton<HlsAccessGrantService>();
        // Casting: a separate grant kind (its own Data Protection purpose) so HLS and cast grants can never be swapped.
        // Built by hand so the identity store (which a signed-in Dashboard session's grant is checked against on every request) can
        // never be silently left out; a missing registration fails here, at first use, rather than quietly refusing every session grant.
        services.AddSingleton(provider => new CastAccessGrantService(
            provider.GetRequiredService<IDataProtectionProvider>(),
            provider.GetRequiredService<IAccountRepository>(),
            provider.GetRequiredService<IApplicationRepository>(),
            provider.GetRequiredService<IClientAuthorizationRepository>(),
            provider.GetRequiredService<IPermissionRegistry>(),
            provider.GetService<TimeProvider>(),
            provider.GetRequiredService<IIdentityRepository>()));
        services.AddSingleton<CastSessionService>();
        services.AddScoped<ICastAssetAuthorizer, CatalogueCastAssetAuthorizer>();
        services.AddSingleton<PlayerSessionRepository>();
        services.AddSingleton<PlayerDeviceStateRepository>();
        services.AddSingleton<CompanionSessionRepository>();
        services.AddSingleton<AudiobookListenHistoryRepository>();
        services.AddSingleton<MusicPlayStatsRepository>();
        services.AddSingleton<AudiobookBookmarkRepository>();
        services.AddSingleton<StoryMomentReader>();
        services.AddSingleton<AdaptationRepository>();
        services.AddSingleton<IAdaptationSpeech, LocalAdaptationSpeech>();
        services.AddSingleton<AdaptationAlignmentService>();
        services.AddSingleton<BookmarkRecognitionRepository>();
        services.AddTuvimaReadingArea();
        services.TryAddSingleton<MediaEngine.Storage.NotebookRepository>();
        services.AddSingleton<MediaEngine.Storage.ReaderDeliveryRepository>();
        services.AddSingleton<MediaEngine.Storage.ReaderShelfRepository>();
        services.TryAddSingleton<MediaEngine.Application.Reading.NotebookService>();
        services.AddScoped<MediaEngine.Api.Security.ReaderShelfAccess>();
        services.AddScoped<MediaEngine.Api.Services.Reading.IReaderNextIssueService, MediaEngine.Api.Services.Reading.ReaderNextIssueService>();
        services.AddSingleton<BookmarkSetService>();
        services.AddSingleton<EditorBookmarkRepository>();
        services.AddSingleton<EditorBookmarksService>();
        services.AddScoped<EditorBookmarkOverviewService>();
        services.AddSingleton<ReaderBookmarkSetService>();
        services.AddSingleton<PageBookmarkSetService>();
        services.AddSingleton<AudiobookChapterTitleOverrideRepository>();
        services.AddSingleton<IPlaybackTelemetryRepository, PlaybackTelemetryRepository>();
        services.AddSingleton<IPlaybackActivityProbe, PlaybackActivityProbe>();
        services.AddTuvimaActivity();
        services.AddTuvimaTasteArea();
        services.AddSingleton<PlaybackTelemetryLifecycleService>();
        services.AddHostedService<PlaybackTelemetryMaintenanceService>();
        services.AddSingleton<PlayerService>();
        services.AddSingleton<ICompanionSessionService, CompanionSessionService>();
        services.AddSingleton<MediaEngine.Api.Security.PlayerCatalogueScope>();
        services.AddSingleton<IVideoMetadataExtractor, FFmpegVideoMetadataExtractor>();
        services.AddSingleton<IEpubContentService, EpubContentService>();
        return services;
    }
}
