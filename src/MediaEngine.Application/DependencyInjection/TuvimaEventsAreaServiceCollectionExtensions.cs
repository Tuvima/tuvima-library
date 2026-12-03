using MediaEngine.Application.Events;
using MediaEngine.Domain.Events;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaEventsAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaEventsArea(this IServiceCollection services)
    {
        services.AddSingleton<IApplicationEventDeliveryAuthorizer, ApplicationEventDeliveryAuthorizer>();
        services.AddSingleton<IApplicationEventProducer, ApplicationEventProducer>();
        return services;
    }
}
