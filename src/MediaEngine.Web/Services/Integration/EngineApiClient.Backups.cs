using MediaEngine.Contracts.Settings;
using MediaEngine.Contracts.System;

namespace MediaEngine.Web.Services.Integration;

public sealed partial class EngineApiClient
{
    public async Task<IReadOnlyList<BackupArchiveDto>> GetBackupsAsync(CancellationToken ct = default)
    {
        try
        {
            return await GetAsync<List<BackupArchiveDto>>(
                "GET /system/backups", "/system/backups", static () => [], ct: ct);
        }
        catch (OperationCanceledException) { return []; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /system/backups failed");
            return [];
        }
    }

    // Null means the Engine could not be asked (unreachable, refused or failed); the failure is already recorded
    // and logged by GetAsync. A brand-new install answers step 0, which is a real answer and not null.
    public Task<DataStoreVersionDto?> GetDataStoreVersionAsync(CancellationToken ct = default) =>
        GetAsync<DataStoreVersionDto>("GET /system/data-store-version", "/system/data-store-version", ct: ct);

    public Task<SystemResourcesDto?> GetSystemResourcesAsync(CancellationToken ct = default) =>
        GetAsync<SystemResourcesDto>("GET /system/resources", "/system/resources", ct: ct);

    public Task<BackupArchiveDto?> CreateBackupAsync(string? keysPin = null, CancellationToken ct = default) =>
        PostAsync<CreateBackupRequest, BackupArchiveDto>(
            "POST /system/backups", "/system/backups", new CreateBackupRequest(keysPin), ct: ct);

    public async Task<byte[]?> DownloadBackupAsync(string fileName, CancellationToken ct = default)
    {
        try
        {
            var encoded = Uri.EscapeDataString(fileName);
            return await _http.GetByteArrayAsync($"/system/backups/{encoded}", ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /system/backups/{FileName} failed", fileName);
            return null;
        }
    }

    public Task<ScheduleRestoreResultDto?> ScheduleRestoreAsync(string fileName, string? keysPin = null, IReadOnlyList<RestoreFolderMoveDto>? folderMoves = null, CancellationToken ct = default) =>
        PostAsync<ScheduleRestoreRequest, ScheduleRestoreResultDto>(
            "POST /system/backups/restore",
            "/system/backups/restore",
            new ScheduleRestoreRequest(fileName, keysPin, folderMoves),
            ct: ct);

    public Task<IReadOnlyList<RestoreFolderDto>?> GetRestoreMissingFoldersAsync(string fileName, CancellationToken ct = default) =>
        PostAsync<ScheduleRestoreRequest, IReadOnlyList<RestoreFolderDto>>(
            "POST /system/backups/restore/folders",
            "/system/backups/restore/folders",
            new ScheduleRestoreRequest(fileName),
            ct: ct);

    public async Task<RestoreValidationResultDto?> ValidateRestoreAsync(string fileName, CancellationToken ct = default)
    {
        const string endpoint = "POST /system/backups/validate";
        try
        {
            using var response = await _http.PostAsJsonAsync("/system/backups/validate", new ScheduleRestoreRequest(fileName), ct);
            if (response.IsSuccessStatusCode)
            {
                ClearFailure(endpoint);
                return await response.Content.ReadFromJsonAsync<RestoreValidationResultDto>(cancellationToken: ct);
            }

            // A file the Engine refuses comes back as one plain sentence; it is shown as it is.
            var sentence = await ReadProblemDetailAsync(response, ct);
            if (response.StatusCode == System.Net.HttpStatusCode.BadRequest && !string.IsNullOrWhiteSpace(sentence))
            {
                return new RestoreValidationResultDto(false, fileName, DateTimeOffset.UtcNow, sentence);
            }

            await RecordHttpFailureAsync(endpoint, response, ct);
            return null;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            RecordExceptionFailure(endpoint, ex);
            return null;
        }
    }

    public Task<BackupStateDto?> GetBackupStateAsync(CancellationToken ct = default) =>
        GetAsync<BackupStateDto>("GET /system/backups/state", "/system/backups/state", ct: ct);

    public Task<BackupStateDto?> SetBackupWaitingPeriodAsync(int days, CancellationToken ct = default) =>
        PutAsync<UpdateWaitingPeriodRequest, BackupStateDto>(
            "PUT /system/backups/waiting-period",
            "/system/backups/waiting-period",
            new UpdateWaitingPeriodRequest(days),
            ct: ct);
}
