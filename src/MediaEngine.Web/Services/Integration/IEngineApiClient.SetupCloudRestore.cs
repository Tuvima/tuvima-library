using MediaEngine.Contracts.Setup;

namespace MediaEngine.Web.Services.Integration;

public partial interface IEngineApiClient
{
    /// <summary>POST /setup/v1/restore/cloud/sign-in: starts signing in with Tuvima ID to restore from Tuvima Cloud. Null when Tuvima Cloud could not be reached.</summary>
    Task<SetupCloudSignInDto?> BeginSetupCloudSignInAsync(string setupSession, CancellationToken ct = default);

    /// <summary>GET /setup/v1/restore/cloud/sign-in/{id}: one check of that sign-in. Null when the Engine could not be asked.</summary>
    Task<SetupCloudSignInStatusDto?> CheckSetupCloudSignInAsync(string signInId, string setupSession, CancellationToken ct = default);

    /// <summary>GET /setup/v1/restore/cloud/{id}/backups: the signed-in account's backups (date and size only). Null when the Engine could not be asked.</summary>
    Task<SetupCloudBackupListDto?> ListSetupCloudBackupsAsync(string signInId, string setupSession, CancellationToken ct = default);

    /// <summary>POST /setup/v1/restore/cloud/{id}/open: opens one backup with its passphrase (the passphrase travels in the body only). Null when the Engine could not be asked.</summary>
    Task<SetupCloudOpenResultDto?> OpenSetupCloudBackupAsync(string signInId, string backupName, string passphrase, string setupSession, CancellationToken ct = default);
}
