using MediaEngine.Api.Security;
using MediaEngine.Api.Services;
using MediaEngine.Api.Services.Backups;
using MediaEngine.Api.Services.ScheduledTasks;
using MediaEngine.Storage.Backup;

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
        services.AddHostedService<WaitingStateReattachHostedService>();

        // Tuvima Cloud backups are sealed with the owner's passphrase on this computer before they leave (the one exception to D15).
        services.AddSingleton<ICloudBackupSealer, CloudBackupSealer>();

        services.AddSingleton<BackupSettingsAccessor>();
        services.AddSingleton<IBackupDestination, LocalFolderBackupDestination>();
        services.AddSingleton<IBackupHttp, BackupHttp>();

        // Tuvima Cloud destination (CB-WP2): opt-in, sealed on this computer, weekly. Tuvima ID's storage service and the plan proof are not built yet, so
        // the store and plan features below are STAND-INS chosen by config/tuvima_cloud_backup.json (store "none" means "can't be reached right now").
        services.AddSingleton<TuvimaCloudBackupConfigurationProvider>();
        services.AddSingleton<CloudBackupKeyStore>();
        services.AddSingleton<ITuvimaPlanFeatures, StandInTuvimaPlanFeatures>();
        services.AddSingleton<ITuvimaCloudBackupStore, ConfiguredTuvimaCloudBackupStore>();
        services.AddSingleton<ICloudBackupServerKeySource, NoServerKeyYet>();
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
