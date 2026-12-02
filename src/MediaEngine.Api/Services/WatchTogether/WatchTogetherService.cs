using MediaEngine.Application.WatchTogether;
using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Api.Services.WatchTogether;

public sealed class WatchTogetherService(
    IWatchTogetherSessionService sessions,
    IWatchTogetherAccessService access,
    IWatchTogetherSettingsRepository settings,
    IProfileRepository profiles,
    IWatchTogetherAnnouncementSettingsSource announcements) : IWatchTogetherService
{
    public async Task<WatchTogetherCall<WatchTogetherStartResultDto>> StartAsync(
        RequestAuthority caller, bool requestIsOutside, WatchTogetherStartRequestDto request, CancellationToken ct)
    {
        if (request.AssetId == Guid.Empty)
        {
            return Fail<WatchTogetherStartResultDto>(WatchTogetherRefusals.Unavailable, "Choose a film or episode to watch together.", StatusCodes.Status400BadRequest);
        }

        var decision = await access.EvaluateMemberAsync(caller, request.AssetId, requestIsOutside, ct).ConfigureAwait(false);
        if (!decision.Allowed)
        {
            return Refused<WatchTogetherStartResultDto>(decision);
        }

        var person = await PersonAsync(caller, ct).ConfigureAwait(false);
        if (person is null)
        {
            return Fail<WatchTogetherStartResultDto>(WatchTogetherRefusals.NotSignedIn, "Sign in as a person with a profile to watch together.", StatusCodes.Status403Forbidden);
        }

        var created = sessions.Create(person, request.AssetId, request.HostOnlyControl, request.WorkId);
        if (!created.IsOk)
        {
            return FromOutcome<WatchTogetherStartResultDto>(created.Outcome);
        }

        var (invited, notInvited) = await InviteEachAsync(
            created.Value!.SessionId, person.ProfileId, request.InviteProfileIds, request.AssetId, ct).ConfigureAwait(false);
        return WatchTogetherCall<WatchTogetherStartResultDto>.Ok(new WatchTogetherStartResultDto
        {
            Session = created.Value!,
            Invited = invited,
            NotInvited = notInvited,
        });
    }

    public async Task<WatchTogetherCall<WatchTogetherInviteResultDto>> InviteAsync(
        RequestAuthority caller, Guid sessionId, WatchTogetherInviteRequestDto request, CancellationToken ct)
    {
        var profileId = ActiveProfile(caller);
        if (profileId is null)
        {
            return NotSignedIn<WatchTogetherInviteResultDto>();
        }

        if (!sessions.IsMember(sessionId, profileId.Value) || sessions.AssetOf(sessionId) is not { } assetId)
        {
            return FromOutcome<WatchTogetherInviteResultDto>(WatchTogetherOutcome.NotFound);
        }

        var (invited, notInvited) = await InviteEachAsync(sessionId, profileId.Value, request.ProfileIds, assetId, ct).ConfigureAwait(false);
        return WatchTogetherCall<WatchTogetherInviteResultDto>.Ok(new WatchTogetherInviteResultDto { Invited = invited, NotInvited = notInvited });
    }

    public async Task<WatchTogetherCall<WatchTogetherSessionDto>> JoinAsync(
        RequestAuthority caller, bool requestIsOutside, Guid sessionId, CancellationToken ct)
    {
        if (sessions.AssetOf(sessionId) is not { } assetId)
        {
            return FromOutcome<WatchTogetherSessionDto>(WatchTogetherOutcome.NotFound);
        }

        // The person's own access is judged now, for the title the room is on now, whoever invited them and whenever.
        var decision = await access.EvaluateMemberAsync(caller, assetId, requestIsOutside, ct).ConfigureAwait(false);
        if (!decision.Allowed)
        {
            return Refused<WatchTogetherSessionDto>(decision);
        }

        var person = await PersonAsync(caller, ct).ConfigureAwait(false);
        if (person is null)
        {
            return NotSignedIn<WatchTogetherSessionDto>();
        }

        var joined = sessions.Join(sessionId, person);
        return joined.IsOk ? WatchTogetherCall<WatchTogetherSessionDto>.Ok(joined.Value!) : FromOutcome<WatchTogetherSessionDto>(joined.Outcome);
    }

    public WatchTogetherCall<bool> Decline(RequestAuthority caller, Guid sessionId)
    {
        if (ActiveProfile(caller) is not { } profileId)
        {
            return NotSignedIn<bool>();
        }

        sessions.Decline(sessionId, profileId);
        return WatchTogetherCall<bool>.Ok(true);
    }

    public WatchTogetherCall<bool> Leave(RequestAuthority caller, Guid sessionId)
    {
        if (ActiveProfile(caller) is not { } profileId)
        {
            return NotSignedIn<bool>();
        }

        var left = sessions.Leave(sessionId, profileId);
        return left.IsOk ? WatchTogetherCall<bool>.Ok(true) : FromOutcome<bool>(left.Outcome);
    }

    public async Task<WatchTogetherCall<WatchTogetherSessionDto>> ControlAsync(
        RequestAuthority caller, Guid sessionId, WatchTogetherControlRequestDto request, CancellationToken ct)
    {
        if (ActiveProfile(caller) is not { } profileId)
        {
            return NotSignedIn<WatchTogetherSessionDto>();
        }

        WatchTogetherResult<WatchTogetherSessionDto> result;
        if (string.Equals(request.Action, WatchTogetherControlActions.ChangeTitle, StringComparison.Ordinal))
        {
            if (request.AssetId is not { } newAsset || newAsset == Guid.Empty)
            {
                return FromOutcome<WatchTogetherSessionDto>(WatchTogetherOutcome.Invalid);
            }

            if (!sessions.IsMember(sessionId, profileId))
            {
                return FromOutcome<WatchTogetherSessionDto>(WatchTogetherOutcome.NotMember);
            }

            // The person choosing must be able to watch it themselves; anyone else in the room who cannot is taken out, never shown it.
            var self = await access.EvaluateMemberAsync(caller, newAsset, requestIsOutside: false, ct).ConfigureAwait(false);
            if (!self.Allowed)
            {
                return Refused<WatchTogetherSessionDto>(self);
            }

            var without = await access.MembersWithoutAccessAsync(sessions.MembersOf(sessionId), newAsset, ct).ConfigureAwait(false);
            result = sessions.ChangeTitle(sessionId, profileId, newAsset, without, request.WorkId);
        }
        else
        {
            result = sessions.Control(sessionId, profileId, request);
        }

        return result.IsOk ? WatchTogetherCall<WatchTogetherSessionDto>.Ok(result.Value!) : FromOutcome<WatchTogetherSessionDto>(result.Outcome);
    }

    public WatchTogetherCall<WatchTogetherSyncAdviceDto> Report(RequestAuthority caller, Guid sessionId, WatchTogetherReportDto report)
    {
        if (ActiveProfile(caller) is not { } profileId)
        {
            return NotSignedIn<WatchTogetherSyncAdviceDto>();
        }

        var result = sessions.Report(sessionId, profileId, report);
        return result.IsOk ? WatchTogetherCall<WatchTogetherSyncAdviceDto>.Ok(result.Value!) : FromOutcome<WatchTogetherSyncAdviceDto>(result.Outcome);
    }

    public WatchTogetherCall<WatchTogetherSessionDto> Get(RequestAuthority caller, Guid sessionId)
    {
        if (ActiveProfile(caller) is not { } profileId)
        {
            return NotSignedIn<WatchTogetherSessionDto>();
        }

        var result = sessions.Get(sessionId, profileId);
        return result.IsOk ? WatchTogetherCall<WatchTogetherSessionDto>.Ok(result.Value!) : FromOutcome<WatchTogetherSessionDto>(result.Outcome);
    }

    public WatchTogetherCall<WatchTogetherInviteListDto> Invites(RequestAuthority caller)
    {
        if (ActiveProfile(caller) is not { } profileId)
        {
            return NotSignedIn<WatchTogetherInviteListDto>();
        }

        return WatchTogetherCall<WatchTogetherInviteListDto>.Ok(new WatchTogetherInviteListDto
        {
            Invites = sessions.InvitesFor(profileId)
                .Select(invite => new WatchTogetherInviteDto
                {
                    SessionId = invite.SessionId,
                    AssetId = invite.AssetId,
                    WorkId = invite.WorkId,
                    HostDisplayName = invite.HostDisplayName,
                    InvitedAtUtc = invite.InvitedAtUtc,
                })
                .ToArray(),
        });
    }

    public async Task<WatchTogetherCall<WatchTogetherInviteeListDto>> InviteesAsync(
        RequestAuthority caller, bool requestIsOutside, Guid assetId, CancellationToken ct)
    {
        if (ActiveProfile(caller) is not { } profileId)
        {
            return NotSignedIn<WatchTogetherInviteeListDto>();
        }

        // Only a person who could watch it themselves is shown who else can: the list never reveals people for a title the caller may not open.
        var decision = await access.EvaluateMemberAsync(caller, assetId, requestIsOutside, ct).ConfigureAwait(false);
        return decision.Allowed
            ? WatchTogetherCall<WatchTogetherInviteeListDto>.Ok(await access.ListInviteesAsync(assetId, profileId, ct).ConfigureAwait(false))
            : Refused<WatchTogetherInviteeListDto>(decision);
    }

    public async Task<WatchTogetherCall<WatchTogetherSettingsDto>> GetSettingsAsync(RequestAuthority caller, Guid? profileId, CancellationToken ct)
    {
        if (ActiveProfile(caller) is not { } own)
        {
            return NotSignedIn<WatchTogetherSettingsDto>();
        }

        var target = profileId ?? own;
        if (target != own && !await MayManageAsync(caller, target, ct).ConfigureAwait(false))
        {
            return Fail<WatchTogetherSettingsDto>(WatchTogetherRefusals.NotMember, "You can only see your own Watch Together settings.", StatusCodes.Status403Forbidden);
        }

        return await ReadSettingsAsync(target, ct).ConfigureAwait(false);
    }

    public async Task<WatchTogetherCall<WatchTogetherSettingsDto>> UpdateSettingsAsync(
        RequestAuthority caller, Guid profileId, WatchTogetherSettingsUpdateDto update, CancellationToken ct)
    {
        if (ActiveProfile(caller) is not { } own)
        {
            return NotSignedIn<WatchTogetherSettingsDto>();
        }

        var profile = await profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false);
        if (profile is null)
        {
            return FromOutcome<WatchTogetherSettingsDto>(WatchTogetherOutcome.NotFound);
        }

        var current = await settings.GetAsync(profileId, ct).ConfigureAwait(false);
        var allowInvites = current.AllowInvites;
        var kidsMayJoin = current.KidsMayJoin;

        if (update.AllowInvites is { } wantInvites)
        {
            // Whether others may invite a person is that person's own choice (or a parent's for a Kid's profile).
            if (profileId != own && !await MayManageAsync(caller, profileId, ct).ConfigureAwait(false))
            {
                return Fail<WatchTogetherSettingsDto>(WatchTogetherRefusals.NotMember, "Only the person, or a parent, can change invites.", StatusCodes.Status403Forbidden);
            }

            allowInvites = wantInvites;
        }

        if (update.KidsMayJoin is { } wantKids)
        {
            // Only a parent says yes for a Kid's profile; a Kid's profile never changes its own rule.
            if (!profile.IsKidsProfile
                || profileId == own
                || caller.ActiveProfileIsRestricted
                || !await MayManageAsync(caller, profileId, ct).ConfigureAwait(false))
            {
                return Fail<WatchTogetherSettingsDto>(
                    WatchTogetherRefusals.KidNotAllowed,
                    "Only a parent can allow a Kid's profile to watch together.",
                    StatusCodes.Status403Forbidden);
            }

            kidsMayJoin = wantKids;
        }

        if (update.AnnounceSessions is { } wantAnnounced)
        {
            // Whether a Kid's sessions are announced to Notifications and webhooks is a parent's choice (spec v2 D18), like letting them join.
            if (!profile.IsKidsProfile
                || profileId == own
                || caller.ActiveProfileIsRestricted
                || !await MayManageAsync(caller, profileId, ct).ConfigureAwait(false))
            {
                return Fail<WatchTogetherSettingsDto>(
                    WatchTogetherRefusals.KidNotAllowed,
                    "Only a parent can change whether a Kid's profile's sessions are announced.",
                    StatusCodes.Status403Forbidden);
            }

            var saved = await announcements.LoadAsync(ct).ConfigureAwait(false);
            if (wantAnnounced)
            {
                saved.SilencedKidProfileIds.Remove(profileId);
            }
            else if (!saved.SilencedKidProfileIds.Contains(profileId))
            {
                saved.SilencedKidProfileIds.Add(profileId);
            }

            await announcements.SaveAsync(saved, ct).ConfigureAwait(false);
        }

        await settings.SaveAsync(profileId, new WatchTogetherProfileSettings(allowInvites, kidsMayJoin), ct).ConfigureAwait(false);
        return await ReadSettingsAsync(profileId, ct).ConfigureAwait(false);
    }

    private async Task<WatchTogetherCall<WatchTogetherSettingsDto>> ReadSettingsAsync(Guid profileId, CancellationToken ct)
    {
        var profile = await profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false);
        if (profile is null)
        {
            return FromOutcome<WatchTogetherSettingsDto>(WatchTogetherOutcome.NotFound);
        }

        var stored = await settings.GetAsync(profileId, ct).ConfigureAwait(false);
        return WatchTogetherCall<WatchTogetherSettingsDto>.Ok(new WatchTogetherSettingsDto
        {
            ProfileId = profileId,
            AllowInvites = stored.AllowInvites,
            KidsMayJoin = stored.KidsMayJoin,
            IsKidsProfile = profile.IsKidsProfile,
            AnnounceSessions = !(await announcements.LoadAsync(ct).ConfigureAwait(false)).IsSilenced(profileId),
        });
    }

    /// <summary>A server administrator, or the administrator of the target profile's own household (a parent), acting as an adult profile.</summary>
    private async Task<bool> MayManageAsync(RequestAuthority caller, Guid targetProfileId, CancellationToken ct)
    {
        if (caller.IsEffectiveAdministrator)
        {
            return true;
        }

        if (!caller.IsEffectiveHouseholdAdministrator)
        {
            return false;
        }

        var target = await profiles.GetByIdAsync(targetProfileId, ct).ConfigureAwait(false);
        return target?.HouseholdId is { } household && household == caller.ActiveProfileHouseholdId;
    }

    private async Task<(IReadOnlyList<Guid> Invited, IReadOnlyList<WatchTogetherRefusedInviteDto> NotInvited)> InviteEachAsync(
        Guid sessionId, Guid actorProfileId, IReadOnlyList<Guid> profileIds, Guid assetId, CancellationToken ct)
    {
        var invited = new List<Guid>();
        var notInvited = new List<WatchTogetherRefusedInviteDto>();
        foreach (var profileId in profileIds.Where(id => id != actorProfileId && id != Guid.Empty).Distinct())
        {
            var decision = await access.EvaluateInviteeAsync(profileId, assetId, ct).ConfigureAwait(false);
            if (!decision.Allowed)
            {
                notInvited.Add(new WatchTogetherRefusedInviteDto { ProfileId = profileId, Reason = decision.Reason, Message = decision.Message });
                continue;
            }

            var result = sessions.Invite(sessionId, actorProfileId, profileId);
            if (result.IsOk)
            {
                invited.Add(profileId);
            }
            else
            {
                var failure = Describe(result.Outcome);
                notInvited.Add(new WatchTogetherRefusedInviteDto { ProfileId = profileId, Reason = failure.Code, Message = failure.Message });
            }
        }

        return (invited, notInvited);
    }

    private async Task<WatchTogetherPerson?> PersonAsync(RequestAuthority caller, CancellationToken ct)
    {
        if (caller.ActiveProfileId is not { } profileId || caller.AccountId is not { } accountId)
        {
            return null;
        }

        var profile = await profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false);
        return profile is null ? null : new WatchTogetherPerson(profileId, accountId, profile.DisplayName, profile.AvatarColor);
    }

    private static Guid? ActiveProfile(RequestAuthority caller) =>
        caller.IsAuthenticated
        && caller.PrincipalKind is PrincipalKind.Human or PrincipalKind.DelegatedUserClient
        && caller.HasHumanContext
        && caller.AccountEnabled
        && caller.ActiveProfileInUserHousehold
            ? caller.ActiveProfileId
            : null;

    private static WatchTogetherCall<T> NotSignedIn<T>() =>
        Fail<T>(WatchTogetherRefusals.NotSignedIn, "Sign in as a person with a profile to watch together.", StatusCodes.Status403Forbidden);

    private static WatchTogetherCall<T> Refused<T>(WatchTogetherAccessDecision decision) =>
        Fail<T>(decision.Reason, decision.Message, StatusCodes.Status403Forbidden);

    private static WatchTogetherCall<T> Fail<T>(string code, string message, int status) =>
        WatchTogetherCall<T>.Fail(new WatchTogetherFailure(code, message, status));

    private static WatchTogetherCall<T> FromOutcome<T>(WatchTogetherOutcome outcome) =>
        WatchTogetherCall<T>.Fail(Describe(outcome));

    private static WatchTogetherFailure Describe(WatchTogetherOutcome outcome) => outcome switch
    {
        WatchTogetherOutcome.NotFound => new(WatchTogetherRefusals.NotFound, "That session is not running any more.", StatusCodes.Status404NotFound),
        WatchTogetherOutcome.NotMember => new(WatchTogetherRefusals.NotMember, "You are not in that session.", StatusCodes.Status403Forbidden),
        WatchTogetherOutcome.NotInvited => new(WatchTogetherRefusals.NotInvited, "You were not invited to that session.", StatusCodes.Status403Forbidden),
        WatchTogetherOutcome.HostOnly => new(WatchTogetherRefusals.HostOnly, "Only the host can do that in this session.", StatusCodes.Status403Forbidden),
        WatchTogetherOutcome.Full => new(WatchTogetherRefusals.Full, "This session is full.", StatusCodes.Status409Conflict),
        _ => new(WatchTogetherRefusals.Unavailable, "That did not work. Check what you sent and try again.", StatusCodes.Status400BadRequest),
    };
}
