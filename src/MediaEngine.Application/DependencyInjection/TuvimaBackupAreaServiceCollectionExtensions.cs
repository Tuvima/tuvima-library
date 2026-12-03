using MediaEngine.Application.Backups;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Application.DependencyInjection;

/// <summary>Engine services for backups that hold no web or data store types (spec tuvima-cloud-backup).</summary>
public static class TuvimaBackupAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaBackupAreaServices(this IServiceCollection services)
    {
        // Tuvima Cloud backups are sealed with the owner's passphrase on this computer before they leave (the one exception to D15).
        services.AddSingleton<ICloudBackupSealer, CloudBackupSealer>();

        // Tuvima Cloud backup (CB-WP2): opt-in and sealed on this computer. Tuvima ID's storage service and the plan proof are not built yet, so the plan
        // features below are a STAND-IN chosen by config/tuvima_cloud_backup.json; the shell registers the store (it needs the backup folder) and the server key.
        services.AddSingleton<TuvimaCloudBackupConfigurationProvider>();
        services.AddSingleton<CloudBackupKeyStore>();
        services.AddSingleton<ITuvimaPlanFeatures, StandInTuvimaPlanFeatures>();
        services.AddSingleton<TuvimaCloudBackupService>();
        return services;
    }
}
