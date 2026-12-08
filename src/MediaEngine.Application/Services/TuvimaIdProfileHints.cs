using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.Services;

/// <summary>
/// The profile name to show on Tuvima ID for a profile (spec tuvima-id-sign-in amendment A3; contract 4.1 <c>tuvima_profile_name</c>). The Engine, never the
/// browser, decides what goes into the signed request. Reads the data store only; nothing is sent to Tuvima. No email is involved anywhere (spec
/// sign-in-without-email D3).
/// </summary>
public sealed class TuvimaIdProfileHints(IAccountRepository accounts, IProfileRepository profiles)
{
    /// <summary>Tuvima ID's limit for the profile name a server sends (contract 4.1).</summary>
    public const int MaxNameLength = 40;

    /// <summary>The name of the profile an account opens on, as Tuvima ID accepts it. Null when the account or its name is missing.</summary>
    public async Task<string?> NameForAccountAsync(Guid accountId, CancellationToken ct = default) =>
        await accounts.GetByIdAsync(accountId, ct).ConfigureAwait(false) is { } account
            ? ClampName((await profiles.GetByIdAsync(account.ProfileId, ct).ConfigureAwait(false))?.DisplayName)
            : null;

    /// <summary>The name of a profile, as Tuvima ID accepts it. Null when the profile or its name is missing.</summary>
    public async Task<string?> NameForProfileAsync(Guid profileId, CancellationToken ct = default) =>
        ClampName((await profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false))?.DisplayName);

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
}
