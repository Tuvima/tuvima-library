using MediaEngine.Application.Faces;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaFacesAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaFacesArea(this IServiceCollection services)
    {
        services.AddSingleton<IFaceEngine, OnnxFaceEngine>();
        services.AddSingleton<FaceScanService>();
        services.AddSingleton<ViewPeopleService>();
        return services;
    }

    /// <summary>The two face models' provider, registered where the Tools module registers the downloads it fetches.</summary>
    public static IServiceCollection AddTuvimaFaceModels(this IServiceCollection services)
    {
        services.AddSingleton<FaceModelProvider>();
        return services;
    }
}
