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
        services.AddSingleton<BackupScheduleWorker>();
        services.AddSingleton<IScheduledTaskDescriptorSource>(sp => sp.GetRequiredService<BackupScheduleWorker>());
        return services;
    }
}
