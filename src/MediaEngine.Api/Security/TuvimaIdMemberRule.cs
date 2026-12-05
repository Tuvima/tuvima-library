using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;

namespace MediaEngine.Api.Security;

/// <summary>
/// Who may be an administrator in a session a Tuvima ID opened (self-hosted apps contract 4.5 rule 5, spec sign-in-without-email D5 and the
/// Tuvima reply on household linking, 2026-12-04). A Tuvima ID stands for one person, so it can carry administrator powers only for that person's
/// own profile, the <see cref="AccountExternalLogin.LinkedProfileId"/> recorded when the household was linked. The rest of the household is
/// reached from the profile choice (or a profile switch) inside the same session; those profiles are acted as a normal member: their roles,
/// areas and Kids limits apply, and the administrator powers are withheld, even for an administrator profile that has a PIN (the PIN prompts
/// stay as they are; they decide who may open that profile, not whether a Tuvima ID may hold its administrator powers). To act as an administrator
/// a person signs in locally, with their own password or passkey.
/// </summary>
/// <remarks>
/// Decided, and nothing to build here yet (chat itself is not built; contract "Library side" note, points 5 and 6): a Watch Together chat seat belongs
/// to the profile, not to the linked profile alone. Any profile that can watch the title may join, kids included under the parent-switch rules, each
/// carrying its own name and the household's shared Tuvima ID (contract 14.3). <c>tuvima_profile_name</c> stays the linked profile's own name.
/// </remarks>
public sealed class TuvimaIdMemberRule(IAccountExternalLoginRepository logins, IIdentityRepository identities)
{
    /// <summary>The security stamp of a session a Tuvima ID sign-in opened (<c>external:</c> plus the lower-cased provider).</summary>
    public static readonly string SessionSecurityStamp = "external:" + TuvimaIdSignIn.Provider.ToLowerInvariant();

    /// <summary>True when a session's security stamp says a Tuvima ID sign-in opened it.</summary>
    public static bool IsTuvimaIdSession(string? securityStamp) =>
        string.Equals(securityStamp, SessionSecurityStamp, StringComparison.Ordinal);

    /// <summary>
    /// True when a session a Tuvima ID opened is acting as a profile other than the linked one, so it may not hold administrator powers. A missing
    /// link, or a link with no recorded profile, leaves nobody to hold them, so this is true then too.
    /// </summary>
    public async Task<bool> IsOtherThanLinkedProfileAsync(Guid accountId, Guid profileId, CancellationToken ct = default)
    {
        var link = (await logins.GetByAccountAsync(accountId, ct).ConfigureAwait(false))
            .FirstOrDefault(login => login.Provider == TuvimaIdSignIn.Provider);
        return link?.LinkedProfileId != profileId;
    }

    /// <summary>The profile as a normal member of it: the same roles, areas and limits, without the server or household administrator role.</summary>
    public static ActiveProfileAccess AsMember(ActiveProfileAccess profile) =>
        profile with { IsServerAdministrator = false, IsHouseholdAdministrator = false };

    /// <summary>
    /// The profile the session acts as, as the session may use it: unchanged when it is the linked profile, otherwise as a member. Use only for a
    /// session a Tuvima ID opened.
    /// </summary>
    public async Task<ActiveProfileAccess?> ForTuvimaIdSessionAsync(Guid accountId, ActiveProfileAccess? profile, CancellationToken ct = default)
    {
        if (profile is null || profile is { IsServerAdministrator: false, IsHouseholdAdministrator: false })
        {
            return profile;
        }

        return await IsOtherThanLinkedProfileAsync(accountId, profile.ProfileId, ct).ConfigureAwait(false) ? AsMember(profile) : profile;
    }

    /// <summary>
    /// Same as <see cref="ForTuvimaIdSessionAsync"/>, for a caller that only knows the session: reads the session's stamp first, and leaves a
    /// session no Tuvima ID opened (a password, a passkey, this computer) exactly as it is.
    /// </summary>
    public async Task<ActiveProfileAccess?> ForSessionAsync(Guid sessionId, Guid accountId, ActiveProfileAccess? profile, CancellationToken ct = default)
    {
        var session = await identities.GetSessionByIdAsync(sessionId, ct).ConfigureAwait(false);
        return session is not null && IsTuvimaIdSession(session.SecurityStamp)
            ? await ForTuvimaIdSessionAsync(accountId, profile, ct).ConfigureAwait(false)
            : profile;
    }
}
