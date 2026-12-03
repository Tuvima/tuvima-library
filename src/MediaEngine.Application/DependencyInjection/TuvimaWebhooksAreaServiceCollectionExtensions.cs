using MediaEngine.Application.Webhooks;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaWebhooksAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaWebhooksArea(this IServiceCollection services)
    {
        services.AddSingleton<IWebhookDnsResolver, WebhookDnsResolver>();
        services.AddSingleton<WebhookDestinationPolicy>();
        services.AddSingleton<IWebhookTransport, WebhookTransport>();
        return services;
    }
}
