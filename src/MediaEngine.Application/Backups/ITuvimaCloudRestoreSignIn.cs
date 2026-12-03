namespace MediaEngine.Application.Backups;

/// <summary>How far a sign-in for a restore has got.</summary>
public enum CloudRestoreSignInStatus
{
    /// <summary>The person has not finished yet.</summary>
    Pending = 0,

    SignedIn,

    /// <summary>The person turned the sign-in down.</summary>
    Declined,

    /// <summary>The sign-in ran out of time.</summary>
    Expired,
}

/// <summary>Where to send the person to sign in. A sign-in that needs no page has no <see cref="Address"/> and finishes on the first check.</summary>
public sealed record CloudRestoreSignInPrompt(string SignInId, string? Address, string? Code, DateTimeOffset ExpiresAt);

/// <summary>One check of a sign-in. <see cref="Store"/> is the signed-in account's storage, set only with <see cref="CloudRestoreSignInStatus.SignedIn"/>.</summary>
public sealed record CloudRestoreSignInResult(CloudRestoreSignInStatus Status, ITuvimaCloudBackupStore? Store = null);

/// <summary>
/// How a fresh install signs the person in with their own Tuvima ID before any server is linked (spec tuvima-cloud-backup D9, CB-WP3): the person signs
/// in as the owner of the account, with Library's own app client (like the friend-side sign-in in the self-hosted apps contract, section 9.2), and
/// gets that account's storage. That sign-in is not built on Tuvima's side or here yet (the linked server's sign-in needs a link, which a fresh install
/// has not got), so this is the narrow seam the restore codes against; until the real one exists the only implementation is the STAND-IN
/// <see cref="StandInTuvimaCloudRestoreSignIn"/>, chosen by <c>config/tuvima_cloud_backup.json</c>. The shape (begin, then check until it is done) works
/// for a redirect or a code the person approves on Tuvima's page; the setup screen draws either.
/// Every method throws <see cref="TuvimaCloudException"/> (Unreachable) when Tuvima cannot be reached or the sign-in is not available.
/// </summary>
public interface ITuvimaCloudRestoreSignIn
{
    Task<CloudRestoreSignInPrompt> BeginAsync(CancellationToken ct);

    Task<CloudRestoreSignInResult> PollAsync(string signInId, CancellationToken ct);
}
