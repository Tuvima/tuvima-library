using MediaEngine.Api.Services.Webhooks;
using MediaEngine.Application.DependencyInjection;
using MediaEngine.Application.Webhooks;
using MediaEngine.Storage;

namespace MediaEngine.Api.DependencyInjection;

public static class ApplicationWebhookServiceCollectionExtensions
{
    public static IServiceCollection AddApplicationWebhooks(this IServiceCollection services)
    {
        services.AddSingleton<ApplicationWebhookRepository>();
        services.AddTuvimaWebhooksArea();
        services.AddScoped<ApplicationWebhookService>();
        services.AddScoped<ApplicationWebhookTestSender>();
        services.AddScoped<ApplicationWebhookDispatcher>();
        services.AddHostedService<ApplicationWebhookWorker>();
        return services;
    }
}
