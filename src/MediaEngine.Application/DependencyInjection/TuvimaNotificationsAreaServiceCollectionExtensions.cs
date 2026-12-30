using MediaEngine.Application.Notifications;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaNotificationsAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaNotificationsArea(this IServiceCollection services)
    {
        services.AddSingleton<NotificationQueue>();
        services.AddSingleton<INotificationPublisher>(provider => provider.GetRequiredService<NotificationQueue>());
        services.AddSingleton<SignInWatcher>();
        services.AddSingleton<NotificationSettingsAccessor>();
        services.AddSingleton<MediaEngine.Storage.ReleaseRepository>();
        services.AddSingleton<NotificationSummaryService>();
        services.AddSingleton<MailServerSettingsService>();
        services.AddSingleton<INotificationChannel, EmailNotificationChannel>();
        services.AddSingleton<INotificationChannelSource, PluginNotificationChannelSource>();
        services.AddSingleton<ChannelTypeCatalogue>();
        services.AddSingleton<SavedChannelService>();
        services.AddSingleton<IAsyncNotificationChannelSource, AddedChannelSource>();
        services.AddSingleton<NotificationService>();
        services.AddSingleton<NotificationChannelService>();
        return services;
    }
}
