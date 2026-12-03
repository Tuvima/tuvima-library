using MediaEngine.Contracts.TuvimaId;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.TuvimaId;

/// <summary>
/// Asks Tuvima ID to email an invitation (spec tuvima-id-sign-in amendments A7 and A11, contract 7.2). Optional and chosen by the administrator:
/// the invitation link and code Library made stay the default and valid whatever this says. The address goes to Tuvima ID only to be mailed; Library
/// does not keep it after the call and shows it masked. While the server is not linked, or the feature is not configured, nothing is sent.
/// </summary>
public interface ITuvimaIdEmailInvitations
{
    /// <summary>
    /// Posts the invitation to <c>api/servers/me/invitations</c>. <paramref name="returnPath"/> is the path on this server the person lands on
    /// (the invitation page); <paramref name="expiresAt"/> is cut to Tuvima ID's longest allowed life (14 days).
    /// </summary>
    Task<TuvimaIdInvitationResult> SendAsync(string email, string returnPath, DateTimeOffset expiresAt, CancellationToken ct = default);
}

public sealed class TuvimaIdEmailInvitations(ITuvimaIdServerClient client, TimeProvider clock, ILogger<TuvimaIdEmailInvitations> logger) : ITuvimaIdEmailInvitations
{
    private static readonly TimeSpan LongestLife = TimeSpan.FromDays(14);

    public async Task<TuvimaIdInvitationResult> SendAsync(string email, string returnPath, DateTimeOffset expiresAt, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        ArgumentException.ThrowIfNullOrWhiteSpace(returnPath);
        var latest = clock.GetUtcNow() + LongestLife;
        var asked = expiresAt > latest ? latest : expiresAt;
        var result = await client.PostAsync("me/invitations", new { email = email.Trim(), returnPath, expiresAt = asked }, ct).ConfigureAwait(false);
        switch (result.Outcome)
        {
            case TuvimaIdCallOutcome.ComingSoon:
                return Answer(TuvimaIdInvitationOutcomes.ComingSoon, "Tuvima ID is coming soon.");
            case TuvimaIdCallOutcome.NotLinked:
                return Answer(TuvimaIdInvitationOutcomes.NotLinked, "This server isn't linked to Tuvima ID, so it can't email an invitation. Share the link or code instead.");
            case TuvimaIdCallOutcome.NeedsLinkAgain:
                return Answer(TuvimaIdInvitationOutcomes.NeedsLinkAgain, "This server needs to be linked to Tuvima ID again. Share the link or code instead.");
            case TuvimaIdCallOutcome.UnlinkedByTuvimaId:
                return Answer(TuvimaIdInvitationOutcomes.UnlinkedByTuvimaId, "This server was unlinked from Tuvima ID. Share the link or code instead.");
            case not TuvimaIdCallOutcome.Completed:
                return Answer(TuvimaIdInvitationOutcomes.Unreachable, "Tuvima ID can't be reached right now. Share the link or code instead.");
        }

        if (result.StatusCode == 202)
        {
            // Tuvima ID answers the same for any address (contract 7.2): nothing is read into it, and the address is not kept.
            return new TuvimaIdInvitationResult
            {
                Outcome = TuvimaIdInvitationOutcomes.Sent,
                MaskedEmail = TuvimaIdProfileHints.MaskEmail(email),
                ExpiresAt = TuvimaIdJson.String(result.Body, "expiresAt") is { } given && DateTimeOffset.TryParse(given, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : asked,
            };
        }

        if (result.StatusCode == 429 && result.ErrorCode == "invite_limit")
        {
            var seconds = TuvimaIdJson.Property(result.Body, "retryAfter", out var element) && element.TryGetInt32(out var value) && value > 0 ? value : (int?)null;
            return new TuvimaIdInvitationResult
            {
                Outcome = TuvimaIdInvitationOutcomes.LimitReached,
                RetryAfterSeconds = seconds,
                Message = "Tuvima ID has reached its invitation limit for this server. Share the link or code instead, or try again later.",
            };
        }

        if (result.StatusCode >= 500)
        {
            return Answer(TuvimaIdInvitationOutcomes.Unreachable, "Tuvima ID can't be reached right now. Share the link or code instead.");
        }

        logger.LogWarning("Tuvima ID did not take an invitation ({Status}, {Code}).", result.StatusCode, result.ErrorCode);
        return Answer(TuvimaIdInvitationOutcomes.Rejected, "Tuvima ID did not take this invitation. Share the link or code instead.");
    }

    private static TuvimaIdInvitationResult Answer(string outcome, string message) => new() { Outcome = outcome, Message = message };
}
