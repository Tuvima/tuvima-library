using MediaEngine.Domain.Authorization;

namespace MediaEngine.Identity.Contracts;

/// <summary>The profile an invitation was made for: the account it opens, and when the code runs out.</summary>
public sealed record InvitationTarget(Guid AccountId, DateTimeOffset ExpiresAt);

/// <summary>
/// Accepting an invitation without a password, by an outside sign-in the Engine itself verified (spec tuvima-id-sign-in, ID-WP4; spec sign-in-without-email
/// D3). Kept apart from <see cref="IFirstPartyIdentityService"/> because only the Tuvima ID invitation route uses it.
/// </summary>
public interface IExternalInvitationAcceptance
{
    /// <summary>
    /// Looks up the profile an invitation code was made for without using the code up; <c>null</c> when it is wrong, used, expired, or belongs to a
    /// disabled or already secured account. The failures look the same, so a guess learns nothing.
    /// </summary>
    Task<InvitationTarget?> FindInvitationAsync(string code, CancellationToken ct = default);

    /// <summary>
    /// Opens the invited account's session from an outside sign-in the Engine verified, and uses the invitation up. The same checks as accepting
    /// with a password apply and all of them are made before anything changes: an invitation never hands out server administration from outside
    /// the home network, away-from-home access off turns an outside request away, and from outside the home network an account with no password or
    /// passkey is refused with <c>outside_needs_password</c> unless the Tuvima ID itself secures it (the owner's decision: a Tuvima ID sign-in counts for a
    /// non-administrator, never for an administrator or a this-computer-only account). Then <paramref name="linkAsync"/> runs with the invited account
    /// and returns the id of the link it made; the invitation is used up only after that succeeded (a link that fails burns nothing), and when another
    /// request used the code up in the meantime (or using it up fails for any reason) the link just made is taken back with
    /// <paramref name="unlinkAsync"/>; using the code up and taking the link back never observe <paramref name="ct"/>, so an abandoned request cannot leave
    /// a link behind. <paramref name="linkAsync"/> must return the id of a link it newly made, never an existing one: the undo deletes that id.
    /// The invited account needs a sign-in name, as <see cref="FindInvitationAsync"/> does. Nothing is created: the account and profile already exist.
    /// </summary>
    Task<SessionIssueResult> AcceptInvitationExternallyAsync(
        string code,
        string provider,
        Func<Guid, CancellationToken, Task<Guid>> linkAsync,
        Func<Guid, CancellationToken, Task> unlinkAsync,
        string deviceId,
        string deviceName,
        string client,
        CancellationToken ct = default,
        string ingress = ClientIngress.Remote);
}
