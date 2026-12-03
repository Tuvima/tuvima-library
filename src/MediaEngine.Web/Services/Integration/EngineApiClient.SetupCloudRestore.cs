using System.Net.Http.Json;
using MediaEngine.Contracts.Setup;

namespace MediaEngine.Web.Services.Integration;

public sealed partial class EngineApiClient
{
    public Task<SetupCloudSignInDto?> BeginSetupCloudSignInAsync(string setupSession, CancellationToken ct = default) =>
        SetupSendAsync<SetupCloudSignInDto>(HttpMethod.Post, "/setup/v1/restore/cloud/sign-in", JsonContent.Create(new { }), setupSession, ct);

    public Task<SetupCloudSignInStatusDto?> CheckSetupCloudSignInAsync(string signInId, string setupSession, CancellationToken ct = default) =>
        SetupSendAsync<SetupCloudSignInStatusDto>(HttpMethod.Get, $"/setup/v1/restore/cloud/sign-in/{Uri.EscapeDataString(signInId)}", null, setupSession, ct);

    public Task<SetupCloudBackupListDto?> ListSetupCloudBackupsAsync(string signInId, string setupSession, CancellationToken ct = default) =>
        SetupSendAsync<SetupCloudBackupListDto>(HttpMethod.Get, $"/setup/v1/restore/cloud/{Uri.EscapeDataString(signInId)}/backups", null, setupSession, ct);

    public Task<SetupCloudOpenResultDto?> OpenSetupCloudBackupAsync(string signInId, string backupName, string passphrase, string setupSession, CancellationToken ct = default) =>
        SetupSendAsync<SetupCloudOpenResultDto>(
            HttpMethod.Post,
            $"/setup/v1/restore/cloud/{Uri.EscapeDataString(signInId)}/open",
            JsonContent.Create(new SetupCloudOpenRequest { Name = backupName, Passphrase = passphrase }),
            setupSession,
            ct);
}
