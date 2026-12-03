using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Backups;
using MediaEngine.Application.ScheduledTasks;
using MediaEngine.Storage.Backup;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Api.DependencyInjection;

public static class TuvimaBackupServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaBackupDestinations(this IServiceCollection services)
    {
        // What a backup keeps of the data store, and the codec that makes the two-step secret readable on any computer.
        services.AddSingleton<IBackupPortableValueCodec, DataProtectionBackupPortableValueCodec>();
        services.AddSingleton<PersonalStateBackupRepository>();

        // Restore: settings go back at once, and a person's own state waits for its title and is put back as the title arrives.
        services.AddSingleton<BackupRestoreRepository>();
        services.AddSingleton<WaitingPersonalStateRepository>();

        // The structural fixes a restore brought in, found by file fingerprint when a file is identified (spec backup-and-restore D21, D22).
        services.AddSingleton<IKeptFixRepository, KeptFixRepository>();
        services.AddHostedService<WaitingStateReattachHostedService>();

        // Tuvima Cloud backups are sealed with the owner's passphrase on this computer before they leave (the one exception to D15).
        services.AddSingleton<ICloudBackupSealer, CloudBackupSealer>();

        services.AddSingleton<BackupSettingsAccessor>();
        services.AddSingleton<IBackupDestination, LocalFolderBackupDestination>();
        services.AddSingleton<IBackupHttp, BackupHttp>();
        services.AddSingleton<ConfiguredBackupDestinations>();
        services.AddSingleton<BackupOrchestrator>();
        services.AddSingleton<BackupSettingsManager>();
        services.AddSingleton<BackupScheduleWorker>();
        services.AddSingleton<IScheduledTaskDescriptorSource>(sp => sp.GetRequiredService<BackupScheduleWorker>());
        services.AddHostedService(sp => sp.GetRequiredService<BackupScheduleWorker>());
        return services;
    }
}
