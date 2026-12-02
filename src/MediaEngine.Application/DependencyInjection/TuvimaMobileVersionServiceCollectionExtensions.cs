using MediaEngine.Application.Playback.MobileVersions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MediaEngine.Application.DependencyInjection;

/// <summary>
/// Automatic mobile versions of films (spec mobile-versions-of-films): the settings kept in <c>config/mobile-versions.json</c> and the service
/// behind the Engine connection points. The host registers the data store repositories.
/// </summary>
public static class TuvimaMobileVersionServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaMobileVersionServices(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IMobileVersionSettingsStore, MobileVersionSettingsService>();

        // Until the measurement is wired (a later packet) nothing measures, so no automatic conversion starts. The real runner replaces this line.
        services.TryAddSingleton<IMobileVersionMeasurementRunner, NotYetMeasuredMeasurementRunner>();
        services.AddSingleton<MobileVersionStatusService>();
        return services;
    }
}
