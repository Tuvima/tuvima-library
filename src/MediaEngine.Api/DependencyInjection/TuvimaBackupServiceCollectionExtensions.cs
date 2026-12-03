using MediaEngine.Api.Security;
using MediaEngine.Api.Services;
using MediaEngine.Api.Services.Backups;
using MediaEngine.Application.Backups;
using MediaEngine.Application.DependencyInjection;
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

        services.AddTuvimaBackupAreaServices();

        services.AddSingleton<BackupSettingsAccessor>();
        services.AddSingleton<IBackupDestination, LocalFolderBackupDestination>();
        services.AddSingleton<IBackupHttp, BackupHttp>();

        // Tuvima Cloud destination (CB-WP2): the logic and the plan proof are registered with the backup area services above. The store below is a
        // STAND-IN chosen by config/tuvima_cloud_backup.json (store "none" means "can't be reached right now"); the server key is read from the Tuvima ID key store.
        services.AddSingleton<ITuvimaCloudBackupStore>(sp => new ConfiguredTuvimaCloudBackupStore(
            sp.GetRequiredService<TuvimaCloudBackupConfigurationProvider>(),
            sp.GetRequiredService<ITuvimaPlanFeatures>(),
            () => sp.GetRequiredService<DatabaseBackupService>().BackupDirectory));
        services.AddSingleton<ICloudBackupServerKeySource, TuvimaIdCloudBackupServerKeySource>();
        services.AddSingleton<IBackupDestination, TuvimaCloudBackupDestination>();
        services.AddSingleton<TuvimaCloudBackupManager>();
        services.AddSingleton<ConfiguredBackupDestinations>();
        services.AddSingleton<BackupOrchestrator>();
        services.AddSingleton<BackupSettingsManager>();
        services.AddSingleton<BackupScheduleWorker>();
        services.AddSingleton<IScheduledTaskDescriptorSource>(sp => sp.GetRequiredService<BackupScheduleWorker>());
        services.AddHostedService(sp => sp.GetRequiredService<BackupScheduleWorker>());
        return services;
    }
}
