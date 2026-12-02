using MediaEngine.Application.Collections;
using MediaEngine.Application.Collections.Packs;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaCollectionsAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaCollectionsArea(this IServiceCollection services)
    {
        services.AddScoped<CollectionBrowseService>();
        services.AddScoped<CollectionGroupDetailService>();
        services.AddScoped<CollectionSystemViewService>();
        services.AddScoped<CollectionContentGroupService>();
        services.AddScoped<CollectionFieldValueService>();
        services.AddScoped<CollectionPersonalMediaService>();
        services.AddScoped<CollectionPackPlanner>();
        services.AddScoped<CollectionPackService>();
        services.AddScoped<IPackFileImporter>(sp => sp.GetRequiredService<CollectionPackService>());
        return services;
    }
}
