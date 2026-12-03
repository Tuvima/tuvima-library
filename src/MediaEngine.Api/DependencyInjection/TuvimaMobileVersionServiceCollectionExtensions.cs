using MediaEngine.Application.DependencyInjection;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Api.DependencyInjection;

/// <summary>Automatic mobile versions of films (spec mobile-versions-of-films): the services live in the Application project; this adds the data store reads.</summary>
public static class TuvimaMobileVersionServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaMobileVersions(this IServiceCollection services)
    {
        services.AddSingleton<MediaVersionRepository>();
        services.AddSingleton<ConversionSpeedMeasurementRepository>();

        services.AddTuvimaMobileVersionServices();
        return services;
    }
}
