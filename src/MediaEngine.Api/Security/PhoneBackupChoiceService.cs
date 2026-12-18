using MediaEngine.Application.LocalAssets;
using MediaEngine.Application.Security;
using MediaEngine.Application.View;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Services;
using MediaEngine.Identity;
using MediaEngine.Identity.Contracts;

namespace MediaEngine.Api.Security;

internal sealed class PhoneBackupChoiceService(
    DeviceProfileSwitchService switcher,
    IClientAuthorizationRepository devices,
    IAccountRepository accounts,
    IProfileRepository profiles,
    IViewProfileRepository policies,
    IProfileAccessRepository access,
    IProfilePinVerifier pins,
    ViewStorageService storage,
    TimeProvider clock)
{
    internal async Task<ViewOutcome<ViewDone>> ReportAsync(RequestAuthority actor, BackupProgressRequest input, CancellationToken ct)
    {
        if (!PhoneBackupProfileService.IsPairedApp(actor) || actor.DeviceId is not Guid id ||
            actor.AccountId is not Guid account || await devices.GetDeviceAsync(id, ct) is not
            { IsActive: true, DeviceClass: "mobile", BackupConfirmed: true } device ||
            device.AccountId != account || device.ApplicationId != actor.ApplicationId || device.ProfileId != actor.ActiveProfileId ||
            device.BackupProfileId != input.ProfileId || device.BackupRevision != input.Revision ||
            !ClientAuthorizationService.SplitScopes(device.Scopes).Contains(ClientApiScopes.ViewUpload) ||
            await accounts.GetActiveProfileAccessAsync(account, input.ProfileId, ct) is null ||
            !(await access.GetAreasAsync(input.ProfileId, ct)).Contains(AccountFeatureId.View) ||
            !(await policies.GetPolicyAsync(input.ProfileId, ct)).ViewEnabled)
        {
            return ViewOutcome.Forbid();
        }

        if (input.State is not ("running" or "idle" or "paused" or "offline" or "wifi" or "power" or "permission" or "storage" or "retry") ||
            input.Verified < 0 || input.Pending < 0 || input.Failed < 0 || input.Skipped < 0 ||
            (long)input.Verified + input.Pending + input.Failed + input.Skipped > int.MaxValue)
        {
            return ViewOutcome.BadRequest("Provide valid backup counts and a supported queue state.");
        }

        var report = new MediaEngine.Domain.Entities.BackupQueueReport(input.Verified, input.Pending, input.Failed,
            input.Skipped, input.State, clock.GetUtcNow());
        return await devices.ReportBackupQueueAsync(id, account, input.ProfileId, input.Revision, report, ct)
            ? ViewOutcome.NoContent()
            : ViewOutcome.Forbid();
    }

    internal async Task<ViewOutcome<BackupChoiceDto>> ResolveAsync(RequestAuthority actor, BackupChoiceRequest? change, CancellationToken ct)
    {
        if (!PhoneBackupProfileService.IsPairedApp(actor) || actor.DeviceId is not Guid id || actor.AccountId is not Guid accountId)
        {
            return ViewOutcome.Forbid();
        }

        var allowed = await switcher.ListAsync(actor, ct);
        if (allowed.Profiles is not { } list)
        {
            return allowed.Failure == DeviceProfileSwitchOutcome.RateLimited
                ? ViewOutcome.Problem(429, "Too many requests", "Try again later.")
                : ViewOutcome.Forbid();
        }

        var gate = PhoneBackupProfileService.Gate(id);
        await gate.WaitAsync(ct);
        try
        {
            var device = await devices.GetDeviceAsync(id, ct);
            if (device is not { IsActive: true, DeviceClass: "mobile" } || device.AccountId != accountId ||
                !ClientAuthorizationService.SplitScopes(device.Scopes).Contains(ClientApiScopes.ViewUpload) ||
                device.ApplicationId != actor.ApplicationId || device.ProfileId != actor.ActiveProfileId ||
                await accounts.GetByIdAsync(accountId, ct) is not { } owner ||
                (await profiles.GetByIdAsync(owner.ProfileId, ct))?.HouseholdId is not Guid household)
            {
                return ViewOutcome.Forbid();
            }

            var members = (await profiles.GetAllAsync(ct)).Where(p => p.HouseholdId == household).Select(p => p.Id).ToHashSet();
            var choices = new List<DeviceProfileDto>();
            foreach (var candidate in list.Profiles.Where(p => members.Contains(p.ProfileId)))
            {
                if ((await access.GetAreasAsync(candidate.ProfileId, ct)).Contains(AccountFeatureId.View) &&
                    (await policies.GetPolicyAsync(candidate.ProfileId, ct)).ViewEnabled)
                {
                    choices.Add(candidate);
                }
            }
            var revision = device.BackupRevision;
            var assigned = device.BackupProfileId;
            var confirmed = device.BackupConfirmed;
            if (change is not null)
            {
                if (change.Revision != revision)
                {
                    return ViewOutcome.Conflict("Refresh this phone's backup settings.");
                }

                if (!choices.Any(p => p.ProfileId == change.ProfileId) ||
                    await accounts.GetActiveProfileAccessAsync(accountId, change.ProfileId, ct) is null ||
                    !(await policies.GetPolicyAsync(change.ProfileId, ct)).ViewEnabled)
                {
                    return ViewOutcome.Forbid();
                }

                try
                {
                    await pins.VerifyProfilePinAsync(change.ProfileId, change.Pin, true, ct);
                }
                catch (ProfilePinRequiredException)
                {
                    return ViewOutcome.Forbid();
                }
                catch (ProfilePinLockedException)
                {
                    return ViewOutcome.Problem(429, "Profile locked", "Try again later.");
                }

                if (!storage.CanReceiveTransfer(true))
                {
                    return ViewOutcome.Conflict("Enable mobile backup and writable View storage first.");
                }

                try
                {
                    if (!FreeSpaceCheck.Check([1], storage.GetRootPath()).Fits)
                    {
                        return ViewOutcome.Problem(507, "Storage full", "Free up space on the server before backing up.");
                    }
                }
                catch (InvalidOperationException)
                {
                    return ViewOutcome.Conflict("Check the configured View storage location.");
                }

                var audit = new AuthorizationAuditEvent(PhoneBackupProfileService.AuditEvent, clock.GetUtcNow(), accountId,
                    actor.ActiveProfileId, actor.ApplicationId, "device", id.ToString("D"),
                    new Dictionary<string, string?> { ["confirmed"] = "true" });
                if (!await devices.ConfirmBackupProfileAsync(id, accountId, change.ProfileId, revision, audit, ct))
                {
                    return ViewOutcome.Conflict("Refresh this phone's backup settings.");
                }

                revision++;
                assigned = change.ProfileId;
                confirmed = true;
            }

            Guid? sole = revision == 0 && members.Count == 1 && choices.Count == 1 ? choices[0].ProfileId : null;
            var visible = choices.Any(p => p.ProfileId == assigned);
            return new BackupChoiceDto(id, choices, visible ? assigned : null, sole, revision, visible && confirmed);
        }
        finally
        {
            gate.Release();
        }
    }
}
