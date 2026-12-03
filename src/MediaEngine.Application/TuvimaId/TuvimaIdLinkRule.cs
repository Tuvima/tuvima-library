using MediaEngine.Contracts.TuvimaId;

namespace MediaEngine.Application.TuvimaId;

/// <summary>
/// When a Tuvima ID may be linked to a profile that is signed in (spec tuvima-id-sign-in amendment A4, contract 4.5 rule 2). A match on the
/// email Library itself holds for the profile links at once. A missing or negative answer links only after a one-time sign-in with a Library
/// password or passkey: the session asking must have been opened that way (or on this computer), never by another outside sign-in, so an
/// email Library holds is never taken on trust. Linking never creates an administrator under either route.
/// </summary>
public static class TuvimaIdLinkRule
{
    public const string Code = TuvimaIdSignInRefusalCodes.LocalSignInNeeded;

    public const string Message = "Sign in to Library with your password or passkey once, then link Tuvima ID.";

    /// <summary>True when the session was opened by a Library password, a passkey or the this-computer sign-in.</summary>
    public static bool OpenedLocally(string authenticationMethod) =>
        authenticationMethod.Equals("Password", StringComparison.OrdinalIgnoreCase)
        || authenticationMethod.Equals("Passkey", StringComparison.OrdinalIgnoreCase)
        || authenticationMethod.Equals("ThisComputer", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the link may go ahead: Tuvima ID confirmed the email, or the session was opened locally.</summary>
    public static bool Allows(bool? tuvimaEmailMatch, string sessionAuthenticationMethod) =>
        tuvimaEmailMatch == true || OpenedLocally(sessionAuthenticationMethod);
}
