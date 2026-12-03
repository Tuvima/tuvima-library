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
        services.AddSingleton<BackupScheduleWorker>();
        services.AddSingleton<IScheduledTaskDescriptorSource>(sp => sp.GetRequiredService<BackupScheduleWorker>());
        return services;
    }
}
