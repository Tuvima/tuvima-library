using MediaEngine.Api.Security;
using MediaEngine.Application.Backups;
using MediaEngine.Application.DependencyInjection;
using MediaEngine.Application.ScheduledTasks;
using MediaEngine.Application.TuvimaId;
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
        services.AddSingleton<ICloudBackupServerKeySource, TuvimaIdCloudBackupServerKeySource>();

        // A restore from Tuvima Cloud brings the server's key back; it is replaced at once so the old computer's key stops working (CB-WP4).
        services.AddSingleton<ICloudRestoredServerKey, TuvimaIdRestoredServerKey>();
        services.AddSingleton<CloudRestoredServerKeyRotationWorker>();
        services.AddHostedService(sp => sp.GetRequiredService<CloudRestoredServerKeyRotationWorker>());
        services.AddHostedService(sp => sp.GetRequiredService<BackupScheduleWorker>());
        return services;
    }
}

/// <summary>
/// Lets the restore put the server's Tuvima ID key (from a restored Tuvima Cloud backup) in place and have it rotated, through the sign-in area's own
/// key store and rotation. It lives in the shell so the backup area does not lean on the sign-in area.
/// </summary>
internal sealed class TuvimaIdRestoredServerKey(TuvimaIdRestoredKeyRotation rotation) : ICloudRestoredServerKey
{
    private static readonly TimeSpan RetryEvery = TimeSpan.FromMinutes(5);

    // Start-up only: the restore is imported before anything is served, on the one thread that is building the Engine.
    public void InstallRestoredKey(byte[] privateKeyPkcs8) => rotation.InstallAsync(privateKeyPkcs8).GetAwaiter().GetResult();

    public async Task<TimeSpan?> RotatePendingAsync(CancellationToken ct) =>
        await rotation.RotatePendingAsync(ct).ConfigureAwait(false) == RestoredKeyRotationResult.WillRetry ? RetryEvery : null;
}

/// <summary>
/// Gives the cloud backup the server's Tuvima ID private key to seal in with everything else (D5). It only reads: when no key has been made there is
/// nothing to carry, and a backup never makes one. It lives in the shell so the backup area does not lean on the sign-in area.
/// </summary>
internal sealed class TuvimaIdCloudBackupServerKeySource(ITuvimaIdServerKeys keys) : ICloudBackupServerKeySource
{
    public async Task<byte[]?> GetPrivateKeyAsync(CancellationToken ct)
    {
        using var key = await keys.LoadAsync(ct).ConfigureAwait(false);
        return key?.ExportPkcs8PrivateKey();
    }
}
