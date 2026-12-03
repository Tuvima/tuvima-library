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
    /// Uses the invitation up, then runs <paramref name="linkAsync"/> with the invited account (the caller links the verified outside sign-in
    /// there) and opens a session for it. The same checks as accepting with a password apply (an invitation never hands out server
    /// administration from outside the home network; away-from-home access off turns an outside request away). Nothing is created: the account
    /// and profile already exist, made by the administrator.
    /// </summary>
    Task<SessionIssueResult> AcceptInvitationExternallyAsync(
        string code,
        string provider,
        Func<Guid, CancellationToken, Task> linkAsync,
        string deviceId,
        string deviceName,
        string client,
        CancellationToken ct = default,
        string ingress = ClientIngress.Remote);
}
