using System.Collections.Concurrent;
using MediaEngine.Application.WatchTogether;
using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Domain.Services;

namespace MediaEngine.Api.Services.WatchTogether;

/// <summary>
/// <see cref="IWatchTogetherSessionService"/>: rooms in a dictionary, each guarded by its own lock, nothing written anywhere (spec D4). It has
/// no database, file or cache dependency on purpose, so no session state can outlive the last person leaving. The Engine is the clock: it reads
/// time only from <see cref="TimeProvider"/>.
/// </summary>
public sealed class WatchTogetherSessionService(
    IWatchTogetherPublisher publisher,
    TimeProvider clock,
    IWatchTogetherAnnouncer announcer) : IWatchTogetherSessionService
{
    private const int MaxInvitesPerRoom = 50;

    /// <summary>A skip or speed change is announced to the outside at most this often per room; play and pause always are.</summary>
    private static readonly TimeSpan QuietChangeAnnounceInterval = TimeSpan.FromSeconds(10);

    private readonly IWatchTogetherAnnouncer _announcer = announcer;

    private readonly ConcurrentDictionary<Guid, WatchTogetherRoom> _rooms = new();

    public int ActiveSessionCount => _rooms.Count;

    public WatchTogetherResult<WatchTogetherSessionDto> Create(WatchTogetherPerson host, Guid assetId, bool hostOnlyControl, Guid? workId = null)
    {
        if (assetId == Guid.Empty || host.ProfileId == Guid.Empty)
        {
            return WatchTogetherResult<WatchTogetherSessionDto>.Fail(WatchTogetherOutcome.Invalid);
        }

        LeaveOtherRooms(host.ProfileId, except: null);
        var now = clock.GetUtcNow();
        var room = new WatchTogetherRoom(Guid.NewGuid(), assetId, hostOnlyControl, host, now, workId);
        _rooms[room.Id] = room;
        var snapshot = Snapshot(room, now);
        publisher.SessionChanged(snapshot);
        Announce(WatchTogetherAnnouncementEvents.Started, host, snapshot);
        return WatchTogetherResult<WatchTogetherSessionDto>.Ok(snapshot);
    }

    public WatchTogetherResult<WatchTogetherPendingInvite> Invite(Guid sessionId, Guid actorProfileId, Guid inviteeProfileId)
    {
        if (inviteeProfileId == Guid.Empty || !_rooms.TryGetValue(sessionId, out var room))
        {
            return WatchTogetherResult<WatchTogetherPendingInvite>.Fail(inviteeProfileId == Guid.Empty ? WatchTogetherOutcome.Invalid : WatchTogetherOutcome.NotFound);
        }

        WatchTogetherPendingInvite invite;
        var added = false;
        lock (room.Gate)
        {
            if (room.Ended)
            {
                return WatchTogetherResult<WatchTogetherPendingInvite>.Fail(WatchTogetherOutcome.NotFound);
            }

            if (room.Find(actorProfileId) is null)
            {
                return WatchTogetherResult<WatchTogetherPendingInvite>.Fail(WatchTogetherOutcome.NotMember);
            }

            if (room.HostOnlyControl && room.HostProfileId != actorProfileId)
            {
                return WatchTogetherResult<WatchTogetherPendingInvite>.Fail(WatchTogetherOutcome.HostOnly);
            }

            var now = clock.GetUtcNow();
            if (room.Find(inviteeProfileId) is null && !room.IsInvited(inviteeProfileId))
            {
                if (room.Invites.Count >= MaxInvitesPerRoom)
                {
                    return WatchTogetherResult<WatchTogetherPendingInvite>.Fail(WatchTogetherOutcome.Full);
                }

                room.AddInvite(inviteeProfileId, now);
                added = true;
            }

            invite = InviteFor(room, inviteeProfileId, now);
        }

        if (added)
        {
            publisher.Invited(inviteeProfileId, ToDto(invite));
        }


        return WatchTogetherResult<WatchTogetherPendingInvite>.Ok(invite);
    }

    public WatchTogetherResult<WatchTogetherSessionDto> Join(Guid sessionId, WatchTogetherPerson person)
    {
        if (!_rooms.TryGetValue(sessionId, out var room))
        {
            return WatchTogetherResult<WatchTogetherSessionDto>.Fail(WatchTogetherOutcome.NotFound);
        }

        // Leaving another room first takes that room's lock, so it is done before this room's lock is held (never two at once).
        LeaveOtherRooms(person.ProfileId, except: sessionId);

        WatchTogetherSessionDto snapshot;
        bool added;
        lock (room.Gate)
        {
            if (room.Ended)
            {
                return WatchTogetherResult<WatchTogetherSessionDto>.Fail(WatchTogetherOutcome.NotFound);
            }

            var now = clock.GetUtcNow();
            var existing = room.Find(person.ProfileId);
            if (existing is not null)
            {
                existing.LastSeen = now;
                return WatchTogetherResult<WatchTogetherSessionDto>.Ok(room.Snapshot(now));
            }

            if (!room.IsInvited(person.ProfileId))
            {
                return WatchTogetherResult<WatchTogetherSessionDto>.Fail(WatchTogetherOutcome.NotInvited);
            }

            if (room.Members.Count >= WatchTogetherSyncRules.MaxMembers)
            {
                return WatchTogetherResult<WatchTogetherSessionDto>.Fail(WatchTogetherOutcome.Full);
            }

            room.AddMember(person, now);
            snapshot = room.Snapshot(now);
            added = true;
        }

        if (added)
        {
            publisher.SessionChanged(snapshot);
            Announce(WatchTogetherAnnouncementEvents.Joined, person, snapshot);
        }

        return WatchTogetherResult<WatchTogetherSessionDto>.Ok(snapshot);
    }

    public void Decline(Guid sessionId, Guid profileId)
    {
        if (_rooms.TryGetValue(sessionId, out var room))
        {
            lock (room.Gate)
            {
                room.RemoveInvite(profileId);
            }
        }
    }

    public WatchTogetherResult<bool> Leave(Guid sessionId, Guid profileId)
    {
        if (!_rooms.TryGetValue(sessionId, out var room))
        {
            return WatchTogetherResult<bool>.Fail(WatchTogetherOutcome.NotFound);
        }

        return RemoveFromRoom(room, profileId, notifyLeaver: false)
            ? WatchTogetherResult<bool>.Ok(true)
            : WatchTogetherResult<bool>.Fail(WatchTogetherOutcome.NotMember);
    }

    public WatchTogetherResult<WatchTogetherSessionDto> Control(Guid sessionId, Guid profileId, WatchTogetherControlRequestDto request)
    {
        if (!_rooms.TryGetValue(sessionId, out var room))
        {
            return WatchTogetherResult<WatchTogetherSessionDto>.Fail(WatchTogetherOutcome.NotFound);
        }

        WatchTogetherSessionDto snapshot;
        WatchTogetherPerson actor;
        string? announcedAction = null;
        lock (room.Gate)
        {
            if (room.Ended)
            {
                return WatchTogetherResult<WatchTogetherSessionDto>.Fail(WatchTogetherOutcome.NotFound);
            }

            var member = room.Find(profileId);
            if (member is null)
            {
                return WatchTogetherResult<WatchTogetherSessionDto>.Fail(WatchTogetherOutcome.NotMember);
            }

            if (room.HostOnlyControl && room.HostProfileId != profileId)
            {
                return WatchTogetherResult<WatchTogetherSessionDto>.Fail(WatchTogetherOutcome.HostOnly);
            }

            var now = clock.GetUtcNow();
            member.LastSeen = now;
            actor = member.Person;
            // A wait that already ran its 10 seconds is over before the command is applied.
            room.ExpireWait(now);

            switch (request.Action)
            {
                case WatchTogetherControlActions.Pause:
                    room.Pause(member, now);
                    announcedAction = WatchTogetherAnnouncedActions.Pause;
                    break;
                case WatchTogetherControlActions.Play:
                    room.Play(member, now);
                    announcedAction = WatchTogetherAnnouncedActions.Play;
                    break;
                case WatchTogetherControlActions.Seek:
                    if (request.PositionSeconds is not { } position || !double.IsFinite(position) || position < 0)
                    {
                        return WatchTogetherResult<WatchTogetherSessionDto>.Fail(WatchTogetherOutcome.Invalid);
                    }

                    room.Seek(member, position, now);
                    announcedAction = QuietChangeDue(room, now) ? WatchTogetherAnnouncedActions.Seek : null;
                    break;
                case WatchTogetherControlActions.Speed:
                    if (request.Rate is not { } rate || !PlaybackRatePolicy.IsValid(rate))
                    {
                        return WatchTogetherResult<WatchTogetherSessionDto>.Fail(WatchTogetherOutcome.Invalid);
                    }

                    room.SetRate(member, rate, now);
                    announcedAction = QuietChangeDue(room, now) ? WatchTogetherAnnouncedActions.Speed : null;
                    break;
                default:
                    return WatchTogetherResult<WatchTogetherSessionDto>.Fail(WatchTogetherOutcome.Invalid);
            }

            snapshot = room.Snapshot(now);
        }

        publisher.SessionChanged(snapshot);
        if (announcedAction is not null)
        {
            Announce(WatchTogetherAnnouncementEvents.PlaybackChanged, actor, snapshot, announcedAction);
        }

        return WatchTogetherResult<WatchTogetherSessionDto>.Ok(snapshot);
    }

    public WatchTogetherResult<WatchTogetherSessionDto> ChangeTitle(
        Guid sessionId, Guid actorProfileId, Guid assetId, IReadOnlyCollection<Guid> removeProfileIds, Guid? workId = null)
    {
        if (assetId == Guid.Empty)
        {
            return WatchTogetherResult<WatchTogetherSessionDto>.Fail(WatchTogetherOutcome.Invalid);
        }

        if (!_rooms.TryGetValue(sessionId, out var room))
        {
            return WatchTogetherResult<WatchTogetherSessionDto>.Fail(WatchTogetherOutcome.NotFound);
        }

        WatchTogetherSessionDto snapshot;
        WatchTogetherPerson actorPerson;
        var removed = new List<(Guid ProfileId, WatchTogetherEndedDto Note)>();
        var removedPeople = new List<WatchTogetherPerson>();
        lock (room.Gate)
        {
            if (room.Ended)
            {
                return WatchTogetherResult<WatchTogetherSessionDto>.Fail(WatchTogetherOutcome.NotFound);
            }

            var actor = room.Find(actorProfileId);
            if (actor is null)
            {
                return WatchTogetherResult<WatchTogetherSessionDto>.Fail(WatchTogetherOutcome.NotMember);
            }

            if (room.HostOnlyControl && room.HostProfileId != actorProfileId)
            {
                return WatchTogetherResult<WatchTogetherSessionDto>.Fail(WatchTogetherOutcome.HostOnly);
            }

            // The person asking must be able to watch it themselves; the caller checked, and a person is never removed by their own request.
            var now = clock.GetUtcNow();
            foreach (var profileId in removeProfileIds.Where(id => id != actorProfileId))
            {
                if (room.Find(profileId) is { } leaving)
                {
                    removedPeople.Add(leaving.Person);
                    room.RemoveMember(profileId, now);
                    removed.Add((profileId, new WatchTogetherEndedDto
                    {
                        SessionId = sessionId,
                        Reason = WatchTogetherEndReasons.Removed,
                        Message = "You cannot watch the next title, so you left the session.",
                    }));
                }
            }

            actor.LastSeen = now;
            actorPerson = actor.Person;
            room.ChangeTitle(actor, assetId, now, workId);
            snapshot = room.Snapshot(now);
        }

        foreach (var (profileId, note) in removed)
        {
            publisher.MemberRemoved(sessionId, profileId, note);
        }

        publisher.SessionChanged(snapshot);
        foreach (var person in removedPeople)
        {
            Announce(WatchTogetherAnnouncementEvents.Left, person, snapshot);
        }

        Announce(WatchTogetherAnnouncementEvents.PlaybackChanged, actorPerson, snapshot, WatchTogetherAnnouncedActions.ChangeTitle);
        return WatchTogetherResult<WatchTogetherSessionDto>.Ok(snapshot);
    }

    public WatchTogetherResult<WatchTogetherSyncAdviceDto> Report(Guid sessionId, Guid profileId, WatchTogetherReportDto report)
    {
        if (!double.IsFinite(report.PositionSeconds) || report.PositionSeconds < 0)
        {
            return WatchTogetherResult<WatchTogetherSyncAdviceDto>.Fail(WatchTogetherOutcome.Invalid);
        }

        if (!_rooms.TryGetValue(sessionId, out var room))
        {
            return WatchTogetherResult<WatchTogetherSyncAdviceDto>.Fail(WatchTogetherOutcome.NotFound);
        }

        WatchTogetherSyncAdviceDto advice;
        WatchTogetherSessionDto? changed = null;
        lock (room.Gate)
        {
            if (room.Ended)
            {
                return WatchTogetherResult<WatchTogetherSyncAdviceDto>.Fail(WatchTogetherOutcome.NotFound);
            }

            var member = room.Find(profileId);
            if (member is null)
            {
                return WatchTogetherResult<WatchTogetherSyncAdviceDto>.Fail(WatchTogetherOutcome.NotMember);
            }

            var now = clock.GetUtcNow();
            if (room.NoteReport(member, report.PositionSeconds, report.IsBuffering, now))
            {
                changed = room.Snapshot(now);
            }

            var decision = WatchTogetherSyncPlanner.Plan(
                room.State, room.PositionAt(now), room.Rate, report.PositionSeconds, member.NudgeSince, now);
            member.NudgeSince = decision.NudgeSince;
            advice = new WatchTogetherSyncAdviceDto
            {
                Action = decision.Action,
                TargetPositionSeconds = decision.TargetPositionSeconds,
                SpeedFactor = decision.SpeedFactor,
                DriftSeconds = decision.DriftSeconds,
                ShowCatchingUp = decision.ShowCatchingUp,
                SuggestLowerQuality = member.IsBehind,
                State = room.State,
                Rate = room.Rate,
                Version = room.Version,
            };
        }

        if (changed is not null)
        {
            publisher.SessionChanged(changed);
        }

        return WatchTogetherResult<WatchTogetherSyncAdviceDto>.Ok(advice);
    }

    public WatchTogetherResult<WatchTogetherSessionDto> Get(Guid sessionId, Guid profileId)
    {
        if (!_rooms.TryGetValue(sessionId, out var room))
        {
            return WatchTogetherResult<WatchTogetherSessionDto>.Fail(WatchTogetherOutcome.NotFound);
        }

        lock (room.Gate)
        {
            if (room.Ended)
            {
                return WatchTogetherResult<WatchTogetherSessionDto>.Fail(WatchTogetherOutcome.NotFound);
            }

            var member = room.Find(profileId);
            if (member is null)
            {
                return WatchTogetherResult<WatchTogetherSessionDto>.Fail(WatchTogetherOutcome.NotMember);
            }

            var now = clock.GetUtcNow();
            member.LastSeen = now;
            return WatchTogetherResult<WatchTogetherSessionDto>.Ok(room.Snapshot(now));
        }
    }

    public IReadOnlyList<WatchTogetherPerson> MembersOf(Guid sessionId)
    {
        if (!_rooms.TryGetValue(sessionId, out var room))
        {
            return [];
        }

        lock (room.Gate)
        {
            return room.Ended ? [] : room.Members.Select(member => member.Person).ToArray();
        }
    }

    public Guid? AssetOf(Guid sessionId)
    {
        if (!_rooms.TryGetValue(sessionId, out var room))
        {
            return null;
        }

        lock (room.Gate)
        {
            return room.Ended ? null : room.AssetId;
        }
    }

    public IReadOnlyList<WatchTogetherPendingInvite> InvitesFor(Guid profileId)
    {
        var found = new List<WatchTogetherPendingInvite>();
        foreach (var room in _rooms.Values)
        {
            lock (room.Gate)
            {
                if (!room.Ended && room.IsInvited(profileId))
                {
                    found.Add(InviteFor(room, profileId, clock.GetUtcNow()));
                }
            }
        }

        return found.OrderByDescending(invite => invite.InvitedAtUtc).ToArray();
    }

    public bool IsMember(Guid sessionId, Guid profileId)
    {
        if (!_rooms.TryGetValue(sessionId, out var room))
        {
            return false;
        }

        lock (room.Gate)
        {
            return !room.Ended && room.Find(profileId) is not null;
        }
    }

    public void Sweep()
    {
        foreach (var room in _rooms.Values)
        {
            SweepRoom(room);
        }
    }

    private void SweepRoom(WatchTogetherRoom room)
    {
        var stale = new List<Guid>();
        WatchTogetherSessionDto? changed = null;
        lock (room.Gate)
        {
            if (room.Ended)
            {
                return;
            }

            var now = clock.GetUtcNow();
            var waitEnded = room.ExpireWait(now);
            stale.AddRange(room.Members
                .Where(member => now - member.LastSeen >= WatchTogetherSyncRules.StaleAfter)
                .Select(member => member.Person.ProfileId));
            if (waitEnded && stale.Count == 0)
            {
                changed = room.Snapshot(now);
            }
        }

        if (changed is not null)
        {
            publisher.SessionChanged(changed);
        }

        foreach (var profileId in stale)
        {
            RemoveFromRoom(room, profileId, notifyLeaver: true, idle: true);
        }
    }

    /// <summary>Takes one person out of a room and publishes what that changed. Returns false when they were not in it.</summary>
    private bool RemoveFromRoom(WatchTogetherRoom room, Guid profileId, bool notifyLeaver, bool idle = false)
    {
        WatchTogetherSessionDto? snapshot = null;
        WatchTogetherEndedDto? ended = null;
        WatchTogetherPerson leaver;
        Guid assetId;
        lock (room.Gate)
        {
            if (room.Ended || room.Find(profileId) is not { } leaving)
            {
                return false;
            }

            leaver = leaving.Person;
            assetId = room.AssetId;
            var now = clock.GetUtcNow();
            var endReason = room.RemoveMember(profileId, now);
            if (endReason is null)
            {
                snapshot = room.Snapshot(now);
            }
            else
            {
                room.Ended = true;
                _rooms.TryRemove(new KeyValuePair<Guid, WatchTogetherRoom>(room.Id, room));
                var reason = idle && endReason == WatchTogetherEndReasons.EveryoneLeft ? WatchTogetherEndReasons.Idle : endReason;
                ended = new WatchTogetherEndedDto
                {
                    SessionId = room.Id,
                    Reason = reason,
                    Message = EndMessage(reason),
                };
            }
        }

        publisher.MemberRemoved(
            room.Id,
            profileId,
            notifyLeaver
                ? new WatchTogetherEndedDto
                {
                    SessionId = room.Id,
                    Reason = WatchTogetherEndReasons.Idle,
                    Message = "You were disconnected from the session.",
                }
                : null);
        if (snapshot is not null)
        {
            publisher.SessionChanged(snapshot);
            Announce(WatchTogetherAnnouncementEvents.Left, leaver, snapshot);
        }

        if (ended is not null)
        {
            publisher.SessionEnded(ended);
            _announcer.Announce(new WatchTogetherAnnouncement(
                WatchTogetherAnnouncementEvents.Ended,
                ended.SessionId,
                new WatchTogetherAnnouncedPerson(leaver.ProfileId, leaver.DisplayName),
                [],
                assetId,
                Reason: ended.Reason));
        }

        return true;
    }

    private void LeaveOtherRooms(Guid profileId, Guid? except)
    {
        foreach (var room in _rooms.Values)
        {
            if (room.Id != except)
            {
                RemoveFromRoom(room, profileId, notifyLeaver: false);
            }
        }
    }

    /// <summary>True when a skip or speed change may be announced now (and notes that it was), so a burst of skips is announced once.</summary>
    private static bool QuietChangeDue(WatchTogetherRoom room, DateTimeOffset now)
    {
        if (room.LastQuietChangeAnnouncedAt is { } last && now - last < QuietChangeAnnounceInterval)
        {
            return false;
        }

        room.LastQuietChangeAnnouncedAt = now;
        return true;
    }

    /// <summary>Hands the outside the news of one change. Names only: the room holds nothing else to say, and the announcer never throws.</summary>
    private void Announce(string eventType, WatchTogetherPerson actor, WatchTogetherSessionDto snapshot, string? action = null) =>
        _announcer.Announce(new WatchTogetherAnnouncement(
            eventType,
            snapshot.SessionId,
            new WatchTogetherAnnouncedPerson(actor.ProfileId, actor.DisplayName),
            [.. snapshot.Members.Select(member => new WatchTogetherAnnouncedPerson(member.ProfileId, member.DisplayName))],
            snapshot.AssetId,
            action));

    private WatchTogetherSessionDto Snapshot(WatchTogetherRoom room, DateTimeOffset now)
    {
        lock (room.Gate)
        {
            return room.Snapshot(now);
        }
    }

    private static WatchTogetherPendingInvite InviteFor(WatchTogetherRoom room, Guid inviteeProfileId, DateTimeOffset fallbackNow)
    {
        var host = room.Find(room.HostProfileId)?.Person.DisplayName ?? string.Empty;
        var invitedAt = room.Invites.FirstOrDefault(invite => invite.ProfileId == inviteeProfileId)?.InvitedAt ?? fallbackNow;
        return new WatchTogetherPendingInvite(room.Id, room.AssetId, host, invitedAt, room.WorkId);
    }

    private static WatchTogetherInviteDto ToDto(WatchTogetherPendingInvite invite) => new()
    {
        SessionId = invite.SessionId,
        AssetId = invite.AssetId,
        WorkId = invite.WorkId,
        HostDisplayName = invite.HostDisplayName,
        InvitedAtUtc = invite.InvitedAtUtc,
    };

    private static string EndMessage(string reason) => reason switch
    {
        WatchTogetherEndReasons.HostLeft => "The host left, and only the host could control this session, so it ended.",
        WatchTogetherEndReasons.Idle => "Nobody was connected any more, so the session ended.",
        _ => "Everyone has left, so the session ended.",
    };
}
