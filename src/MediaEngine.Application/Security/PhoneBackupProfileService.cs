using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Identity;
using MediaEngine.Identity.Contracts;

namespace MediaEngine.Application.Security;

public enum BackupProfileOutcome
{
    Changed,
    DeviceNotFound,
    ProfileNotFound,
    Forbidden,
}

/// <summary>The person an upload is stored for, or null when a phone has no backup person chosen yet.</summary>
public sealed record BackupTarget(Guid? ProfileId);

/// <summary>
/// Chooses which person a paired phone backs its photos up to. A phone can browse as anyone in the household, so
/// photos always go to this one person and never to whoever the phone happens to be browsing as.
/// </summary>
public sealed class PhoneBackupProfileService(
    IClientAuthorizationRepository devices,
    IAccountRepository accounts,
    IProfileRepository profiles,
    IAccountAccessDecisionService decisions,
    IAuthorizationAuditWriter audit,
    TimeProvider clock)
{
    // Serialize destination changes with filing on the single Engine. Fixed stripes bound memory.
    private static readonly SemaphoreSlim[] Gates = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    internal static SemaphoreSlim Gate(Guid deviceId) => Gates[(int)((uint)deviceId.GetHashCode() % Gates.Length)];

    public const string AuditEvent = "device.backup_profile_changed";
    public const string ChooseBackupProfileCode = "choose_backup_profile";

    /// <summary>
    /// Whose personal space an upload lands in. A browser upload belongs to the person signed in. A paired phone's
    /// upload belongs to the person chosen for that phone, whoever it is browsing as; with no choice there is no target.
    /// </summary>
    public async Task<BackupTarget> ResolveUploadTargetAsync(RequestAuthority authority, Guid browsingProfileId, CancellationToken ct = default, long? revision = null)
    {
        // Dashboard sessions also carry a device id that the browser supplies, so only a paired app's own token counts.
        if (!IsPairedApp(authority))
        {
            return new BackupTarget(browsingProfileId);
        }

        var device = await devices.GetDeviceAsync(authority.DeviceId!.Value, ct).ConfigureAwait(false);
        if (device is { IsActive: true, BackupProfileId: { } backupProfileId } && device.AccountId == authority.AccountId &&
            (revision is null || (device.BackupConfirmed && device.BackupRevision == revision)) &&
            await InHouseholdAsync(device.AccountId, backupProfileId, ct).ConfigureAwait(false))
        {
            return new BackupTarget(backupProfileId);
        }

        return new BackupTarget(null);
    }

    /// <summary>A paired app's own bearer token, as opposed to a signed-in browser.</summary>
    internal static bool IsPairedApp(RequestAuthority authority) =>
        authority.PrincipalKind == PrincipalKind.DelegatedUserClient && authority.DeviceId is not null && authority.AccountId is not null;

    /// <summary>A server administrator, or the household administrator of the phone's household, sets or clears it without a PIN.</summary>
    public async Task<BackupProfileOutcome> SetByAdministratorAsync(
        RequestAuthority actor, Guid deviceId, Guid? profileId, CancellationToken ct = default)
    {
        var device = await devices.GetDeviceAsync(deviceId, ct).ConfigureAwait(false);
        var account = device is null ? null : await accounts.GetByIdAsync(device.AccountId, ct).ConfigureAwait(false);
        var owner = account is null ? null : await profiles.GetByIdAsync(account.ProfileId, ct).ConfigureAwait(false);
        await RequireAuthorityAsync(actor, owner?.HouseholdId, ct).ConfigureAwait(false);
        if (device is null || !device.IsActive)
        {
            return BackupProfileOutcome.DeviceNotFound;
        }

        if (profileId is { } target && !await InHouseholdAsync(device.AccountId, target, ct).ConfigureAwait(false))
        {
            return BackupProfileOutcome.ProfileNotFound;
        }

        var gate = Gate(device.Id);
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await ApplyAsync(actor, device.Id, profileId, ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<BackupProfileOutcome> ApplyAsync(RequestAuthority actor, Guid deviceId, Guid? profileId, CancellationToken ct)
    {
        if (!await devices.SetBackupProfileAsync(deviceId, profileId, ct).ConfigureAwait(false))
        {
            return BackupProfileOutcome.DeviceNotFound;
        }

        await audit.WriteAsync(new AuthorizationAuditEvent(
            AuditEvent,
            clock.GetUtcNow(),
            actor.AccountId,
            actor.ActiveProfileId,
            actor.ApplicationId,
            "device",
            deviceId.ToString("D"),
            new Dictionary<string, string?> { ["changed"] = "true" }), ct).ConfigureAwait(false);
        return BackupProfileOutcome.Changed;
    }

    private async Task<bool> InHouseholdAsync(Guid deviceAccountId, Guid profileId, CancellationToken ct)
    {
        var account = await accounts.GetByIdAsync(deviceAccountId, ct).ConfigureAwait(false);
        var owner = account is null ? null : await profiles.GetByIdAsync(account.ProfileId, ct).ConfigureAwait(false);
        var profile = await profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false);
        return owner?.HouseholdId is { } household && profile?.HouseholdId == household;
    }

    /// <summary>Same rule as other household actions: a server administrator, or a household administrator inside their own household. Throws otherwise.</summary>
    private async Task RequireAuthorityAsync(RequestAuthority actor, Guid? householdId, CancellationToken ct)
    {
        if ((await decisions.EvaluateAdministratorAsync(actor, true, ct).ConfigureAwait(false)).IsAllowed)
        {
            return;
        }

        if (!actor.IsEffectiveAdministrator && householdId is { } household && actor.ActiveProfileHouseholdId == household &&
            (await decisions.EvaluateHouseholdAdministratorAsync(actor, true, ct).ConfigureAwait(false)).IsAllowed)
        {
            return;
        }

        throw new UnauthorizedAccessException("Unlocked administrator authority is required.");
    }
}
