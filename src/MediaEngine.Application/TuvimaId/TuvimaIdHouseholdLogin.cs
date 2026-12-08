using MediaEngine.Application.Services;
using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;

namespace MediaEngine.Application.TuvimaId;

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
