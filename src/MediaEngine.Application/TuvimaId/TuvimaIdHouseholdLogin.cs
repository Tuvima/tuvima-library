using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;

namespace MediaEngine.Application.TuvimaId;

/// <summary>
/// Which Tuvima ID a profile sits under. A Tuvima ID stands for a whole household and is kept on the account of the person who linked it
/// (<see cref="AccountExternalLogin.LinkedProfileId"/>), but every profile of that household reaches Library through it (self-hosted apps contract 4.5,
/// spec sign-in-without-email D3). So a profile is under a Tuvima ID when its own account holds one, or any other account of its household does.
/// Reads the data store only; nothing is sent to Tuvima.
/// </summary>
public interface ITuvimaIdHouseholdLogin
{
    /// <summary>The Tuvima ID login (for the configured Tuvima ID address) the profile sits under, or null when there is none or the feature is off. Its subject is the private id: never hand it to a client.</summary>
    Task<AccountExternalLogin?> FindForProfileAsync(Guid profileId, CancellationToken ct = default);
}

public sealed class TuvimaIdHouseholdLogin(
    IAccountRepository accounts,
    IProfileRepository profiles,
    IAccountExternalLoginRepository externalLogins,
    TuvimaIdConfigurationProvider configuration) : ITuvimaIdHouseholdLogin
{
    public async Task<AccountExternalLogin?> FindForProfileAsync(Guid profileId, CancellationToken ct = default)
    {
        if (configuration.Current.IssuerOrNull() is not { } issuer)
        {
            return null;
        }

        var profile = await profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false);
        if (profile is null)
        {
            return null;
        }

        var everyone = await accounts.GetAllAsync(ct).ConfigureAwait(false);
        var household = profile.HouseholdId;
        var candidates = everyone.Where(account => account.IsEnabled && account.ProfileId == profileId).ToList();
        if (household is { } sharedHousehold)
        {
            var housemates = (await profiles.GetAllAsync(ct).ConfigureAwait(false))
                .Where(other => other.HouseholdId == sharedHousehold)
                .Select(other => other.Id)
                .ToHashSet();
            candidates = everyone.Where(account => account.IsEnabled && housemates.Contains(account.ProfileId)).ToList();
        }

        foreach (var account in candidates)
        {
            var login = (await externalLogins.GetByAccountAsync(account.Id, ct).ConfigureAwait(false))
                .FirstOrDefault(candidate => candidate.Provider == TuvimaIdSignInRoutes.Provider
                    && string.Equals(candidate.Issuer, issuer.AbsoluteUri, StringComparison.Ordinal));
            if (login is not null)
            {
                return login;
            }
        }

        return null;
    }
}
