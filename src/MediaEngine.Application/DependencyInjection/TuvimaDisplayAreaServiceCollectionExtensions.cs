using MediaEngine.Application.Display;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaDisplayAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaDisplayArea(this IServiceCollection services)
    {
        services.AddSingleton<NewTagRule>();
        // Raw projections remain shared and cacheable. The authorization projection (in the shell) and the composers are request
        // scoped so every response uses current authority.
        services.AddSingleton<IRawDisplayProjectionReadService, DisplayProjectionReadService>();
        services.AddSingleton<DisplayWorkProjectionReader>();
        services.AddSingleton<DisplayVisibleWorkReader>();
        services.AddScoped<ContributorShelfReadService>();
        services.AddSingleton<DisplayJourneyProjectionReader>();
        services.AddSingleton<DisplayFavoriteProjectionReader>();
        services.AddSingleton<DisplayHomeCollectionProjectionReader>();
        services.AddSingleton<DisplayLaneGroupPolicy>();
        services.AddSingleton<DisplayCardBuilder>();
        services.AddSingleton<DisplayShelfBuilder>();
        services.AddSingleton<DisplayFormatReader>();
        services.AddSingleton<DisplayGridPersonalReader>();
        services.TryAddSingleton<IHeroOrderer, DefaultHeroOrderer>();
        services.AddScoped<DisplayComposerService>();
        services.AddScoped<BrowseLibraryListService>();
        services.AddSingleton<BrowseFolderScope>();
        return services;
    }
}
