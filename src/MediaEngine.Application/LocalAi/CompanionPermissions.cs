using MediaEngine.Contracts.Ai;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;

namespace MediaEngine.Application.LocalAi;

public sealed class CompanionPermissions(AiRoutingRepository routes, IProfileRepository profiles)
{
    private async Task<bool> Eligible(Guid id, CancellationToken ct) =>
        id != Guid.Empty && await profiles.GetByIdAsync(id, ct) is { IsKidsProfile: false };

    public async Task<CompanionPreferences?> ReadAsync(RequestAuthority authority, CancellationToken ct) =>
        Security.AuthorityValidity.ValidateHuman(authority) == null && !authority.ActiveProfileIsRestricted && authority.ActiveProfileId is { } id && await Eligible(id, ct)
            ? await routes.CompanionAsync(id, ct) : null;

    public async Task<bool> SaveAsync(RequestAuthority authority, CompanionPreferenceChange change, CancellationToken ct) =>
        Security.AuthorityValidity.ValidateHuman(authority) == null && !authority.ActiveProfileIsRestricted && authority.ActiveProfileId == change.ProfileId && await Eligible(change.ProfileId, ct)
            && await routes.SetCompanionAsync(change, ct);

    public async Task<IReadOnlyList<CompanionFunding>> FundingAsync(CancellationToken ct)
    {
        var current = (await routes.FundingAsync(ct)).ToDictionary(x => x.ProfileId);
        return (await profiles.GetAllAsync(ct)).Where(x => !x.IsKidsProfile && x.Id != Guid.Empty)
            .Select(x => current.TryGetValue(x.Id, out var row) ? row with { Name = x.DisplayName }
                : new CompanionFunding(x.Id, x.DisplayName, 0, false)).ToArray();
    }

    public async Task<bool> FundAsync(CompanionFundingChange change, CancellationToken ct) =>
        await Eligible(change.ProfileId, ct) && await routes.SetFundingAsync(change, ct);
}
