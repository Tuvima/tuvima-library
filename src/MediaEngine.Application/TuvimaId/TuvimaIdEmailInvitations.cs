using System.Globalization;
using System.Net.Mail;
using MediaEngine.Contracts.TuvimaId;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.TuvimaId;

/// <summary>
/// Asks Tuvima ID to email an invitation (spec tuvima-id-sign-in amendments A7 and A15, contract 7.2). Optional and chosen by the administrator: the
/// invitation link and code Library made stay the default and valid whatever this says. The address is typed for this one call, goes to Tuvima ID only to be
/// mailed, is never stored or logged by Library, and is shown masked. While the server is not linked, or the feature is not configured, nothing is sent.
/// This is not a sign-in: Library holds no email for anyone (spec sign-in-without-email D1).
/// </summary>
public interface ITuvimaIdEmailInvitations
{
    /// <summary>
    /// Posts the invitation to <c>api/servers/me/invitations</c>. <paramref name="returnPath"/> is the path on this server the person lands on
    /// (the invitation page); <paramref name="expiresAt"/> is cut to Tuvima ID's longest allowed life (14 days).
    /// </summary>
    /// <exception cref="ArgumentException">The text is not an email address.</exception>
    Task<TuvimaIdInvitationResult> SendAsync(string email, string returnPath, DateTimeOffset expiresAt, CancellationToken ct = default);
}

/// <summary>The one implementation of <see cref="ITuvimaIdEmailInvitations"/>: posts the invitation to Tuvima ID.</summary>
/// <remarks>
/// The emailed reference (<c>invite_ref</c>) that comes back with an emailed invitation is advisory, not a binding: Library stores nothing that ties the
/// reference to the invitation code, and the invitation code alone already opens the password route, so checking the reference could not stop anyone who
/// holds the code. It only lets Tuvima ID and the sign-in screens say the invitation went to another address.
/// </remarks>
public sealed class TuvimaIdEmailInvitations(ITuvimaIdServerClient client, TimeProvider clock, ILogger<TuvimaIdEmailInvitations> logger) : ITuvimaIdEmailInvitations
{
    private static readonly TimeSpan LongestLife = TimeSpan.FromDays(14);

    /// <summary>Tuvima ID's own limit on the address (contract 4.1 uses 254 for the same shape).</summary>
    public const int MaxEmailLength = 254;

    /// <summary>The address as one plain mailbox, or null when the text is not a single email address (a display-name or list form is never sent).</summary>
    public static string? CleanEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Length > MaxEmailLength)
        {
            return null;
        }

        var trimmed = email.Trim();
        try
        {
            var parsed = new MailAddress(trimmed);
            return parsed.Address == trimmed && string.IsNullOrEmpty(parsed.DisplayName) && trimmed.Count(c => c == '@') == 1 ? trimmed : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>The address with most of it hidden for showing next to an invitation, for example <c>s***@example.com</c>.</summary>
    public static string MaskEmail(string email)
    {
        var trimmed = email.Trim();
        var at = trimmed.LastIndexOf('@');
        return at < 1 ? "***" : $"{trimmed[0]}***{trimmed[at..]}";
    }

    public async Task<TuvimaIdInvitationResult> SendAsync(string email, string returnPath, DateTimeOffset expiresAt, CancellationToken ct = default)
    {
        var clean = CleanEmail(email) ?? throw new ArgumentException("Enter one email address to send the invitation to.", nameof(email));
        ArgumentException.ThrowIfNullOrWhiteSpace(returnPath);
        var latest = clock.GetUtcNow() + LongestLife;
        var asked = expiresAt > latest ? latest : expiresAt;
        var result = await client.PostAsync("me/invitations", new { email = clean, returnPath, expiresAt = asked }, ct).ConfigureAwait(false);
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
                MaskedEmail = MaskEmail(clean),
                ExpiresAt = TuvimaIdJson.String(result.Body, "expiresAt") is { } given
                    && DateTimeOffset.TryParse(given, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : asked,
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
