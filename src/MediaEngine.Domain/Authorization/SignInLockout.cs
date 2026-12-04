namespace MediaEngine.Domain.Authorization;

/// <summary>
/// The wording of a sign-in that is paused after too many wrong tries, shared by the Engine and the Dashboard. The pause applies to a
/// typed sign-in name whether or not an account has that name, so the reply never tells a stranger which names exist.
/// </summary>
public static class SignInLockout
{
    /// <summary>The Engine's reason for a paused sign-in (its problem detail); the Dashboard turns it into <see cref="PageMessage"/>.</summary>
    public const string Detail = "The credential is temporarily locked.";

    /// <summary>What the person sees on the sign-in page when their tries are paused.</summary>
    public const string PageMessage = "Too many tries. Wait a few minutes.";
}
