using MediaEngine.Application.WatchTogether;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaWatchTogetherAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaWatchTogetherArea(this IServiceCollection services)
    {
        services.AddSingleton<IWatchTogetherSessionService, WatchTogetherSessionService>();
        services.AddScoped<IWatchTogetherAccessService, WatchTogetherAccessService>();
        services.AddScoped<IWatchTogetherService, WatchTogetherService>();
        return services;
    }
}
