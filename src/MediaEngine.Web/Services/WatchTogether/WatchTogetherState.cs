using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Web.Services.Integration;

namespace MediaEngine.Web.Services.WatchTogether;

/// <summary>
/// The one Watch Together room this Dashboard is in, and the invitations waiting for the person (watch-together spec, sections 4 and 5).
/// Scoped to the circuit. It holds nothing the Engine does not: the room is the Engine's, kept in memory only while people are in it, and this is
/// the Dashboard's picture of it. The live channel pushes changes; every report also brings the room's version, so a missed push is caught
/// within a couple of seconds. Everything the person reads here is a plain sentence: no codes, no toasts.
/// </summary>
public sealed class WatchTogetherState : IDisposable
{
    /// <summary>"Maya paused" stays on screen this long (spec section 4).</summary>
    public static readonly TimeSpan ActionLabelShown = TimeSpan.FromSeconds(3);

    private readonly IEngineApiClient _api;
    private readonly IWatchTogetherLiveSource _live;
    private readonly IActiveProfileAccessor? _profile;
    private readonly TimeProvider _clock;
    private readonly List<WatchTogetherInviteDto> _invites = [];
    private ITimer? _labelTimer;
    private Guid? _sessionProfileId;
    private string? _lastActionKey;
    private DateTimeOffset _actionShownUntil = DateTimeOffset.MinValue;
    private bool _disposed;

    public WatchTogetherState(IEngineApiClient api, IWatchTogetherLiveSource live, IActiveProfileAccessor? profile = null, TimeProvider? clock = null)
    {
        _api = api;
        _live = live;
        _profile = profile;
        _clock = clock ?? TimeProvider.System;
        _live.SessionChanged += HandleSessionChanged;
        _live.SessionEnded += HandleSessionEnded;
        _live.Invited += HandleInvited;
        _live.Connected += HandleConnected;
    }

    /// <summary>The room this person is in, or null.</summary>
    public WatchTogetherSessionDto? Session { get; private set; }

    /// <summary>Invitations waiting for this person, newest first.</summary>
    public IReadOnlyList<WatchTogetherInviteDto> Invites => _invites;

    /// <summary>One plain sentence about what just happened that the person should read (a refusal, a room that ended). Cleared with <see cref="ClearNotice"/>.</summary>
    public string? Notice { get; private set; }

    /// <summary>True while this player is more than three seconds out and the room is quietly catching it up (spec section 4: "Catching up").</summary>
    public bool CatchingUp { get; private set; }

    /// <summary>True when the room stopped waiting for this person's slow connection (spec D9): they get a plain note, and the others carry on.</summary>
    public bool SuggestLowerQuality { get; private set; }

    public bool InSession => Session is not null;

    public Guid? ActiveProfileId => _profile?.ProfileId;

    public bool IsHost => Session is { } room && room.Members.Any(member => member.ProfileId == ActiveProfileId && member.IsHost);

    /// <summary>Raised on every change a screen should redraw for.</summary>
    public event Action? Changed;

    /// <summary>"Maya paused", "Jordan jumped", for three seconds after it happened; null the rest of the time.</summary>
    public string? ActionLabel
    {
        get
        {
            if (Session?.LastAction is not { } action || _clock.GetUtcNow() >= _actionShownUntil)
            {
                return null;
            }

            var who = string.IsNullOrWhiteSpace(action.DisplayName) ? "Someone" : action.DisplayName;
            return action.Action switch
            {
                WatchTogetherControlActions.Pause => $"{who} paused",
                WatchTogetherControlActions.Play => $"{who} pressed play",
                WatchTogetherControlActions.Seek => $"{who} jumped to another place",
                WatchTogetherControlActions.Speed => $"{who} changed the speed",
                WatchTogetherControlActions.ChangeTitle => $"{who} chose something else to watch",
                _ => null,
            };
        }
    }

    /// <summary>Say one plain sentence in place (a title that cannot be watched together, for example). It stays until the person closes it.</summary>
    public void Say(string sentence)
    {
        Notice = sentence;
        RaiseChanged();
    }

    public void ClearNotice()
    {
        if (Notice is null)
        {
            return;
        }

        Notice = null;
        RaiseChanged();
    }

    // -- Starting, joining, leaving ------------------------------------------------------------------------------------

    public async Task<WatchTogetherOutcome<WatchTogetherStartResultDto>> StartAsync(
        Guid assetId, Guid? workId, bool hostOnlyControl, IReadOnlyList<Guid> inviteProfileIds, CancellationToken ct = default)
    {
        var outcome = await _api.StartWatchTogetherAsync(new WatchTogetherStartRequestDto
        {
            AssetId = assetId,
            WorkId = workId,
            HostOnlyControl = hostOnlyControl,
            InviteProfileIds = inviteProfileIds,
        }, ct);
        if (outcome.IsOk && outcome.Value is { } started)
        {
            await EnterAsync(started.Session, ct);
        }

        return outcome;
    }

    public async Task<WatchTogetherOutcome<WatchTogetherInviteResultDto>> InviteMoreAsync(IReadOnlyList<Guid> profileIds, CancellationToken ct = default)
    {
        if (Session is not { } room)
        {
            return WatchTogetherOutcome<WatchTogetherInviteResultDto>.Refused(WatchTogetherRefusals.NotFound, "You are not in a session.");
        }

        return await _api.InviteToWatchTogetherAsync(room.SessionId, new WatchTogetherInviteRequestDto { ProfileIds = profileIds }, ct);
    }

    public async Task<WatchTogetherOutcome<WatchTogetherSessionDto>> JoinAsync(WatchTogetherInviteDto invite, CancellationToken ct = default)
    {
        var outcome = await _api.JoinWatchTogetherAsync(invite.SessionId, ct);
        if (outcome.IsOk && outcome.Value is { } room)
        {
            RemoveInvite(invite.SessionId);
            await EnterAsync(room, ct);
        }
        else
        {
            // "You can't watch this title", "Ask a parent", "Not set up for away": the Engine's own sentence, in place.
            if (outcome.Code is WatchTogetherRefusals.NotFound or WatchTogetherRefusals.NotInvited)
            {
                RemoveInvite(invite.SessionId);
            }

            Notice = outcome.Message;
            RaiseChanged();
        }

        return outcome;
    }

    public async Task DeclineAsync(WatchTogetherInviteDto invite, CancellationToken ct = default)
    {
        RemoveInvite(invite.SessionId);
        RaiseChanged();
        // A decline the Engine did not hear only leaves the invitation to expire with the room; nothing for the person to do.
        _ = await _api.DeclineWatchTogetherAsync(invite.SessionId, ct);
    }

    public async Task LeaveAsync(CancellationToken ct = default)
    {
        if (Session is not { } room)
        {
            return;
        }

        // Leave on this side whatever the Engine answers: a room that cannot be reached drops a silent member by itself.
        Clear(null);
        _ = await _api.LeaveWatchTogetherAsync(room.SessionId, ct);
    }

    // -- In the room ---------------------------------------------------------------------------------------------------

    /// <summary>Tell the room what this person did (pause, play, seek, speed) or that they chose another title.</summary>
    public async Task<WatchTogetherOutcome<WatchTogetherSessionDto>> ControlAsync(
        string action, double? positionSeconds = null, double? rate = null, Guid? assetId = null, Guid? workId = null, CancellationToken ct = default)
    {
        if (Session is not { } room)
        {
            return WatchTogetherOutcome<WatchTogetherSessionDto>.Refused(WatchTogetherRefusals.NotFound, "You are not in a session.");
        }

        var outcome = await _api.ControlWatchTogetherAsync(room.SessionId, new WatchTogetherControlRequestDto
        {
            Action = action,
            PositionSeconds = positionSeconds,
            Rate = rate,
            AssetId = assetId,
            WorkId = workId,
        }, ct);
        if (outcome.IsOk && outcome.Value is { } changed)
        {
            Apply(changed, force: true);
        }
        else
        {
            AfterRefusal(room.SessionId, outcome.Code, outcome.Message);
        }

        return outcome;
    }

    /// <summary>
    /// This player's position. Returns what the player should do to stay in step, or null when there is nothing to do or the room is gone. When
    /// the answer shows the room moved on (its version is newer than ours), the room is read again so the strip and the title follow.
    /// </summary>
    public async Task<WatchTogetherSyncAdviceDto?> ReportAsync(double positionSeconds, bool isBuffering, CancellationToken ct = default)
    {
        if (Session is not { } room)
        {
            return null;
        }

        var outcome = await _api.ReportWatchTogetherAsync(room.SessionId, new WatchTogetherReportDto
        {
            PositionSeconds = Math.Max(0d, positionSeconds),
            IsBuffering = isBuffering,
        }, ct);
        if (!outcome.IsOk || outcome.Value is not { } advice)
        {
            AfterRefusal(room.SessionId, outcome.Code, outcome.Message);
            return null;
        }

        var changed = false;
        if (CatchingUp != advice.ShowCatchingUp)
        {
            CatchingUp = advice.ShowCatchingUp;
            changed = true;
        }

        if (SuggestLowerQuality != advice.SuggestLowerQuality)
        {
            SuggestLowerQuality = advice.SuggestLowerQuality;
            changed = true;
        }

        if (Session is { } current && current.SessionId == room.SessionId && advice.Version > current.Version)
        {
            var fresh = await _api.GetWatchTogetherSessionAsync(room.SessionId, ct);
            if (fresh.IsOk && fresh.Value is { } updated)
            {
                Apply(updated, force: false);
                changed = false;
            }
            else
            {
                AfterRefusal(room.SessionId, fresh.Code, fresh.Message);
            }
        }

        if (changed)
        {
            RaiseChanged();
        }

        return advice;
    }

    /// <summary>The person switched profile: a room belongs to the profile that joined it, so it is let go of here (the Engine drops a silent member itself).</summary>
    public void EnsureSameProfile()
    {
        if (Session is not null && _sessionProfileId is { } joined && ActiveProfileId is { } now && joined != now)
        {
            Clear(null);
        }
    }

    // -- Invitations ---------------------------------------------------------------------------------------------------

    public async Task RefreshInvitesAsync(CancellationToken ct = default)
    {
        var outcome = await _api.GetWatchTogetherInvitesAsync(ct);
        if (!outcome.IsOk || outcome.Value is not { } list)
        {
            return;
        }

        var wanted = list.Invites
            .Where(invite => Session is null || invite.SessionId != Session.SessionId)
            .OrderByDescending(invite => invite.InvitedAtUtc)
            .ToList();
        if (wanted.Select(invite => invite.SessionId).SequenceEqual(_invites.Select(invite => invite.SessionId)))
        {
            return;
        }

        _invites.Clear();
        _invites.AddRange(wanted);
        RaiseChanged();
    }

    // -- Live pushes ---------------------------------------------------------------------------------------------------

    private void HandleSessionChanged(WatchTogetherSessionDto session) => Apply(session, force: false);

    private void HandleSessionEnded(WatchTogetherEndedDto ended)
    {
        if (Session?.SessionId == ended.SessionId)
        {
            Clear(string.IsNullOrWhiteSpace(ended.Message) ? "The session ended." : ended.Message);
        }
        else if (RemoveInvite(ended.SessionId))
        {
            RaiseChanged();
        }
    }

    private void HandleInvited(WatchTogetherInviteDto invite)
    {
        if (Session?.SessionId == invite.SessionId)
        {
            return;
        }

        RemoveInvite(invite.SessionId);
        _invites.Insert(0, invite);
        RaiseChanged();
    }

    private void HandleConnected()
    {
        if (Session is { } room)
        {
            _ = _live.SubscribeAsync(room.SessionId);
        }
    }

    // -- Inside ----------------------------------------------------------------------------------------------------------

    private async Task EnterAsync(WatchTogetherSessionDto room, CancellationToken ct)
    {
        _sessionProfileId = ActiveProfileId;
        Notice = null;
        CatchingUp = false;
        SuggestLowerQuality = false;
        _lastActionKey = null;
        _actionShownUntil = DateTimeOffset.MinValue;
        Session = room;
        RemoveInvite(room.SessionId);
        RaiseChanged();
        _ = await _live.SubscribeAsync(room.SessionId, ct);
    }

    private void Apply(WatchTogetherSessionDto incoming, bool force)
    {
        if (Session is not { } current || current.SessionId != incoming.SessionId || (!force && incoming.Version < current.Version))
        {
            return;
        }

        Session = incoming;
        NoteAction(incoming.LastAction);
        RaiseChanged();
    }

    private void NoteAction(WatchTogetherLastActionDto? action)
    {
        if (action is null)
        {
            return;
        }

        var key = $"{action.ProfileId:N}|{action.Action}|{action.AtUtc.UtcTicks}";
        if (key == _lastActionKey)
        {
            return;
        }

        _lastActionKey = key;
        _actionShownUntil = _clock.GetUtcNow() + ActionLabelShown;
        _labelTimer?.Dispose();
        _labelTimer = _clock.CreateTimer(_ => { if (!_disposed) { RaiseChanged(); } }, null, ActionLabelShown + TimeSpan.FromMilliseconds(50), Timeout.InfiniteTimeSpan);
    }

    private void AfterRefusal(Guid sessionId, string? code, string message)
    {
        // A room that no longer knows this person is over for them; anything else (a host-only room, a hiccup) leaves them in it.
        if (code is WatchTogetherRefusals.NotMember or WatchTogetherRefusals.NotFound && Session?.SessionId == sessionId)
        {
            Clear("The session ended.");
        }
        else if (code is WatchTogetherRefusals.HostOnly or WatchTogetherRefusals.NoAccessToTitle or WatchTogetherRefusals.KidNotAllowed)
        {
            Notice = message;
            RaiseChanged();
        }
    }

    private void Clear(string? notice)
    {
        var room = Session;
        Session = null;
        _sessionProfileId = null;
        CatchingUp = false;
        SuggestLowerQuality = false;
        _lastActionKey = null;
        _actionShownUntil = DateTimeOffset.MinValue;
        Notice = notice;
        RaiseChanged();
        if (room is not null)
        {
            _ = _live.UnsubscribeAsync(room.SessionId);
        }
    }

    private bool RemoveInvite(Guid sessionId) => _invites.RemoveAll(invite => invite.SessionId == sessionId) > 0;

    private void RaiseChanged()
    {
        if (!_disposed)
        {
            Changed?.Invoke();
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _labelTimer?.Dispose();
        _live.SessionChanged -= HandleSessionChanged;
        _live.SessionEnded -= HandleSessionEnded;
        _live.Invited -= HandleInvited;
        _live.Connected -= HandleConnected;
    }
}
