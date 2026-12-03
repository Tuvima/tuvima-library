using System.Reflection;
using MediaEngine.Api.Services.WatchTogether;
using MediaEngine.Application.WatchTogether;
using MediaEngine.Contracts.WatchTogether;

namespace MediaEngine.Api.Tests;

public sealed class WatchTogetherSessionServiceTests
{
    private static readonly Guid Film = Guid.NewGuid();

    private readonly WatchTogetherClock _clock = new(new DateTimeOffset(2026, 12, 1, 20, 0, 0, TimeSpan.Zero));
    private readonly SpyWatchTogetherPublisher _publisher = new();
    private readonly WatchTogetherSessionService _sessions;
    private readonly WatchTogetherPerson _host = WatchTogetherPeople.Person("Host");
    private readonly WatchTogetherPerson _guest = WatchTogetherPeople.Person("Guest");
    private readonly WatchTogetherPerson _third = WatchTogetherPeople.Person("Third");

    public WatchTogetherSessionServiceTests() => _sessions = new WatchTogetherSessionService(_publisher, _clock, MediaEngine.Application.WatchTogether.NullWatchTogetherAnnouncer.Instance);

    private Guid Start(bool hostOnly = false, params WatchTogetherPerson[] others)
    {
        var id = _sessions.Create(_host, Film, hostOnly).Value!.SessionId;
        foreach (var person in others)
        {
            Assert.True(_sessions.Invite(id, _host.ProfileId, person.ProfileId).IsOk);
            Assert.True(_sessions.Join(id, person).IsOk);
        }

        return id;
    }

    private static WatchTogetherControlRequestDto Do(string action, double? position = null, double? rate = null) =>
        new() { Action = action, PositionSeconds = position, Rate = rate };

    [Fact]
    public void ANewRoom_HoldsOnlyTheTitlePositionStateAndWhoIsIn()
    {
        var room = _sessions.Create(_host, Film, hostOnlyControl: false).Value!;

        Assert.Equal(Film, room.AssetId);
        Assert.Equal(WatchTogetherPlayStates.Paused, room.State);
        Assert.Equal(0d, room.PositionSeconds);
        var member = Assert.Single(room.Members);
        Assert.True(member.IsHost);
        Assert.Equal("Host", member.DisplayName);
    }

    [Fact]
    public void AnyMemberMayPause_AndTheRoomSaysWhoDidIt()
    {
        var id = Start(false, _guest);
        _sessions.Control(id, _host.ProfileId, Do(WatchTogetherControlActions.Play));
        _clock.Advance(TimeSpan.FromSeconds(12));

        var paused = _sessions.Control(id, _guest.ProfileId, Do(WatchTogetherControlActions.Pause)).Value!;

        Assert.Equal(WatchTogetherPlayStates.Paused, paused.State);
        Assert.Equal(12d, paused.PositionSeconds, precision: 3);
        Assert.Equal("Guest", paused.LastAction!.DisplayName);
        Assert.Equal(_guest.ProfileId, paused.LastAction.ProfileId);
        _clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(12d, _sessions.Get(id, _host.ProfileId).Value!.PositionSeconds, precision: 3);
    }

    [Fact]
    public void InAHostOnlyRoom_OnlyTheHostMayControlOrInvite()
    {
        var id = Start(true, _guest);

        foreach (var action in new[] { WatchTogetherControlActions.Pause, WatchTogetherControlActions.Play })
        {
            Assert.Equal(WatchTogetherOutcome.HostOnly, _sessions.Control(id, _guest.ProfileId, Do(action)).Outcome);
        }

        Assert.Equal(WatchTogetherOutcome.HostOnly, _sessions.Control(id, _guest.ProfileId, Do(WatchTogetherControlActions.Seek, 50)).Outcome);
        Assert.Equal(WatchTogetherOutcome.HostOnly, _sessions.Control(id, _guest.ProfileId, Do(WatchTogetherControlActions.Speed, rate: 1.25)).Outcome);
        Assert.Equal(WatchTogetherOutcome.HostOnly, _sessions.ChangeTitle(id, _guest.ProfileId, Guid.NewGuid(), []).Outcome);
        Assert.Equal(WatchTogetherOutcome.HostOnly, _sessions.Invite(id, _guest.ProfileId, _third.ProfileId).Outcome);
        Assert.True(_sessions.Control(id, _host.ProfileId, Do(WatchTogetherControlActions.Play)).IsOk);
    }

    [Fact]
    public void ASeekOrSpeedChange_NeedsAValidNumber()
    {
        var id = Start();

        Assert.Equal(WatchTogetherOutcome.Invalid, _sessions.Control(id, _host.ProfileId, Do(WatchTogetherControlActions.Seek)).Outcome);
        Assert.Equal(WatchTogetherOutcome.Invalid, _sessions.Control(id, _host.ProfileId, Do(WatchTogetherControlActions.Seek, -1)).Outcome);
        Assert.Equal(WatchTogetherOutcome.Invalid, _sessions.Control(id, _host.ProfileId, Do(WatchTogetherControlActions.Seek, double.NaN)).Outcome);
        Assert.Equal(WatchTogetherOutcome.Invalid, _sessions.Control(id, _host.ProfileId, Do(WatchTogetherControlActions.Speed, rate: 9)).Outcome);
        Assert.Equal(WatchTogetherOutcome.Invalid, _sessions.Control(id, _host.ProfileId, Do("rewind")).Outcome);
        Assert.Equal(WatchTogetherOutcome.Invalid, _sessions.Report(id, _host.ProfileId, new WatchTogetherReportDto { PositionSeconds = double.PositiveInfinity }).Outcome);
    }

    [Fact]
    public void ASpeedChange_KeepsThePositionContinuous()
    {
        var id = Start();
        _sessions.Control(id, _host.ProfileId, Do(WatchTogetherControlActions.Play));
        _clock.Advance(TimeSpan.FromSeconds(10));

        var faster = _sessions.Control(id, _host.ProfileId, Do(WatchTogetherControlActions.Speed, rate: 2)).Value!;
        _clock.Advance(TimeSpan.FromSeconds(10));

        Assert.Equal(10d, faster.PositionSeconds, precision: 3);
        Assert.Equal(30d, _sessions.Get(id, _host.ProfileId).Value!.PositionSeconds, precision: 3);
    }

    [Fact]
    public void ChangingTheTitle_StartsItFromTheBeginningForEveryone()
    {
        var id = Start(false, _guest);
        _sessions.Control(id, _host.ProfileId, Do(WatchTogetherControlActions.Play));
        _clock.Advance(TimeSpan.FromSeconds(300));
        var next = Guid.NewGuid();

        var changed = _sessions.ChangeTitle(id, _guest.ProfileId, next, []).Value!;

        Assert.Equal(next, changed.AssetId);
        Assert.Equal(0d, changed.PositionSeconds);
        Assert.Equal(WatchTogetherPlayStates.Playing, changed.State);
        Assert.Equal(WatchTogetherControlActions.ChangeTitle, changed.LastAction!.Action);
    }

    [Fact]
    public void ChangingTheTitle_TakesOutMembersWhoMayNotWatchIt_AndTellsThem()
    {
        var id = Start(false, _guest, _third);

        var changed = _sessions.ChangeTitle(id, _host.ProfileId, Guid.NewGuid(), [_guest.ProfileId]).Value!;

        Assert.DoesNotContain(changed.Members, member => member.ProfileId == _guest.ProfileId);
        Assert.False(_sessions.IsMember(id, _guest.ProfileId));
        var removal = Assert.Single(_publisher.Removed, entry => entry.ProfileId == _guest.ProfileId);
        Assert.Equal(WatchTogetherEndReasons.Removed, removal.Note!.Reason);
    }

    [Fact]
    public void AMemberWhoIsNotInvited_CannotJoin()
    {
        var id = Start();

        Assert.Equal(WatchTogetherOutcome.NotInvited, _sessions.Join(id, _guest).Outcome);
        Assert.False(_sessions.IsMember(id, _guest.ProfileId));
        Assert.Equal(WatchTogetherOutcome.NotMember, _sessions.Get(id, _guest.ProfileId).Outcome);
    }

    [Fact]
    public void ANonMember_CannotControlReportOrInvite()
    {
        var id = Start();

        Assert.Equal(WatchTogetherOutcome.NotMember, _sessions.Control(id, _guest.ProfileId, Do(WatchTogetherControlActions.Pause)).Outcome);
        Assert.Equal(WatchTogetherOutcome.NotMember, _sessions.Report(id, _guest.ProfileId, new WatchTogetherReportDto()).Outcome);
        Assert.Equal(WatchTogetherOutcome.NotMember, _sessions.Invite(id, _guest.ProfileId, _third.ProfileId).Outcome);
        Assert.Equal(WatchTogetherOutcome.NotMember, _sessions.Leave(id, _guest.ProfileId).Outcome);
    }

    [Fact]
    public void AnInvitation_ShowsUpForTheInvitedProfileOnly_AndDecliningRemovesIt()
    {
        var id = Start();
        _sessions.Invite(id, _host.ProfileId, _guest.ProfileId);

        var invite = Assert.Single(_sessions.InvitesFor(_guest.ProfileId));
        Assert.Equal(id, invite.SessionId);
        Assert.Equal(Film, invite.AssetId);
        Assert.Equal("Host", invite.HostDisplayName);
        Assert.Empty(_sessions.InvitesFor(_third.ProfileId));
        Assert.Contains(_publisher.Invites, entry => entry.ProfileId == _guest.ProfileId && entry.Invite.SessionId == id);

        _sessions.Decline(id, _guest.ProfileId);

        Assert.Empty(_sessions.InvitesFor(_guest.ProfileId));
        Assert.Equal(WatchTogetherOutcome.NotInvited, _sessions.Join(id, _guest).Outcome);
    }

    [Fact]
    public void InvitingTheSamePersonTwice_SendsOneInvitation()
    {
        var id = Start();

        _sessions.Invite(id, _host.ProfileId, _guest.ProfileId);
        _sessions.Invite(id, _host.ProfileId, _guest.ProfileId);

        Assert.Single(_publisher.Invites);
    }

    [Fact]
    public void Joining_TakesThePersonOutOfAnyOtherRoom()
    {
        var first = Start(false, _guest);
        var second = _sessions.Create(_third, Film, hostOnlyControl: false).Value!.SessionId;
        _sessions.Invite(second, _third.ProfileId, _guest.ProfileId);

        _sessions.Join(second, _guest);

        Assert.False(_sessions.IsMember(first, _guest.ProfileId));
        Assert.True(_sessions.IsMember(second, _guest.ProfileId));
    }

    [Fact]
    public void ARoom_HoldsNoMoreThanTheMemberLimit()
    {
        var id = Start();
        var people = Enumerable.Range(0, WatchTogetherSyncRules.MaxMembers).Select(i => WatchTogetherPeople.Person($"P{i}")).ToList();
        foreach (var person in people)
        {
            _sessions.Invite(id, _host.ProfileId, person.ProfileId);
        }

        var results = people.Select(person => _sessions.Join(id, person).Outcome).ToList();

        Assert.Equal(WatchTogetherSyncRules.MaxMembers - 1, results.Count(outcome => outcome == WatchTogetherOutcome.Ok));
        Assert.Equal(WatchTogetherOutcome.Full, results.Last());
    }

    [Fact]
    public void WhenAMemberLeaves_TheSessionContinuesAndTheyAreGone()
    {
        var id = Start(false, _guest);

        Assert.True(_sessions.Leave(id, _guest.ProfileId).IsOk);

        var room = _sessions.Get(id, _host.ProfileId).Value!;
        Assert.DoesNotContain(room.Members, member => member.ProfileId == _guest.ProfileId);
        Assert.Equal(1, _sessions.ActiveSessionCount);
    }

    [Fact]
    public void WhenTheHostLeavesASharedControlRoom_AnotherMemberHoldsControlAndItContinues()
    {
        var id = Start(false, _guest, _third);

        _sessions.Leave(id, _host.ProfileId);

        var room = _sessions.Get(id, _guest.ProfileId).Value!;
        Assert.Equal(2, room.Members.Count);
        Assert.True(room.Members.Single(member => member.ProfileId == _guest.ProfileId).IsHost, "The longest-standing member becomes the host.");
        Assert.True(_sessions.Control(id, _third.ProfileId, Do(WatchTogetherControlActions.Pause)).IsOk);
        Assert.Empty(_publisher.Ended);
    }

    [Fact]
    public void WhenTheHostLeavesAHostOnlyRoom_NobodyElseHoldsControlSoItEndsWithAPlainNote()
    {
        var id = Start(true, _guest);

        _sessions.Leave(id, _host.ProfileId);

        Assert.Equal(0, _sessions.ActiveSessionCount);
        var ended = Assert.Single(_publisher.Ended);
        Assert.Equal(WatchTogetherEndReasons.HostLeft, ended.Reason);
        Assert.False(string.IsNullOrWhiteSpace(ended.Message));
        Assert.Equal(WatchTogetherOutcome.NotFound, _sessions.Get(id, _guest.ProfileId).Outcome);
    }

    [Fact]
    public void AfterTheLastPersonLeaves_NoSessionStateRemainsAnywhere()
    {
        var id = Start(false, _guest);
        _sessions.Invite(id, _host.ProfileId, _third.ProfileId);
        _sessions.Control(id, _host.ProfileId, Do(WatchTogetherControlActions.Play));

        _sessions.Leave(id, _guest.ProfileId);
        _sessions.Leave(id, _host.ProfileId);

        Assert.Equal(0, _sessions.ActiveSessionCount);
        Assert.Empty(_sessions.InvitesFor(_third.ProfileId));
        Assert.Empty(_sessions.MembersOf(id));
        Assert.Null(_sessions.AssetOf(id));
        Assert.False(_sessions.IsMember(id, _host.ProfileId));
        Assert.Equal(WatchTogetherOutcome.NotFound, _sessions.Get(id, _host.ProfileId).Outcome);
        Assert.Equal(WatchTogetherOutcome.NotFound, _sessions.Join(id, _third).Outcome);
        Assert.Equal(WatchTogetherEndReasons.EveryoneLeft, _publisher.Ended.Single().Reason);
    }

    [Fact]
    public void TheSessionService_HasNoWayToStoreAnything()
    {
        // Nothing but the live channel, the clock and the outbound announcer (an in-memory line that stores nothing) is handed in: no database,
        // repository, file or cache can be written by a room (spec D4).
        var dependencies = typeof(WatchTogetherSessionService).GetConstructors().Single().GetParameters().Select(p => p.ParameterType).ToArray();
        Assert.Equal([typeof(IWatchTogetherPublisher), typeof(TimeProvider), typeof(MediaEngine.Application.WatchTogether.IWatchTogetherAnnouncer)], dependencies);

        var fields = typeof(WatchTogetherSessionService).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .Select(field => field.FieldType.FullName ?? string.Empty);
        Assert.DoesNotContain(fields, name => name.Contains("Storage", StringComparison.Ordinal) || name.Contains("Repository", StringComparison.Ordinal));
    }

    [Fact]
    public void AMemberNotHeardFromForThirtySeconds_IsLetGo_AndTheLastOneEndsTheRoom()
    {
        var id = Start(false, _guest);

        // Both go quiet; the sweep drops them and the room is gone, never kept for nobody.
        _clock.Advance(WatchTogetherSyncRules.StaleAfter + TimeSpan.FromSeconds(1));
        _sessions.Sweep();

        Assert.Equal(0, _sessions.ActiveSessionCount);
        Assert.Equal(WatchTogetherEndReasons.Idle, _publisher.Ended.Single().Reason);
        Assert.Equal(WatchTogetherOutcome.NotFound, _sessions.Get(id, _host.ProfileId).Outcome);
    }

    [Fact]
    public void AMemberWhoKeepsReporting_IsNeverLetGo()
    {
        var id = Start(false, _guest);

        for (var i = 0; i < 20; i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(5));
            _sessions.Report(id, _host.ProfileId, new WatchTogetherReportDto { PositionSeconds = i * 5 });
            _sessions.Sweep();
        }

        Assert.True(_sessions.IsMember(id, _host.ProfileId));
        Assert.False(_sessions.IsMember(id, _guest.ProfileId), "The quiet one went; the reporting one stayed.");
    }

    [Fact]
    public void AWaitForASlowMember_EndsByItselfAfterTenSeconds_EvenWhenNobodyAsks()
    {
        var id = Start(false, _guest);
        _sessions.Control(id, _host.ProfileId, Do(WatchTogetherControlActions.Play));
        _sessions.Report(id, _guest.ProfileId, new WatchTogetherReportDto { PositionSeconds = 0, IsBuffering = true });
        Assert.Equal(WatchTogetherPlayStates.Waiting, _sessions.Get(id, _host.ProfileId).Value!.State);

        _clock.Advance(TimeSpan.FromSeconds(9));
        _sessions.Report(id, _host.ProfileId, new WatchTogetherReportDto());
        _sessions.Sweep();
        Assert.Equal(WatchTogetherPlayStates.Waiting, _sessions.Get(id, _host.ProfileId).Value!.State);

        _clock.Advance(TimeSpan.FromSeconds(1.5));
        _sessions.Report(id, _host.ProfileId, new WatchTogetherReportDto());
        _sessions.Sweep();

        var after = _sessions.Get(id, _host.ProfileId).Value!;
        Assert.Equal(WatchTogetherPlayStates.Playing, after.State);
        Assert.Null(after.WaitingForProfileId);
        Assert.True(after.Members.Single(member => member.ProfileId == _guest.ProfileId).IsBehind);
        Assert.Contains(_publisher.Changes, change => change.State == WatchTogetherPlayStates.Playing && change.Version == after.Version);
    }

    [Fact]
    public void EveryChange_RaisesTheVersionSoAClientCanIgnoreOldPushes()
    {
        var id = Start(false, _guest);
        var before = _sessions.Get(id, _host.ProfileId).Value!.Version;

        var after = _sessions.Control(id, _host.ProfileId, Do(WatchTogetherControlActions.Play)).Value!.Version;

        Assert.True(after > before);
    }
}
