using MediaEngine.Application.DependencyInjection;
using MediaEngine.Application.Notifications;
using MediaEngine.Domain.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MediaEngine.Api.DependencyInjection;

public static class TuvimaNotificationServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaNotifications(this IServiceCollection services)
    {
        services.AddTuvimaNotificationsArea();
        services.TryAddSingleton(TimeProvider.System);
        services.AddHttpClient(TemplatedNotificationChannel.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddHostedService<NotificationDispatchWorker>();
        services.AddHostedService<NotificationSummaryWorker>();
        return services;
    }
}
