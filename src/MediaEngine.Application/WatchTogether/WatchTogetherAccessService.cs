using MediaEngine.Application.Services;
using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Identity.Contracts;

namespace MediaEngine.Application.WatchTogether;

public sealed class WatchTogetherAccessService(
    IWatchTogetherTitleAccess titles,
    IWatchTogetherSettingsRepository settings,
    IAccountRepository accounts,
    IProfileRepository profiles,
    IOutsideAccessPolicy outsideAccess,
    IWatchTogetherPresence presence,
    ITuvimaIdHouseholdLogin tuvimaId) : IWatchTogetherAccessService
{
    public async ValueTask<WatchTogetherAccessDecision> EvaluateMemberAsync(
        RequestAuthority authority, Guid assetId, bool requestIsOutside, CancellationToken ct = default)
    {
        // No profile, no session: an app credential, a signed-out caller or a sign-in that is not acting as a profile of its household never takes part.
        if (!authority.IsAuthenticated
            || authority.PrincipalKind is not (PrincipalKind.Human or PrincipalKind.DelegatedUserClient)
            || !authority.HasHumanContext
            || !authority.AccountEnabled
            || !authority.ActiveProfileInUserHousehold)
        {
            return WatchTogetherAccessDecision.No(WatchTogetherRefusals.NotSignedIn, "Sign in as a person with a profile to watch together.");
        }

        var profileId = authority.ActiveProfileId!.Value;
        if (authority.ActiveProfileIsRestricted
            && !(await settings.GetAsync(profileId, ct).ConfigureAwait(false)).KidsMayJoin)
        {
            return WatchTogetherAccessDecision.No(WatchTogetherRefusals.KidNotAllowed, "A parent needs to allow this profile to watch together.");
        }

        if (!await titles.CanWatchAsync(authority, assetId, ct).ConfigureAwait(false))
        {
            return WatchTogetherAccessDecision.No(WatchTogetherRefusals.NoAccessToTitle, "This profile cannot watch that title.");
        }

        if (requestIsOutside
            && (!outsideAccess.IsOutsideAccessOn()
                || !await IsAwayReadyAsync(authority.AccountId!.Value, profileId, ct).ConfigureAwait(false)))
        {
            return WatchTogetherAccessDecision.No(
                WatchTogetherRefusals.NotSetUpForAway,
                "Not set up for away. Away access has to be on, and the person needs a password, a passkey or a Tuvima ID.");
        }

        return WatchTogetherAccessDecision.Yes;
    }

    public async ValueTask<WatchTogetherAccessDecision> EvaluateInviteeAsync(Guid profileId, Guid assetId, CancellationToken ct = default)
    {
        var resolved = await ResolveAsync(profileId, ct).ConfigureAwait(false);
        if (resolved is null)
        {
            return WatchTogetherAccessDecision.No(WatchTogetherRefusals.NotSignedIn, "That person has no sign-in on this Library.");
        }

        if (!(await settings.GetAsync(profileId, ct).ConfigureAwait(false)).AllowInvites)
        {
            return WatchTogetherAccessDecision.No(WatchTogetherRefusals.InvitesOff, "This person has turned Watch Together invites off.");
        }

        return await EvaluateMemberAsync(resolved.Authority, assetId, requestIsOutside: false, ct).ConfigureAwait(false);
    }

    public async ValueTask<WatchTogetherInviteeListDto> ListInviteesAsync(Guid assetId, Guid requestingProfileId, CancellationToken ct = default)
    {
        var awayOn = outsideAccess.IsOutsideAccessOn();
        var online = await presence.OnlineProfileIdsAsync(ct).ConfigureAwait(false);
        var result = new List<WatchTogetherInviteeDto>();
        foreach (var profile in await profiles.GetAllAsync(ct).ConfigureAwait(false))
        {
            if (profile.Id == requestingProfileId)
            {
                continue;
            }

            var resolved = await ResolveAsync(profile.Id, ct).ConfigureAwait(false);
            if (resolved is null
                || !(await settings.GetAsync(profile.Id, ct).ConfigureAwait(false)).AllowInvites
                || !(await EvaluateMemberAsync(resolved.Authority, assetId, requestIsOutside: false, ct).ConfigureAwait(false)).Allowed)
            {
                continue;
            }

            result.Add(new WatchTogetherInviteeDto
            {
                ProfileId = profile.Id,
                DisplayName = profile.DisplayName,
                AvatarColor = profile.AvatarColor,
                IsOnline = online.Contains(profile.Id),
                AwayReady = awayOn && await IsAwayReadyAsync(resolved.Account.Id, profile.Id, ct).ConfigureAwait(false),
            });
        }

        return new WatchTogetherInviteeListDto
        {
            Invitees = result
                .OrderByDescending(invitee => invitee.IsOnline)
                .ThenBy(invitee => invitee.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ToArray(),
            AwayAccessOn = awayOn,
        };
    }

    public async ValueTask<IReadOnlyList<Guid>> MembersWithoutAccessAsync(
        IReadOnlyList<WatchTogetherPerson> members, Guid assetId, CancellationToken ct = default)
    {
        var without = new List<Guid>();
        foreach (var member in members)
        {
            var authority = await AuthorityForAsync(member.AccountId, member.ProfileId, ct).ConfigureAwait(false);
            if (authority is null || !await titles.CanWatchAsync(authority, assetId, ct).ConfigureAwait(false))
            {
                without.Add(member.ProfileId);
            }
        }

        return without;
    }

    /// <summary>
    /// Ready to join from away: locally secured with a password or passkey, or signed in with a Tuvima ID. A person who comes in away through the
    /// household's Tuvima ID has no local secret of their own, so the Tuvima ID counts for every profile under it (spec watch-together-v4, away check).
    /// Administrator powers are not touched: they stay with the linked profile that has two-step.
    /// </summary>
    private async Task<bool> IsAwayReadyAsync(Guid accountId, Guid profileId, CancellationToken ct) =>
        await accounts.IsUserSecuredAsync(accountId, ct).ConfigureAwait(false)
        || await tuvimaId.FindForProfileAsync(profileId, ct).ConfigureAwait(false) is not null;

    private sealed record ResolvedPerson(Account Account, RequestAuthority Authority);

    /// <summary>The sign-in of this profile (a person with no sign-in of their own cannot join anything) and the authority it acts with.</summary>
    private async Task<ResolvedPerson?> ResolveAsync(Guid profileId, CancellationToken ct)
    {
        var account = (await accounts.GetAllAsync(ct).ConfigureAwait(false))
            .FirstOrDefault(candidate => candidate.ProfileId == profileId && candidate.IsEnabled);
        if (account is null)
        {
            return null;
        }

        var authority = await AuthorityForAsync(account.Id, profileId, ct).ConfigureAwait(false);
        return authority is null ? null : new ResolvedPerson(account, authority);
    }

    /// <summary>The authority an account has when acting as <paramref name="profileId"/>, built the way the live channel builds it. Null when it may not act as that profile.</summary>
    private async Task<RequestAuthority?> AuthorityForAsync(Guid accountId, Guid profileId, CancellationToken ct)
    {
        var account = await accounts.GetByIdAsync(accountId, ct).ConfigureAwait(false);
        var access = await accounts.GetActiveProfileAccessAsync(accountId, profileId, ct).ConfigureAwait(false);
        if (account is not { IsEnabled: true } || access is null)
        {
            return null;
        }

        return new RequestAuthority(
                PrincipalKind.Human,
                true,
                account.Id,
                profileId,
                AccountEnabled: true,
                AccountAuthorizationVersion: account.AuthorizationVersion)
            .WithActiveProfile(access);
    }
}
