using MediaEngine.Application.Metadata;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaMetadataAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaMetadataArea(this IServiceCollection services)
    {
        services.AddSingleton<ArtworkScopeService>();
        // The metadata connection point's actions (health pass WP19): each one is a service the endpoint calls, scoped like the request.
        services.AddScoped<MetadataClaimLockService>();
        services.AddScoped<MetadataHydrationService>();
        services.AddScoped<MetadataProviderSearchService>();
        services.AddScoped<MetadataCanonicalReadService>();
        services.AddScoped<WikidataAliasService>();
        services.AddScoped<EditorContextService>();
        services.AddScoped<ArtworkEditorService>();
        services.AddScoped<ArtworkUploadService>();
        services.AddScoped<ArtworkVariantService>();
        services.AddScoped<ProviderArtworkRefreshService>();
        return services;
    }
}
