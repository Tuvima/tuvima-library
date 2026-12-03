using MediaEngine.Contracts.TuvimaId;

namespace MediaEngine.Web.Services.Integration;

/// <summary>
/// The plain words for everything that can stop a Tuvima ID sign-in or link (spec tuvima-id-sign-in, ID-WP6; contract section 10). Every sentence tells the
/// person what is true and what still works (their Library sign-in), and none of them names a key, a token, an address or a private id. Where the Engine already
/// sent a specific sentence the person can act on, that sentence is used as it is.
/// </summary>
internal static class TuvimaIdMessages
{
    /// <summary>Tuvima ID can't be reached from this server (contract 10).</summary>
    public const string Unreachable = "Tuvima ID can't be reached right now. Use your Library sign-in.";

    public const string NotLinked = "This server isn't linked to Tuvima ID, so Tuvima ID sign-in is off. Use your Library sign-in.";

    public const string UnlinkedByTuvimaId = "This server was unlinked from Tuvima ID, so Tuvima ID sign-in is off. Use your Library sign-in, and ask the owner of this server to link it again.";

    public const string NeedsLinkAgain = "This server needs to be linked to Tuvima ID again, so Tuvima ID sign-in is off for now. Use your Library sign-in, and ask the owner of this server.";

    /// <summary>The plan ended and grace is over, or Tuvima ID otherwise refused the request. Nothing local is deleted and the Library sign-in still works.</summary>
    public const string PlanPaused = "Tuvima ID sign-in is paused for this server, for example because its plan ended. Use your Library sign-in, or ask the owner of this server.";

    public const string Denied = "Tuvima ID didn't let this sign-in through. Tuvima ID sign-in may be paused for this server (for example its plan ended), or you may have removed this server from your Tuvima ID account. Use your Library sign-in, or ask the owner of this server.";

    /// <summary>An administrator signed in with Tuvima ID without two-step (spec amendment A2).</summary>
    public const string AdministratorNeedsTwoStep = "Administrators need two-step sign-in on Tuvima ID to use it here. Use your Library password or passkey, or turn on two-step in your Tuvima ID account and try again.";

    /// <summary>Linking a Tuvima ID whose email Tuvima ID did not confirm needs a one-time Library sign-in (spec amendment A4).</summary>
    public const string LocalSignInNeeded = "To link Tuvima ID, sign in once with your Library password or passkey first, then link it from your profile.";

    public const string OutsideNeedsPassword = "This person has no password or passkey yet, so they can only sign in at home. Set a password first.";

    public const string OutsideAccessOff = "Away-from-home access is switched off, so Library can only be used at home right now.";

    /// <summary>The words for a refused Engine start, from the typed outcome. The Engine's own sentence wins where it says something specific (Tuvima ID can't be reached and your Library sign-in still works, a clock that is off, an invitation that is not valid).</summary>
    public static string ForBegin(BeginTuvimaIdSignInResponse? begun) => begun?.Outcome switch
    {
        null => Unreachable,
        TuvimaIdSignInBeginOutcomes.NotLinked or TuvimaIdSignInBeginOutcomes.ComingSoon => NotLinked,
        TuvimaIdSignInBeginOutcomes.UnlinkedByTuvimaId => UnlinkedByTuvimaId,
        TuvimaIdSignInBeginOutcomes.NeedsLinkAgain => NeedsLinkAgain,
        TuvimaIdSignInBeginOutcomes.Rejected => PlanPaused,
        _ => string.IsNullOrWhiteSpace(begun!.Message) ? Unreachable : begun.Message,
    };

    /// <summary>The words for a callback that did not end in a verified sign-in.</summary>
    public static string ForComplete(CompleteTuvimaIdSignInResponse completed) => completed.Outcome switch
    {
        TuvimaIdSignInCompleteOutcomes.Denied => Denied,
        TuvimaIdSignInCompleteOutcomes.NotLinked or TuvimaIdSignInCompleteOutcomes.ComingSoon => NotLinked,
        TuvimaIdSignInCompleteOutcomes.UnlinkedByTuvimaId => UnlinkedByTuvimaId,
        TuvimaIdSignInCompleteOutcomes.NeedsLinkAgain => NeedsLinkAgain,
        TuvimaIdSignInCompleteOutcomes.AdministratorNeedsTwoStep => AdministratorNeedsTwoStep,
        _ => string.IsNullOrWhiteSpace(completed.Message) ? "Tuvima ID sign-in did not finish." : completed.Message,
    };

    /// <summary>
    /// The plain sentence for a refusal the person can act on, from the Engine's stable <paramref name="code"/>; null for any other refusal (which stays a plain
    /// "could not sign you in"). The Engine's own sentence is used when it sent one, else the sentence here.
    /// </summary>
    public static string? ForRefusal(string? code, string? engineMessage)
    {
        var fallback = code switch
        {
            TuvimaIdSignInRefusalCodes.AdministratorNeedsTwoStep => AdministratorNeedsTwoStep,
            TuvimaIdSignInRefusalCodes.LocalSignInNeeded => LocalSignInNeeded,
            "outside_needs_password" => OutsideNeedsPassword,
            "outside_access_off" => OutsideAccessOff,
            _ => null,
        };
        return fallback is null ? null : string.IsNullOrWhiteSpace(engineMessage) ? fallback : engineMessage;
    }
}
