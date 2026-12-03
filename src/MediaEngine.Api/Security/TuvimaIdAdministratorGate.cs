using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Api.Security;

/// <summary>
/// The administrator rule for a Tuvima ID sign-in (spec tuvima-id-sign-in amendment A2, contract 4.5 rule 5): a person who can act as an
/// administrator gets a session from Tuvima ID only when Tuvima ID says the sign-in used two-step (<c>tuvima_mfa: true</c>). A session has no
/// "member only" level (what a session may do comes from the profile it acts as, and an administrator's profile is an administrator's), so
/// without two-step the sign-in is refused with a plain way forward instead of quietly opening an administrator's session on a single factor.
/// Everyone else is unaffected, and linking never creates an administrator (that stays with the local sign-in).
/// </summary>
public static class TuvimaIdAdministratorGate
{
    /// <summary>The stable reason code sent to the Dashboard with the refusal.</summary>
    public const string Code = TuvimaIdSignInRefusalCodes.AdministratorNeedsTwoStep;

    /// <summary>The refusal in plain words, safe to show to the person who was refused.</summary>
    public const string Message = "Use your Library password or passkey to sign in as an administrator, or sign in to Tuvima ID with two-step.";

    /// <summary>
    /// True when the account is one a Tuvima ID sign-in without two-step must not open: the profile it signs in as (its own, where a session
    /// starts) holds the server administrator or household administrator role. Other profiles of the household are not looked at: every person in
    /// a household may switch to its profiles (an administrator's PIN is what guards that, and it is unchanged), so judging them would turn away
    /// everyone who lives with an administrator.
    /// </summary>
    public static async Task<bool> CanActAsAdministratorAsync(IAccountRepository accounts, Guid accountId, CancellationToken ct) =>
        await accounts.GetDefaultProfileIdAsync(accountId, ct).ConfigureAwait(false) is { } profileId
        && await accounts.GetActiveProfileAccessAsync(accountId, profileId, ct).ConfigureAwait(false) is { IsServerAdministrator: true } or { IsHouseholdAdministrator: true };
}
