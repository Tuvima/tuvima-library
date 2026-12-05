using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Identity.Contracts;

namespace MediaEngine.Api.Security;

public enum ManagedTuvimaIdLinkRemoveOutcome
{
    Removed,
    NotFound,
    Forbidden,
}

/// <summary>
/// Lets an administrator remove the Tuvima ID a household has linked when another member of the household holds it, so "remove it before linking
/// another" is always something someone can do. A server administrator reaches every household; a household administrator their own, under the
/// same rule as the Devices page's sign-ins (<see cref="ManagedAdministratorScope"/>). Removing it also ends the Tuvima ID sign-ins its holder had open.
/// Only a Tuvima ID link is reachable here: any other outside sign-in belongs to its person alone.
/// </summary>
public sealed class ManagedTuvimaIdLinkService(
    IAccountRepository accounts,
    IProfileRepository profiles,
    IAccountAccessDecisionService decisions,
    IAccountExternalLoginService externalLogins,
    IAuthorizationAuditWriter audit,
    TimeProvider clock)
{
    public async Task<ManagedTuvimaIdLinkRemoveOutcome> RemoveAsync(RequestAuthority actor, Guid loginId, CancellationToken ct = default)
    {
        var scope = await ManagedAdministratorScope.ResolveAsync(decisions, actor, ct).ConfigureAwait(false);
        var login = await externalLogins.GetByIdAsync(loginId, ct).ConfigureAwait(false);
        if (login is null || login.Provider != TuvimaIdSignIn.Provider)
        {
            return ManagedTuvimaIdLinkRemoveOutcome.NotFound;
        }

        var holder = await accounts.GetByIdAsync(login.AccountId, ct).ConfigureAwait(false);
        var profile = holder is null ? null : await profiles.GetByIdAsync(holder.ProfileId, ct).ConfigureAwait(false);
        if (holder is null || !ManagedAdministratorScope.Contains(scope, actor, holder, profile))
        {
            return ManagedTuvimaIdLinkRemoveOutcome.Forbidden;
        }

        if (!await externalLogins.RemoveHouseholdLinkAsync(loginId, ct).ConfigureAwait(false))
        {
            return ManagedTuvimaIdLinkRemoveOutcome.NotFound;
        }

        await audit.WriteAsync(new AuthorizationAuditEvent(
            "account.external_login_unlinked_by_administrator",
            clock.GetUtcNow(),
            actor.AccountId,
            actor.ActiveProfileId,
            actor.ApplicationId,
            "external_login",
            loginId.ToString("D"),
            new Dictionary<string, string?> { ["account_id"] = holder.Id.ToString("D") }), ct).ConfigureAwait(false);
        return ManagedTuvimaIdLinkRemoveOutcome.Removed;
    }
}
