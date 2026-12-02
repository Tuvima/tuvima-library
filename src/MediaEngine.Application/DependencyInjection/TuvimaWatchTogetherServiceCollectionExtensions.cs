using MediaEngine.Application.WatchTogether;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaWatchTogetherServiceCollectionExtensions
{
    /// <summary>
    /// Watch Together announcements out (watch-together spec v2 WP7): the line a room hands its news to, the worker that decides what is
    /// said and where it goes, and the administrator's saved choices. Needs the notification publisher, the application event producer and
    /// the profile and notification repositories, which the Engine registers elsewhere.
    /// </summary>
    public static IServiceCollection AddTuvimaWatchTogetherAnnouncements(this IServiceCollection services)
    {
        services.AddSingleton<IWatchTogetherAnnouncementSettingsSource, WatchTogetherAnnouncementSettingsSource>();
        services.AddSingleton<WatchTogetherAnnouncementService>();
        services.AddSingleton<WatchTogetherAnnouncementReach>();
        services.AddSingleton<WatchTogetherAnnouncer>();
        services.AddSingleton<IWatchTogetherAnnouncer>(provider => provider.GetRequiredService<WatchTogetherAnnouncer>());
        services.AddHostedService<WatchTogetherAnnouncementWorker>();
        return services;
    }
}
