using MediaEngine.Application.Playback.MobileVersions;
using MediaEngine.Ingestion.Contracts;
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

        // Making the copies (spec WP3, WP4, WP8): films are queued as they are identified, converted in pieces beside the film in a Managed
        // folder, and a copy that is already beside a film is attached by the scanner's hand-over instead of being made again.
        services.AddSingleton<MobileVersionFolderPolicy>();
        services.AddSingleton<IRunningProcessControl, SystemRunningProcessControl>();
        services.AddSingleton<MobileVersionActivity>();
        services.AddSingleton<IMobileVersionActivity>(sp => sp.GetRequiredService<MobileVersionActivity>());
        services.AddSingleton<IKnownDevicePlayback, KnownDevicePlayback>();
        services.AddSingleton<HighVersionRuleMatcher>();
        services.AddHostedService<MobileVersionQueueingService>();
        services.AddSingleton<MobileVersionConversionService>();
        services.AddHostedService(sp => sp.GetRequiredService<MobileVersionConversionService>());
        services.AddSingleton<IMobileVersionJobControl>(sp => sp.GetRequiredService<MobileVersionConversionService>());

        // Clean-up of unused extra versions (spec WP10, D16): the one reading of storage use is shared with the status page's warning.
        services.AddSingleton<MobileVersionCleanupReader>();
        services.AddHostedService<MobileVersionCleanupService>();
        services.AddSingleton<MobileVersionFileAttacher>();
        services.AddHostedService(sp => sp.GetRequiredService<MobileVersionFileAttacher>());
        services.Replace(ServiceDescriptor.Singleton<IVideoVersionFileObserver>(sp => sp.GetRequiredService<MobileVersionFileAttacher>()));
        services.AddSingleton<MobileVersionStatusService>();

        // Choosing a version while streaming (spec WP11, D17, D18): the step in front of any live conversion. Until the Engine records the keyframes
        // of originals, an original is never a step of a multi-version stream.
        services.AddSingleton<IOriginalKeyframeAlignment, UnknownOriginalKeyframeAlignment>();
        services.AddSingleton<FilmVersionPlayback>();
        return services;
    }
}
