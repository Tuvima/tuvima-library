using MediaEngine.Contracts.WatchTogether;

namespace MediaEngine.Api.Services.WatchTogether;

/// <summary>A person in (or invited to) a room. The Engine keeps only what the strip of avatars needs: who they are, never what they watched before.</summary>
public sealed record WatchTogetherPerson(Guid ProfileId, Guid AccountId, string DisplayName, string? AvatarColor);

/// <summary>
/// One room, held in memory only (watch-together spec D4): the title, the position, the play state and who is in. Nothing here is written
/// anywhere, and the whole object is dropped the moment the last member leaves. Not thread-safe by itself: the session service holds
/// <see cref="Gate"/> around every call.
/// </summary>
internal sealed class WatchTogetherRoom
{
    internal sealed class Member(WatchTogetherPerson person, DateTimeOffset joinedAt)
    {
        public WatchTogetherPerson Person { get; } = person;
        public DateTimeOffset JoinedAt { get; } = joinedAt;
        public DateTimeOffset LastSeen { get; set; } = joinedAt;
        public bool IsBuffering { get; set; }

        /// <summary>The room stopped waiting for this member; they are excluded from waits until they are back in step.</summary>
        public bool IsBehind { get; set; }
        public DateTimeOffset? NudgeSince { get; set; }
    }

    internal sealed record Invite(Guid ProfileId, DateTimeOffset InvitedAt);

    private readonly List<Member> _members = [];
    private readonly Dictionary<Guid, Invite> _invites = [];

    public WatchTogetherRoom(Guid id, Guid assetId, bool hostOnlyControl, WatchTogetherPerson host, DateTimeOffset now, Guid? workId = null)
    {
        Id = id;
        AssetId = assetId;
        WorkId = workId;
        HostOnlyControl = hostOnlyControl;
        HostProfileId = host.ProfileId;
        _members.Add(new Member(host, now));
        AnchorTime = now;
    }

    public object Gate { get; } = new();
    public Guid Id { get; }
    public Guid AssetId { get; private set; }
    public Guid? WorkId { get; private set; }
    public bool HostOnlyControl { get; }
    public Guid HostProfileId { get; private set; }
    public bool Ended { get; set; }
    public string State { get; private set; } = WatchTogetherPlayStates.Paused;
    public double AnchorPosition { get; private set; }
    public DateTimeOffset AnchorTime { get; private set; }
    public double Rate { get; private set; } = 1d;
    public long Version { get; private set; } = 1;
    public Guid? WaitingFor { get; private set; }
    public DateTimeOffset WaitingSince { get; private set; }
    public WatchTogetherLastActionDto? LastAction { get; private set; }

    /// <summary>When a skip or speed change was last announced to the outside, so a burst of skips is announced once (spec v2 D14).</summary>
    public DateTimeOffset? LastQuietChangeAnnouncedAt { get; set; }

    public IReadOnlyList<Member> Members => _members;
    public IReadOnlyCollection<Invite> Invites => _invites.Values;

    public Member? Find(Guid profileId) => _members.FirstOrDefault(member => member.Person.ProfileId == profileId);

    public bool IsInvited(Guid profileId) => _invites.ContainsKey(profileId);

    public bool AddInvite(Guid profileId, DateTimeOffset now) => _invites.TryAdd(profileId, new Invite(profileId, now));

    public bool RemoveInvite(Guid profileId) => _invites.Remove(profileId);

    public Member AddMember(WatchTogetherPerson person, DateTimeOffset now)
    {
        _invites.Remove(person.ProfileId);
        var member = new Member(person, now);
        _members.Add(member);
        Version++;
        return member;
    }

    /// <summary>Where the room is at <paramref name="now"/>, by the Engine's clock. Only a playing room moves.</summary>
    public double PositionAt(DateTimeOffset now) =>
        string.Equals(State, WatchTogetherPlayStates.Playing, StringComparison.Ordinal)
            ? AnchorPosition + Math.Max(0d, (now - AnchorTime).TotalSeconds) * Rate
            : AnchorPosition;

    /// <summary>Ends a wait that has run its 10 seconds (D9). Returns true when the room changed.</summary>
    public bool ExpireWait(DateTimeOffset now)
    {
        if (WaitingFor is not { } waitedOn || now - WaitingSince < WatchTogetherSyncRules.MaxWait)
        {
            return false;
        }

        var slow = Find(waitedOn);
        if (slow is not null)
        {
            slow.IsBehind = true;
        }

        Resume(now);
        Version++;
        return true;
    }

    /// <summary>Notes a member's report. Returns true when the room (not just that member's advice) changed.</summary>
    public bool NoteReport(Member member, double positionSeconds, bool isBuffering, DateTimeOffset now)
    {
        member.LastSeen = now;
        var changed = ExpireWait(now);

        if (isBuffering != member.IsBuffering)
        {
            member.IsBuffering = isBuffering;
            changed = true;
        }

        if (isBuffering
            && !member.IsBehind
            && string.Equals(State, WatchTogetherPlayStates.Playing, StringComparison.Ordinal))
        {
            AnchorPosition = PositionAt(now);
            AnchorTime = now;
            State = WatchTogetherPlayStates.Waiting;
            WaitingFor = member.Person.ProfileId;
            WaitingSince = now;
            changed = true;
        }
        else if (!isBuffering && WaitingFor == member.Person.ProfileId)
        {
            Resume(now);
            changed = true;
        }

        // A member who was let go of is back in step again once they play within tolerance of the room.
        if (member.IsBehind
            && !isBuffering
            && string.Equals(State, WatchTogetherPlayStates.Playing, StringComparison.Ordinal)
            && Math.Abs(positionSeconds - PositionAt(now)) <= WatchTogetherSyncRules.ToleranceSeconds)
        {
            member.IsBehind = false;
            changed = true;
        }

        if (changed)
        {
            Version++;
        }

        return changed;
    }

    public void Pause(Member actor, DateTimeOffset now)
    {
        if (string.Equals(State, WatchTogetherPlayStates.Paused, StringComparison.Ordinal))
        {
            return;
        }

        AnchorPosition = PositionAt(now);
        AnchorTime = now;
        State = WatchTogetherPlayStates.Paused;
        WaitingFor = null;
        Touched(actor, WatchTogetherControlActions.Pause, now);
    }

    public void Play(Member actor, DateTimeOffset now)
    {
        if (!string.Equals(State, WatchTogetherPlayStates.Paused, StringComparison.Ordinal))
        {
            return;
        }

        AnchorTime = now;
        State = WatchTogetherPlayStates.Playing;
        Touched(actor, WatchTogetherControlActions.Play, now);
    }

    public void Seek(Member actor, double positionSeconds, DateTimeOffset now)
    {
        AnchorPosition = positionSeconds;
        AnchorTime = now;
        Touched(actor, WatchTogetherControlActions.Seek, now);
    }

    public void SetRate(Member actor, double rate, DateTimeOffset now)
    {
        AnchorPosition = PositionAt(now);
        AnchorTime = now;
        Rate = rate;
        Touched(actor, WatchTogetherControlActions.Speed, now);
    }

    /// <summary>The chosen episode (or next title) changed: everyone starts it from the beginning, together.</summary>
    public void ChangeTitle(Member actor, Guid assetId, DateTimeOffset now, Guid? workId = null)
    {
        AssetId = assetId;
        WorkId = workId;
        AnchorPosition = 0d;
        AnchorTime = now;
        State = WatchTogetherPlayStates.Playing;
        WaitingFor = null;
        foreach (var member in _members)
        {
            member.IsBuffering = false;
            member.IsBehind = false;
            member.NudgeSince = null;
        }

        Touched(actor, WatchTogetherControlActions.ChangeTitle, now);
    }

    /// <summary>
    /// Takes one member out. Returns how the room ends, or null when it carries on: it ends when nobody is left, or when the host leaves a
    /// room only the host could control (spec section 4). In a shared-control room the longest-standing member becomes the host.
    /// </summary>
    public string? RemoveMember(Guid profileId, DateTimeOffset now)
    {
        var member = Find(profileId);
        if (member is null)
        {
            return null;
        }

        _members.Remove(member);
        Version++;
        if (_members.Count == 0)
        {
            return WatchTogetherEndReasons.EveryoneLeft;
        }

        if (HostProfileId == profileId)
        {
            if (HostOnlyControl)
            {
                return WatchTogetherEndReasons.HostLeft;
            }

            HostProfileId = _members.OrderBy(m => m.JoinedAt).First().Person.ProfileId;
        }

        if (WaitingFor == profileId)
        {
            Resume(now);
        }

        return null;
    }

    public WatchTogetherSessionDto Snapshot(DateTimeOffset now) => new()
    {
        SessionId = Id,
        AssetId = AssetId,
        WorkId = WorkId,
        State = State,
        PositionSeconds = PositionAt(now),
        Rate = Rate,
        ServerTimeUtc = now,
        Version = Version,
        HostOnlyControl = HostOnlyControl,
        WaitingForProfileId = WaitingFor,
        LastAction = LastAction,
        Members = _members
            .OrderBy(member => member.JoinedAt)
            .Select(member => new WatchTogetherMemberDto
            {
                ProfileId = member.Person.ProfileId,
                DisplayName = member.Person.DisplayName,
                AvatarColor = member.Person.AvatarColor,
                IsHost = member.Person.ProfileId == HostProfileId,
                IsBuffering = member.IsBuffering,
                IsBehind = member.IsBehind,
            })
            .ToArray(),
    };

    private void Resume(DateTimeOffset now)
    {
        // The wait did not count as watching time: the room carries on from where it was held.
        AnchorTime = now;
        State = WatchTogetherPlayStates.Playing;
        WaitingFor = null;
    }

    private void Touched(Member actor, string action, DateTimeOffset now)
    {
        LastAction = new WatchTogetherLastActionDto
        {
            ProfileId = actor.Person.ProfileId,
            DisplayName = actor.Person.DisplayName,
            Action = action,
            AtUtc = now,
        };
        Version++;
    }
}

/// <summary>Why a room ended.</summary>
public static class WatchTogetherEndReasons
{
    public const string EveryoneLeft = "everyone-left";
    public const string HostLeft = "host-left";
    public const string Idle = "idle";

    /// <summary>Said only to one person taken out of a room that carries on (they may not watch its next title).</summary>
    public const string Removed = "removed";
}
