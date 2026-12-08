using MediaEngine.Application.Services;
using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Domain.Contracts;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.TuvimaId;

/// <summary>
/// Keeps the name Tuvima ID shows for a household's person on this server equal to the name of the profile that linked it (spec tuvima-id-sign-in
/// amendment A3, contract 3.4: <c>PUT api/servers/me/people/{sub}</c>; spec sign-in-without-email: <c>tuvima_profile_name</c> stays the linked profile's
/// own name, never a household name). Two ways in: the linked profile was renamed, and a sign-in whose ID token says Tuvima ID holds a different name than
/// the linked profile has now (which heals a rename made while Tuvima ID could not be reached). Never fails the caller, and sends nothing for a
/// profile that is nobody's linked profile or while the server is not linked.
/// </summary>
public interface ITuvimaIdNameSync
{
    /// <summary>The profile was renamed: tells Tuvima ID the new name for every household whose Tuvima ID that profile linked.</summary>
    Task SyncProfileAsync(Guid profileId, CancellationToken ct = default);

    /// <summary>
    /// A person just signed in: when the name Tuvima ID last had (<paramref name="nameTuvimaIdHolds"/>, from the ID token) is not the linked profile's current
    /// name, sends the current one for this one Tuvima ID.
    /// </summary>
    Task SyncIfDifferentAsync(Guid loginAccountId, string issuer, string subject, string? nameTuvimaIdHolds, CancellationToken ct = default);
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
            foreach (var owner in owners)
            {
                // Only the Tuvima ID this profile linked carries its name; a household's other profiles never rename it.
                var logins = (await externalLogins.GetByAccountAsync(owner.Id, limited).ConfigureAwait(false))
                    .Where(login => login.Provider == TuvimaIdSignInRoutes.Provider && login.Issuer == issuer.AbsoluteUri && login.LinkedProfileId == profileId)
                    .ToList();
                if (logins.Count == 0 || await hints.NameForProfileAsync(profileId, limited).ConfigureAwait(false) is not { } name)
                {
                    continue;
                }

                foreach (var login in logins)
                {
                    await PutAsync(login.Subject, name, limited).ConfigureAwait(false);
                }
            }
        });

    public Task SyncIfDifferentAsync(Guid loginAccountId, string issuer, string subject, string? nameTuvimaIdHolds, CancellationToken ct = default) =>
        WithinPatienceAsync(ct, async limited =>
        {
            if (!configuration.Current.IsEnabled || configuration.Current.IssuerOrNull()?.AbsoluteUri != issuer)
            {
                return;
            }

            var login = (await externalLogins.GetByAccountAsync(loginAccountId, limited).ConfigureAwait(false))
                .FirstOrDefault(candidate => candidate.Provider == TuvimaIdSignInRoutes.Provider && candidate.Issuer == issuer && candidate.Subject == subject);
            if (login?.LinkedProfileId is not { } linkedProfile
                || await hints.NameForProfileAsync(linkedProfile, limited).ConfigureAwait(false) is not { } name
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
        else if (result.Outcome != TuvimaIdCallOutcome.Completed)
        {
            logger.LogWarning("Tuvima ID could not be reached to update a profile name ({Outcome}); the next Tuvima ID sign-in will send it.", result.Outcome);
        }
    }
}
