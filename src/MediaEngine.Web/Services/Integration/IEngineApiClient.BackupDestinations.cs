using MediaEngine.Contracts.Backups;
using MediaEngine.Contracts.System;

namespace MediaEngine.Web.Services.Integration;

public partial interface IEngineApiClient
{
    /// <summary>GET /backup/settings: the schedule, retention and each destination. Null when the Engine could not be asked.</summary>
    Task<BackupSettingsResponse?> GetBackupSettingsAsync(CancellationToken ct = default);

    /// <summary>PUT /backup/settings: saves schedule, retention or destination choices. Null when it could not be saved.</summary>
    Task<BackupSettingsResponse?> UpdateBackupSettingsAsync(UpdateBackupSettingsRequest request, CancellationToken ct = default);

    /// <summary>POST /backup/destinations: adds (or, with an id, changes) a destination. Null when it was refused.</summary>
    Task<BackupSettingsResponse?> SaveBackupDestinationAsync(SaveBackupDestinationRequest request, CancellationToken ct = default);

    /// <summary>DELETE /backup/destinations/{id}: stops using a destination that was added. False when it could not be removed.</summary>
    Task<bool> RemoveBackupDestinationAsync(string destinationId, CancellationToken ct = default);

    /// <summary>POST /backup/run: backs up now and copies to every switched-on destination.</summary>
    Task<BackupRunResponse?> RunBackupNowAsync(CancellationToken ct = default);

    /// <summary>POST /backup/destinations/{id}/test: checks a destination can be reached and written to.</summary>
    Task<BackupDestinationTestResponse?> TestBackupDestinationAsync(string destinationId, CancellationToken ct = default);

    /// <summary>GET /backup/destinations/{id}/backups: what a destination holds, newest first.</summary>
    Task<DestinationBackupsResponse?> GetDestinationBackupsAsync(string destinationId, CancellationToken ct = default);

    /// <summary>POST /backup/restore-from-destination: fetches a plain backup and stages a restore.</summary>
    Task<ScheduleRestoreResultDto?> RestoreFromDestinationAsync(RestoreFromDestinationRequest request, CancellationToken ct = default);

    /// <summary>GET /backup/cloud: the Tuvima Cloud backup card (on or off, plan, passphrase state, last backup). Null when the Engine could not be asked.</summary>
    Task<TuvimaCloudBackupStatusResponse?> GetTuvimaCloudBackupAsync(CancellationToken ct = default);

    /// <summary>PUT /backup/cloud/enabled: switches Tuvima Cloud backup on or off. When the Engine refuses, <see cref="TuvimaCloudCall{T}.Problem"/> is its plain sentence.</summary>
    Task<TuvimaCloudCall<TuvimaCloudBackupStatusResponse>> SetTuvimaCloudBackupEnabledAsync(bool enabled, CancellationToken ct = default);

    /// <summary>PUT /backup/cloud/passphrase: sets the passphrase that seals Tuvima Cloud backups. When the Engine refuses, <see cref="TuvimaCloudCall{T}.Problem"/> is its plain sentence.</summary>
    Task<TuvimaCloudCall<TuvimaCloudBackupStatusResponse>> SetTuvimaCloudBackupPassphraseAsync(SetTuvimaCloudPassphraseRequest request, CancellationToken ct = default);

    /// <summary>POST /backup/cloud/passphrase-strength: a plain-words hint for a passphrase. Null when the Engine could not be asked.</summary>
    Task<TuvimaCloudPassphraseStrengthResponse?> CheckTuvimaCloudBackupPassphraseAsync(string passphrase, CancellationToken ct = default);

    /// <summary>POST /backup/cloud/run: backs up to Tuvima Cloud only, now. When the Engine will not start it, <see cref="TuvimaCloudCall{T}.Problem"/> is its plain sentence.</summary>
    Task<TuvimaCloudCall<BackupRunResponse>> RunTuvimaCloudBackupNowAsync(CancellationToken ct = default);
}

/// <summary>
/// The answer to a Tuvima Cloud card action: the result, or the Engine's own plain sentence when it refused (for example "Tuvima Cloud backup needs a Trove
/// plan."), so the card can show it instead of a generic failure. Both are null when the Engine could not be reached at all.
/// </summary>
public sealed record TuvimaCloudCall<T>(T? Value, string? Problem)
    where T : class;
