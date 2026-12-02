using MediaEngine.Application.Artwork;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaArtworkAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaArtworkArea(this IServiceCollection services)
    {
        services.AddSingleton<ArtworkAssetService>();
        services.AddSingleton<ArtworkRenditionQueue>();
        services.AddSingleton<IArtworkRenditionService, ArtworkRenditionService>();
        return services;
    }
}
