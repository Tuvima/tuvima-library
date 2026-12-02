using MediaEngine.Application.Unmatched;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaUnmatchedAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaUnmatchedArea(this IServiceCollection services)
    {
        services.AddSingleton<UnmatchedRetryWake>();
        services.AddSingleton<UnmatchedAssetService>();
        services.AddSingleton<UnmatchedCountService>();
        services.AddSingleton<ItemLookupStateService>();
        return services;
    }
}
