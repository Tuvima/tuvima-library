using MediaEngine.Application.Backups;
using MediaEngine.Application.ScheduledTasks;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaBackupsAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaBackupsArea(this IServiceCollection services)
    {
        // Closed until the start-up import of a restored backup ends; the ingestion engine's first scan waits on it (spec D24).
        services.AddSingleton<RestoreImportGate>();
        services.AddSingleton<MediaEngine.Domain.Contracts.IRestoreImportGate>(sp => sp.GetRequiredService<RestoreImportGate>());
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
