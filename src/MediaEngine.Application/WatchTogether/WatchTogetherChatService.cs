using MediaEngine.Application.Services;
using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Domain.Authorization;

namespace MediaEngine.Application.WatchTogether;

public sealed class WatchTogetherChatService(
    IWatchTogetherSessionService sessions,
    IWatchTogetherAccessService access,
    WatchTogetherChatRooms rooms,
    ITuvimaSocialClient social,
    ITuvimaIdPlan plan,
    ITuvimaIdHouseholdLogin tuvimaId,
    TuvimaIdProfileHints hints,
    TimeProvider clock,
    MediaEngine.Application.TuvimaId.TuvimaIdConfigurationProvider? idConfiguration = null) : IWatchTogetherChatService
{
    private static readonly WatchTogetherChatCapsDto Caps = new();

    public async Task<WatchTogetherCall<WatchTogetherChatStatusDto>> GetStatusAsync(RequestAuthority caller, Guid sessionId, CancellationToken ct)
    {
        var member = Member(caller, sessionId);
        return member.Failure is { } failure
            ? WatchTogetherCall<WatchTogetherChatStatusDto>.Fail(failure)
            : WatchTogetherCall<WatchTogetherChatStatusDto>.Ok(await StatusAsync(caller, member.ProfileId, sessionId, ct).ConfigureAwait(false));
    }

    public async Task<WatchTogetherCall<WatchTogetherChatStatusDto>> SetChatAsync(RequestAuthority caller, Guid sessionId, bool on, CancellationToken ct)
    {
        var member = Member(caller, sessionId);
        if (member.Failure is { } failure)
        {
            return WatchTogetherCall<WatchTogetherChatStatusDto>.Fail(failure);
        }

        if (!caller.SignedInWithTuvimaId)
        {
            return WatchTogetherCall<WatchTogetherChatStatusDto>.Fail(HiddenFailure());
        }

        if (on)
        {
            if (await AvailabilityReasonAsync(ct).ConfigureAwait(false) is { } unavailable)
            {
                return WatchTogetherCall<WatchTogetherChatStatusDto>.Fail(
                    unavailable == WatchTogetherChatReasons.NotInPlan ? NotInPlanFailure() : UnavailableFailure(null));
            }

            // Parents' switch: a Kid's profile joined the session only with a parent's yes, so every member here has already passed it. Nothing is added.
            var opened = await rooms.TurnOnAsync(sessionId, ct).ConfigureAwait(false);
            if (!opened.IsOk)
            {
                return WatchTogetherCall<WatchTogetherChatStatusDto>.Fail(FromSocial(opened));
            }
        }
        else
        {
            await rooms.TurnOffAsync(sessionId, ct).ConfigureAwait(false);
        }

        return WatchTogetherCall<WatchTogetherChatStatusDto>.Ok(await StatusAsync(caller, member.ProfileId, sessionId, ct).ConfigureAwait(false));
    }

    public async Task<WatchTogetherCall<WatchTogetherChatSeatDto>> GetSeatAsync(
        RequestAuthority caller, bool requestIsOutside, Guid sessionId, CancellationToken ct)
    {
        var member = Member(caller, sessionId);
        if (member.Failure is { } failure)
        {
            return WatchTogetherCall<WatchTogetherChatSeatDto>.Fail(failure);
        }

        // Chat is for people signed in with Tuvima ID only (watch-together spec v5 D36): anyone else gets nothing, and no screen words it.
        if (!caller.SignedInWithTuvimaId)
        {
            return WatchTogetherCall<WatchTogetherChatSeatDto>.Fail(HiddenFailure());
        }

        // The ticket goes only to a member who may watch the title right now (the person's own access, judged for the title the room is on now).
        if (sessions.AssetOf(sessionId) is not { } assetId)
        {
            return WatchTogetherCall<WatchTogetherChatSeatDto>.Fail(NotFoundFailure());
        }

        var decision = await access.EvaluateMemberAsync(caller, assetId, requestIsOutside, ct).ConfigureAwait(false);
        if (!decision.Allowed)
        {
            return WatchTogetherCall<WatchTogetherChatSeatDto>.Fail(new WatchTogetherFailure(decision.Reason, decision.Message, 403));
        }

        if (await AvailabilityReasonAsync(ct).ConfigureAwait(false) is { } unavailable)
        {
            return WatchTogetherCall<WatchTogetherChatSeatDto>.Fail(
                unavailable == WatchTogetherChatReasons.NotInPlan ? NotInPlanFailure() : UnavailableFailure(null));
        }

        if (rooms.RoomIdOf(sessionId) is not { } roomId)
        {
            return WatchTogetherCall<WatchTogetherChatSeatDto>.Fail(
                new WatchTogetherFailure(WatchTogetherChatErrors.ChatOff, "Chat is off for this session.", 409));
        }

        var login = await tuvimaId.FindForProfileAsync(member.ProfileId, ct).ConfigureAwait(false);
        if (login is null)
        {
            return WatchTogetherCall<WatchTogetherChatSeatDto>.Fail(HiddenFailure());
        }

        var seat = await rooms.SeatAsync(sessionId, member.ProfileId, ct).ConfigureAwait(false);
        if (seat is null)
        {
            return WatchTogetherCall<WatchTogetherChatSeatDto>.Fail(
                new WatchTogetherFailure(WatchTogetherChatErrors.ChatOff, "Chat is off for this session.", 409));
        }

        var heading = await rooms.GetHeadingAsync(ct).ConfigureAwait(false);
        if (!heading.IsOk || heading.Value is null || social.RoomsAddress is not { } address)
        {
            return WatchTogetherCall<WatchTogetherChatSeatDto>.Fail(FromSocial(heading));
        }

        var name = await hints.NameForProfileAsync(member.ProfileId, ct).ConfigureAwait(false) ?? "Guest";
        var ticket = await social.MakeSeatTicketAsync(roomId, login.Subject, name, seat, ct).ConfigureAwait(false);
        if (!ticket.IsOk || ticket.Value is null)
        {
            return WatchTogetherCall<WatchTogetherChatSeatDto>.Fail(FromSocial(ticket));
        }

        return WatchTogetherCall<WatchTogetherChatSeatDto>.Ok(new WatchTogetherChatSeatDto
        {
            Ticket = ticket.Value,
            Address = address.AbsoluteUri,
            Heading = heading.Value,
            Seat = seat,
            ExpiresAtUtc = clock.GetUtcNow() + TuvimaSocialTickets.Lifetime,
            Caps = Caps,
        });
    }

    public Task<WatchTogetherCall<bool>> RemoveTuvimaIdAsync(RequestAuthority caller, Guid profileId, CancellationToken ct) =>
        ModerateAsync(caller, profileId, undo: false, ct);

    public Task<WatchTogetherCall<bool>> UndoRemoveTuvimaIdAsync(RequestAuthority caller, Guid profileId, CancellationToken ct) =>
        ModerateAsync(caller, profileId, undo: true, ct);

    private async Task<WatchTogetherCall<bool>> ModerateAsync(RequestAuthority caller, Guid profileId, bool undo, CancellationToken ct)
    {
        if (ActiveProfile(caller) is null)
        {
            return WatchTogetherCall<bool>.Fail(NotSignedInFailure());
        }

        // The owner's tool: only an administrator, never a member, a parent or an app.
        if (!caller.IsEffectiveAdministrator)
        {
            return WatchTogetherCall<bool>.Fail(
                new WatchTogetherFailure(WatchTogetherRefusals.NotMember, "Only an administrator can remove someone from chat.", 403));
        }

        if (!social.IsConfigured)
        {
            return WatchTogetherCall<bool>.Fail(UnavailableFailure(null));
        }

        // The private id is looked up here and goes only to Tuvima Social; the app only ever names a profile.
        var login = await tuvimaId.FindForProfileAsync(profileId, ct).ConfigureAwait(false);
        if (login is null)
        {
            return WatchTogetherCall<bool>.Fail(
                new WatchTogetherFailure(WatchTogetherRefusals.NotFound, "That person is not signed in with a Tuvima ID, so they are not in chat.", 404));
        }

        var result = undo
            ? await social.UndoRemovePersonAsync(login.Subject, ct).ConfigureAwait(false)
            : await social.RemovePersonAsync(login.Subject, ct).ConfigureAwait(false);
        return result.IsOk ? WatchTogetherCall<bool>.Ok(true) : WatchTogetherCall<bool>.Fail(FromSocial(result, notFoundMeansNeverChatted: true));
    }

    private async Task<WatchTogetherChatStatusDto> StatusAsync(RequestAuthority caller, Guid profileId, Guid sessionId, CancellationToken ct)
    {
        // Not signed in with Tuvima ID: chat is not theirs to see, whatever the plan says (watch-together spec v5 D36). The answer says nothing else.
        if (!caller.SignedInWithTuvimaId)
        {
            return new WatchTogetherChatStatusDto { SessionId = sessionId, Available = false, On = false, Reason = WatchTogetherChatReasons.Hidden, Caps = Caps };
        }

        var on = rooms.IsOn(sessionId);
        var reason = await AvailabilityReasonAsync(ct).ConfigureAwait(false);
        string? heading = null;
        if (reason is null)
        {
            var read = await rooms.GetHeadingAsync(ct).ConfigureAwait(false);
            if (read.IsOk)
            {
                heading = read.Value;
            }
            else
            {
                reason = read.Outcome == TuvimaSocialOutcome.NotInPlan ? WatchTogetherChatReasons.NotInPlan : WatchTogetherChatReasons.Unavailable;
            }
        }

        var available = reason is null;
        if (available)
        {
            reason = await tuvimaId.FindForProfileAsync(profileId, ct).ConfigureAwait(false) is null
                ? WatchTogetherChatReasons.Hidden
                : on ? null : WatchTogetherChatReasons.Off;
        }

        return new WatchTogetherChatStatusDto
        {
            SessionId = sessionId,
            Available = available,
            On = available && on,
            Reason = reason,
            Heading = heading,
            Caps = Caps,
            TuvimaIdAddress = idConfiguration?.Current.IssuerOrNull()?.AbsoluteUri,
            TuvimaIdClientId = idConfiguration is { } c && c.Current.IsEnabled ? c.Current.ClientId : null,
        };
    }

    /// <summary>Null when chat can be offered (plan has chat, server linked, address set); otherwise the reason code.</summary>
    private async Task<string?> AvailabilityReasonAsync(CancellationToken ct)
    {
        if (!await plan.IsFeatureAvailableAsync(TuvimaIdPlanFeatures.WatchChat, ct).ConfigureAwait(false))
        {
            return WatchTogetherChatReasons.NotInPlan;
        }

        return social.IsConfigured ? null : WatchTogetherChatReasons.Unavailable;
    }

    private (Guid ProfileId, WatchTogetherFailure? Failure) Member(RequestAuthority caller, Guid sessionId)
    {
        if (ActiveProfile(caller) is not { } profileId)
        {
            return (Guid.Empty, NotSignedInFailure());
        }

        if (sessions.AssetOf(sessionId) is null)
        {
            return (profileId, NotFoundFailure());
        }

        return sessions.IsMember(sessionId, profileId)
            ? (profileId, null)
            : (profileId, new WatchTogetherFailure(WatchTogetherRefusals.NotMember, "You are not in that session.", 403));
    }

    private static Guid? ActiveProfile(RequestAuthority caller) =>
        caller.IsAuthenticated
        && caller.PrincipalKind is PrincipalKind.Human or PrincipalKind.DelegatedUserClient
        && caller.HasHumanContext
        && caller.AccountEnabled
        && caller.ActiveProfileInUserHousehold
            ? caller.ActiveProfileId
            : null;

    private static WatchTogetherFailure HiddenFailure() =>
        new(WatchTogetherChatErrors.Hidden, "Chat is not available.", 403);

    private static WatchTogetherFailure NotSignedInFailure() =>
        new(WatchTogetherRefusals.NotSignedIn, "Sign in as a person with a profile to watch together.", 403);

    private static WatchTogetherFailure NotFoundFailure() =>
        new(WatchTogetherRefusals.NotFound, "That session is not running any more.", 404);

    private static WatchTogetherFailure NotInPlanFailure() =>
        new(WatchTogetherChatErrors.NotInPlan, "Chat is not part of this server's plan.", 403);

    private static WatchTogetherFailure UnavailableFailure(TimeSpan? retryAfter) =>
        new(WatchTogetherChatErrors.Unavailable, "Chat is unavailable.", 503, retryAfter is { } wait ? (int)Math.Ceiling(wait.TotalSeconds) : null);

    /// <summary>What an answer from Tuvima Social means to the caller: busy or unreachable is "Chat is unavailable" (503, with Retry-After), too many rooms is a conflict.</summary>
    private static WatchTogetherFailure FromSocial(TuvimaSocialResult result, bool notFoundMeansNeverChatted = false) => result.Outcome switch
    {
        TuvimaSocialOutcome.NotInPlan => NotInPlanFailure(),
        TuvimaSocialOutcome.RoomLimit => new WatchTogetherFailure(
            WatchTogetherChatErrors.RoomLimit,
            result.Limit is { } limit ? $"This server already has {limit} chat rooms open." : "This server already has the most chat rooms open.",
            409),
        TuvimaSocialOutcome.NotFound when notFoundMeansNeverChatted =>
            new WatchTogetherFailure(WatchTogetherRefusals.NotFound, "That person has not chatted on this server.", 404),
        TuvimaSocialOutcome.SlowDown => UnavailableFailure(result.RetryAfter),
        _ => UnavailableFailure(null),
    };
}
