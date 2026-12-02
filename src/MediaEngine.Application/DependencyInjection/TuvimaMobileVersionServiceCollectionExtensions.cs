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

        // One speed measurement per computer (spec D1): the runner measures and answers "is this computer measured", and the watcher measures
        // again when the encoder or hardware changes. No automatic conversion starts without a measurement.
        services.AddSingleton<ConversionSpeedMeasurementRunner>();
        services.AddSingleton<IMobileVersionMeasurementRunner>(sp => sp.GetRequiredService<ConversionSpeedMeasurementRunner>());
        services.AddSingleton<IMeasurementReadiness>(sp => sp.GetRequiredService<ConversionSpeedMeasurementRunner>());
        services.AddHostedService<ConversionSpeedMeasurementWatcher>();
        services.AddSingleton<MobileVersionStatusService>();
        return services;
    }
}
