using MediaEngine.Api.Security;
using MediaEngine.Application.Backups;
using MediaEngine.Application.DependencyInjection;
using MediaEngine.Application.ScheduledTasks;
using MediaEngine.Ingestion.Pipeline;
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
        services.AddSingleton<KeptFixApplier>();
        services.AddHostedService<KeptFixRetryService>();
        services.AddHostedService<WaitingStateReattachHostedService>();

        services.AddTuvimaBackupsArea();
        services.AddHostedService(sp => sp.GetRequiredService<BackupScheduleWorker>());
        return services;
    }
}
