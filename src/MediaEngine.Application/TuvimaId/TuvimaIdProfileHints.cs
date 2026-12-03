using System.Net.Mail;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.TuvimaId;

/// <summary>
/// What Library itself holds for the profile a Tuvima ID sign-in is about: the account, its email (null when it has none) and the profile name
/// to show on Tuvima ID. The Engine, never the browser, decides what goes into the signed request (spec tuvima-id-sign-in amendments A3 and A4).
/// </summary>
public sealed record TuvimaIdProfileHint(Guid AccountId, string? Email, string? ProfileName);

/// <summary>Finds the profile a Tuvima ID sign-in is about, by account or by the email a person typed. Reads the data store only; nothing is sent to Tuvima.</summary>
public sealed class TuvimaIdProfileHints(IAccountRepository accounts, IProfileRepository profiles)
{
    /// <summary>Tuvima ID's limit for the profile name a server sends (contract 4.1).</summary>
    public const int MaxNameLength = 40;

    public async Task<TuvimaIdProfileHint?> ForAccountAsync(Guid accountId, CancellationToken ct = default) =>
        await accounts.GetByIdAsync(accountId, ct).ConfigureAwait(false) is { } account
            ? await HintAsync(account, ct).ConfigureAwait(false)
            : null;

    /// <summary>The profile whose account holds this email (case and surrounding spaces ignored), or null when none does or the text is not an email address.</summary>
    public async Task<TuvimaIdProfileHint?> ForEmailAsync(string email, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return null;
        }

        string normalized;
        try
        {
            normalized = new MailAddress(email.Trim()).Address.ToUpperInvariant();
        }
        catch (FormatException)
        {
            // Not an email address, so no account can hold it: the answer is "no profile", the same as an address nobody holds.
            return null;
        }

        return await accounts.GetByNormalizedEmailAsync(normalized, ct).ConfigureAwait(false) is { IsEnabled: true } account
            ? await HintAsync(account, ct).ConfigureAwait(false)
            : null;
    }

    /// <summary>The profile name as Tuvima ID accepts it: trimmed, no control characters, at most 40 characters (never cut inside a surrogate pair). Null when nothing is left.</summary>
    public static string? ClampName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var cleaned = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (cleaned.Length > MaxNameLength)
        {
            var cut = MaxNameLength;
            if (char.IsHighSurrogate(cleaned[cut - 1]))
            {
                cut--;
            }

            cleaned = cleaned[..cut].TrimEnd();
        }

        return cleaned.Length == 0 ? null : cleaned;
    }

    /// <summary>The address with most of it hidden for showing next to an invitation, for example <c>s***@example.com</c>.</summary>
    public static string MaskEmail(string email)
    {
        var trimmed = email.Trim();
        var at = trimmed.LastIndexOf('@');
        return at < 1 ? "***" : $"{trimmed[0]}***{trimmed[at..]}";
    }

    private async Task<TuvimaIdProfileHint> HintAsync(MediaEngine.Domain.Entities.Account account, CancellationToken ct)
    {
        var profile = await profiles.GetByIdAsync(account.ProfileId, ct).ConfigureAwait(false);
        return new TuvimaIdProfileHint(account.Id, account.HasEmail ? account.Email : null, ClampName(profile?.DisplayName));
    }
}
