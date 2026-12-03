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
        return services;
    }
}
