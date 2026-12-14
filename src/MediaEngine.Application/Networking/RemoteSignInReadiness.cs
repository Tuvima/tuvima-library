using MediaEngine.Application.Services;
using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.Networking;

/// <summary>Checks sign-in options using local records. This does not grant access or replace the checks at sign-in.</summary>
public sealed class RemoteSignInReadinessReader(
    IAccountRepository accounts,
    IProfileRepository profiles,
    IAccountExternalLoginRepository logins,
    ITuvimaIdAddress address,
    ITuvimaIdAvailability availability) : IRemoteSignInReadinessReader
{
    public async Task<RemoteSignInReadiness> ReadAsync(CancellationToken ct)
    {
        var administratorIds = (await accounts.GetEnabledServerAdministratorsAsync(ct).ConfigureAwait(false))
            .Select(account => account.Id)
            .ToHashSet();

        var anyAdministratorSecured = false;
        var byProfile = (await profiles.GetAllAsync(ct).ConfigureAwait(false)).ToDictionary(p => p.Id);
        var linkedHouseholds = new HashSet<Guid>();
        var homeOnly = new List<(Guid AccountId, string Name, Guid? EligibleHousehold)>();
        var issuer = address.Current?.Address;
        if (issuer is not null && await availability.GetSignInAsync(ct).ConfigureAwait(false) is not { Available: true, Notice: null })
        {
            issuer = null;
        }

        foreach (var account in await accounts.GetAllAsync(ct).ConfigureAwait(false))
        {
            if (!account.IsEnabled)
            {
                continue;
            }

            var secured = !account.IsThisComputerOnly
                && await accounts.IsUserSecuredAsync(account.Id, ct).ConfigureAwait(false);
            var profile = byProfile.GetValueOrDefault(account.ProfileId);
            var administrator = administratorIds.Contains(account.Id) || profile is { IsHouseholdAdministrator: true } or { IsServerAdministrator: true };
            // A linked account opens its household. An administrator still needs a local credential and
            // two-step at sign-in. A this-computer-only sign-in is never a way in from outside.
            var eligible = !account.IsThisComputerOnly && (!administrator || secured);
            if (eligible && issuer is not null && profile is { IsKidsProfile: false, HouseholdId: { } household }
                && !linkedHouseholds.Contains(household))
            {
                var links = await logins.GetByAccountAsync(account.Id, ct).ConfigureAwait(false);
                if (links.Any(link => link.Provider == TuvimaIdSignInRoutes.Provider && link.Issuer == issuer
                    && link.LinkedProfileId == profile.Id))
                {
                    linkedHouseholds.Add(household);
                }
            }

            if (secured)
            {
                anyAdministratorSecured |= administratorIds.Contains(account.Id);
                continue;
            }

            homeOnly.Add((account.Id, profile?.DisplayName ?? account.SignInName, eligible ? profile?.HouseholdId : null));
        }

        // When no administrator has a password that is its own finding, so the administrators are not listed twice.
        var noAdministratorHasPassword = administratorIds.Count > 0 && !anyAdministratorSecured;
        var names = homeOnly
            .Where(person => person.EligibleHousehold is not { } id || !linkedHouseholds.Contains(id))
            .Where(person => !noAdministratorHasPassword || !administratorIds.Contains(person.AccountId))
            .Select(person => person.Name)
            .ToList();
        return new RemoteSignInReadiness(names, noAdministratorHasPassword);
    }
}
