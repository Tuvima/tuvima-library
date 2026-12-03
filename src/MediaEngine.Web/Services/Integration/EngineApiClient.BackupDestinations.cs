using MediaEngine.Contracts.Backups;
using MediaEngine.Contracts.System;

namespace MediaEngine.Web.Services.Integration;

public sealed partial class EngineApiClient
{
    public Task<BackupSettingsResponse?> GetBackupSettingsAsync(CancellationToken ct = default) =>
        GetAsync<BackupSettingsResponse>("GET /backup/settings", "/backup/settings", ct: ct);

    public Task<BackupSettingsResponse?> UpdateBackupSettingsAsync(UpdateBackupSettingsRequest request, CancellationToken ct = default) =>
        PutAsync<UpdateBackupSettingsRequest, BackupSettingsResponse>("PUT /backup/settings", "/backup/settings", request, ct: ct);

    public Task<BackupSettingsResponse?> SaveBackupDestinationAsync(SaveBackupDestinationRequest request, CancellationToken ct = default) =>
        PostAsync<SaveBackupDestinationRequest, BackupSettingsResponse>("POST /backup/destinations", "/backup/destinations", request, ct: ct);

    public Task<bool> RemoveBackupDestinationAsync(string destinationId, CancellationToken ct = default) =>
        DeleteAsync("DELETE /backup/destinations/{id}", $"/backup/destinations/{Uri.EscapeDataString(destinationId)}", ct: ct);

    public Task<BackupRunResponse?> RunBackupNowAsync(CancellationToken ct = default) =>
        PostAsync<object, BackupRunResponse>("POST /backup/run", "/backup/run", new { }, ct: ct);

    public Task<BackupDestinationTestResponse?> TestBackupDestinationAsync(string destinationId, CancellationToken ct = default) =>
        PostAsync<object, BackupDestinationTestResponse>("POST /backup/destinations/{id}/test", $"/backup/destinations/{Uri.EscapeDataString(destinationId)}/test", new { }, ct: ct);

    public Task<DestinationBackupsResponse?> GetDestinationBackupsAsync(string destinationId, CancellationToken ct = default) =>
        GetAsync<DestinationBackupsResponse>("GET /backup/destinations/{id}/backups", $"/backup/destinations/{Uri.EscapeDataString(destinationId)}/backups", ct: ct);

    public Task<ScheduleRestoreResultDto?> RestoreFromDestinationAsync(RestoreFromDestinationRequest request, CancellationToken ct = default) =>
        PostAsync<RestoreFromDestinationRequest, ScheduleRestoreResultDto>("POST /backup/restore-from-destination", "/backup/restore-from-destination", request, ct: ct);

    public Task<TuvimaCloudBackupStatusResponse?> GetTuvimaCloudBackupAsync(CancellationToken ct = default) =>
        GetAsync<TuvimaCloudBackupStatusResponse>("GET /backup/cloud", "/backup/cloud", ct: ct);

    public Task<TuvimaCloudBackupStatusResponse?> SetTuvimaCloudBackupEnabledAsync(bool enabled, CancellationToken ct = default) =>
        PutAsync<SetTuvimaCloudBackupEnabledRequest, TuvimaCloudBackupStatusResponse>("PUT /backup/cloud/enabled", "/backup/cloud/enabled", new SetTuvimaCloudBackupEnabledRequest { Enabled = enabled }, ct: ct);

    public Task<TuvimaCloudBackupStatusResponse?> SetTuvimaCloudBackupPassphraseAsync(SetTuvimaCloudPassphraseRequest request, CancellationToken ct = default) =>
        PutAsync<SetTuvimaCloudPassphraseRequest, TuvimaCloudBackupStatusResponse>("PUT /backup/cloud/passphrase", "/backup/cloud/passphrase", request, ct: ct);

    public Task<TuvimaCloudPassphraseStrengthResponse?> CheckTuvimaCloudBackupPassphraseAsync(string passphrase, CancellationToken ct = default) =>
        PostAsync<TuvimaCloudPassphraseStrengthRequest, TuvimaCloudPassphraseStrengthResponse>("POST /backup/cloud/passphrase-strength", "/backup/cloud/passphrase-strength", new TuvimaCloudPassphraseStrengthRequest { Passphrase = passphrase }, ct: ct);

    public Task<BackupRunResponse?> RunTuvimaCloudBackupNowAsync(CancellationToken ct = default) =>
        PostAsync<object, BackupRunResponse>("POST /backup/cloud/run", "/backup/cloud/run", new { }, ct: ct);
}
