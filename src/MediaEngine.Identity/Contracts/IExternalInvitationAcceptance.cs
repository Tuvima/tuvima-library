using MediaEngine.Domain.Authorization;

namespace MediaEngine.Identity.Contracts;

/// <summary>The profile an invitation was made for: the account it opens, the email the administrator gave for it, and when the code runs out.</summary>
public sealed record InvitationTarget(Guid AccountId, string Email, DateTimeOffset ExpiresAt);

/// <summary>
/// Accepting an invitation without a password, by an outside sign-in the Engine itself verified (spec tuvima-id-sign-in, ID-WP4). Kept apart
/// from <see cref="IFirstPartyIdentityService"/> because only the Tuvima ID invitation route uses it.
/// </summary>
public interface IExternalInvitationAcceptance
{
    /// <summary>
    /// Looks up the profile an invitation code was made for without using the code up; <c>null</c> when it is wrong, used, expired, belongs to a
    /// disabled or already secured account, or has no email. The three failures look the same, so a guess learns nothing.
    /// </summary>
    Task<InvitationTarget?> FindInvitationAsync(string code, CancellationToken ct = default);

    /// <summary>
    /// Opens the invited account's session from an outside sign-in the Engine verified, and uses the invitation up. The same checks as accepting
    /// with a password apply and all of them are made before anything changes: an invitation never hands out server administration from outside
    /// the home network, away-from-home access off turns an outside request away, and from outside the home network an account with no
    /// password or passkey is refused with <c>outside_needs_password</c> (a Tuvima ID link does not count as one: that is the owner's decision
    /// and is still open). Then <paramref name="linkAsync"/> runs with the invited account and returns the id of the link it made; the
    /// invitation is used up only after that succeeded (a link that fails burns nothing), and when another request used the code up in the
    /// meantime the link just made is taken back with <paramref name="unlinkAsync"/>. Nothing is created: the account and profile already exist.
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
