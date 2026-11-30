using MediaEngine.Api.Services;

namespace MediaEngine.Api.DependencyInjection;

public static class TuvimaLiveUpdateServiceCollectionExtensions
{
    /// <summary>
    /// Registers the background sender that fans live updates out to connected Dashboard screens. It needs the audience registry
    /// and authorizer from <see cref="ApplicationEventServiceCollectionExtensions.AddApplicationEvents"/>, which calls this.
    /// The container disposes the sender at shutdown, which stops its per-connection workers.
    /// </summary>
    public static IServiceCollection AddTuvimaLiveUpdates(this IServiceCollection services)
    {
        services.AddSingleton(new LiveUpdateSenderOptions());
        services.AddSingleton<LiveUpdateSender>();
        return services;
    }
}
