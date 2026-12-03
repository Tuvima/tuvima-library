using MediaEngine.Application.Backups;
using MediaEngine.Application.ScheduledTasks;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Services;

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

        // Tuvima Cloud backup (CB-WP2): opt-in and sealed on this computer. Tuvima ID's storage service and the plan proof are not built yet, so the store
        // and plan features below are STAND-INS chosen by config/tuvima_cloud_backup.json (store "none" means "can't be reached right now"). The shell
        // registers the server key source (it reads the Tuvima ID key store).
        services.AddSingleton<TuvimaCloudBackupConfigurationProvider>();
        services.AddSingleton<CloudBackupKeyService>();
        services.AddSingleton<ITuvimaPlanFeatures, StandInTuvimaPlanFeatures>();
        services.AddSingleton<ITuvimaCloudBackupStore>(sp => new ConfiguredTuvimaCloudBackupStorage(
            sp.GetRequiredService<TuvimaCloudBackupConfigurationProvider>(),
            sp.GetRequiredService<ITuvimaPlanFeatures>(),
            () => Path.Combine(sp.GetRequiredService<TuvimaDataPaths>().Root, TuvimaCloudBackupService.StandInFolderName)));
        services.AddSingleton<TuvimaCloudBackupService>();

        // Restore from Tuvima Cloud at setup (CB-WP3). The fresh-install sign-in is a STAND-IN until the real one exists (config "restore_sign_in").
        services.AddSingleton<ITuvimaCloudRestoreSignIn, StandInTuvimaCloudRestoreSignIn>();
        services.AddSingleton(sp => new CloudRestoreAttemptThrottle(
            sp.GetRequiredService<TuvimaCloudBackupConfigurationProvider>(),
            () => sp.GetRequiredService<IConfigurationLoader>().ConfigDirectoryPath,
            sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<TuvimaCloudRestoreService>();
        services.AddSingleton<IBackupDestination, TuvimaCloudBackupDestination>();
        services.AddSingleton<TuvimaCloudBackupManager>();
        services.AddSingleton<BackupScheduleWorker>();
        services.AddSingleton<IScheduledTaskDescriptorSource>(sp => sp.GetRequiredService<BackupScheduleWorker>());
        return services;
    }
}
