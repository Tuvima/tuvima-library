using MediaEngine.Application.Backups;
using MediaEngine.Application.ScheduledTasks;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaBackupsAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaBackupsArea(this IServiceCollection services)
    {
        services.AddSingleton<BackupSettingsAccessor>();
        services.AddSingleton<IBackupDestination, LocalFolderBackupDestination>();
        services.AddSingleton<IBackupHttp, BackupHttp>();
        services.AddSingleton<ConfiguredBackupDestinations>();
        services.AddSingleton<BackupOrchestrator>();
        services.AddSingleton<BackupSettingsManager>();
        // Tuvima Cloud backups are sealed with the owner's passphrase on this computer before they leave (the one exception to D15).
        services.AddSingleton<ICloudBackupSealer, CloudBackupSealer>();
        services.AddSingleton<BackupScheduleWorker>();
        services.AddSingleton<IScheduledTaskDescriptorSource>(sp => sp.GetRequiredService<BackupScheduleWorker>());
        return services;
    }
}
