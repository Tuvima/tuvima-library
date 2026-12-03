using MediaEngine.Application.ItemCanonical;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaItemCanonicalAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaItemCanonicalArea(this IServiceCollection services)
    {
        services.AddScoped<ItemPreferenceService>();
        services.AddScoped<ItemDisplayPreferenceService>();
        services.AddScoped<ItemVideoOrderService>();
        services.AddScoped<ItemVideoSeriesService>();
        services.AddScoped<ItemCanonicalSearchService>();
        services.AddScoped<ItemCanonicalApplyService>();
        services.AddScoped<ItemRetailMatchMovePreviewService>();
        services.AddScoped<ItemWikidataMatchService>();
        return services;
    }
}
