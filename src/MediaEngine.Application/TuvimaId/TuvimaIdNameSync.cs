using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Domain.Contracts;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.TuvimaId;

/// <summary>
/// Keeps the name Tuvima ID shows for a person on this server equal to their Library profile name (spec tuvima-id-sign-in amendment A3,
/// contract 3.4: <c>PUT api/servers/me/people/{sub}</c>). Two ways in: a profile was renamed, and a sign-in whose ID token says Tuvima ID holds a
/// different name than the profile has now (which heals a rename made while Tuvima ID could not be reached). Never fails the caller, and sends
/// nothing for a profile nobody linked or while the server is not linked.
/// </summary>
public interface ITuvimaIdNameSync
{
    /// <summary>The profile was renamed: tells Tuvima ID the new name for every person linked to the account that opens it.</summary>
    Task SyncProfileAsync(Guid profileId, CancellationToken ct = default);

    /// <summary>
    /// A person just signed in: when the name Tuvima ID last had (<paramref name="nameTuvimaIdHolds"/>, from the ID token) is not the profile's current
    /// name, sends the current one for this one person.
    /// </summary>
    Task SyncIfDifferentAsync(Guid accountId, string issuer, string subject, string? nameTuvimaIdHolds, CancellationToken ct = default);
}

public sealed class TuvimaIdNameSync(
    IAccountRepository accounts,
    IAccountExternalLoginRepository externalLogins,
    TuvimaIdProfileHints hints,
    ITuvimaIdServerClient client,
    TuvimaIdConfigurationProvider configuration,
    ILogger<TuvimaIdNameSync> logger) : ITuvimaIdNameSync, IProfileNameChangeListener
{
    /// <summary>The longest a rename waits for Tuvima ID: a name change must not hang because Tuvima ID is slow. The next sign-in puts it right.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(8);

    /// <summary>
    /// A rename returns at once: the name goes to Tuvima ID in the background, so a slow or unreachable Tuvima ID never holds up saving a profile.
    /// Whatever goes wrong is logged, and the next Tuvima ID sign-in sends the name again.
    /// </summary>
    public Task ProfileNameChangedAsync(Guid profileId, CancellationToken ct = default)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await SyncProfileAsync(profileId, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Best-effort and off the request path: nobody is waiting to hear about it, so it is logged and the next sign-in heals it.
                logger.LogWarning(ex, "Telling Tuvima ID a profile's new name failed; the next Tuvima ID sign-in will send it.");
            }
        });
        return Task.CompletedTask;
    }

    public Task SyncProfileAsync(Guid profileId, CancellationToken ct = default) =>
        WithinPatienceAsync(ct, async limited =>
        {
            if (!configuration.Current.IsEnabled || configuration.Current.IssuerOrNull() is not { } issuer)
            {
                return;
            }

            var owners = (await accounts.GetAllAsync(limited).ConfigureAwait(false)).Where(account => account.ProfileId == profileId).ToList();
            foreach (var account in owners)
            {
                var logins = (await externalLogins.GetByAccountAsync(account.Id, limited).ConfigureAwait(false))
                    .Where(login => login.Provider == TuvimaIdSignInRoutes.Provider && login.Issuer == issuer.AbsoluteUri)
                    .ToList();
                if (logins.Count == 0 || (await hints.ForAccountAsync(account.Id, limited).ConfigureAwait(false))?.ProfileName is not { } name)
                {
                    continue;
                }

                foreach (var login in logins)
                {
                    await PutAsync(login.Subject, name, limited).ConfigureAwait(false);
                }
            }
        });

    public Task SyncIfDifferentAsync(Guid accountId, string issuer, string subject, string? nameTuvimaIdHolds, CancellationToken ct = default) =>
        WithinPatienceAsync(ct, async limited =>
        {
            if (!configuration.Current.IsEnabled
                || configuration.Current.IssuerOrNull()?.AbsoluteUri != issuer
                || (await hints.ForAccountAsync(accountId, limited).ConfigureAwait(false))?.ProfileName is not { } name
                || string.Equals(name, nameTuvimaIdHolds, StringComparison.Ordinal))
            {
                return;
            }

            await PutAsync(subject, name, limited).ConfigureAwait(false);
        });

    private async Task WithinPatienceAsync(CancellationToken ct, Func<CancellationToken, Task> work)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Patience);
        try
        {
            await work(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Telling Tuvima ID a profile's name took too long; the next Tuvima ID sign-in will send it.");
        }
    }

    private async Task PutAsync(string subject, string name, CancellationToken ct)
    {
        // A private id that would climb out of the people path is never sent (the client refuses such a path); real ones are url-safe text.
        if (subject.Contains("..", StringComparison.Ordinal))
        {
            logger.LogWarning("A Tuvima ID name was not sent because the person's identifier has an unusable shape.");
            return;
        }

        var result = await client.PutAsync($"me/people/{Uri.EscapeDataString(subject)}", new { name }, ct).ConfigureAwait(false);
        if (result.Outcome == TuvimaIdCallOutcome.Completed && !result.Succeeded)
        {
            // 404 not_found: the person removed this server on Tuvima ID's side; the changes feed deals with that. 400 bad_name: the name was refused.
            logger.LogInformation("Tuvima ID did not take a profile name ({Status}, {Code}).", result.StatusCode, result.ErrorCode);
        }
    }
}
