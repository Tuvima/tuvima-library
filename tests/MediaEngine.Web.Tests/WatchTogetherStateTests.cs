using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.WatchTogether;
using MediaEngine.Web.Tests.Support;

namespace MediaEngine.Web.Tests;

/// <summary>
/// The Dashboard's picture of the one room a person is in: it follows the Engine's pushes only when they are newer, reads the room again when a
/// report shows it moved on, shows "Maya paused" for three seconds, and lets go of a room that no longer knows the person. A hand-written live
/// source and the stub Engine client stand in for the Engine.
/// </summary>
public sealed class WatchTogetherStateTests
{
    private static readonly Guid Me = Guid.Parse("00000000-0000-0000-0000-0000000000aa");
    private static readonly Guid Maya = Guid.Parse("00000000-0000-0000-0000-0000000000bb");
    private static readonly Guid Asset = Guid.Parse("00000000-0000-0000-0000-000000000a01");
    private static readonly Guid Work = Guid.Parse("00000000-0000-0000-0000-000000000b01");
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);

    private static WatchTogetherSessionDto Room(long version, string state = WatchTogetherPlayStates.Playing, WatchTogetherLastActionDto? last = null, Guid? asset = null) => new()
    {
        SessionId = RoomId,
        AssetId = asset ?? Asset,
        WorkId = Work,
        State = state,
        Version = version,
        Members =
        [
            new() { ProfileId = Me, DisplayName = "Me", IsHost = true },
            new() { ProfileId = Maya, DisplayName = "Maya" },
        ],
        LastAction = last,
    };

    private static readonly Guid RoomId = Guid.Parse("00000000-0000-0000-0000-00000000c001");

    private static (WatchTogetherState State, FakeLive Live, ManualClock Clock, EngineApiClientStub Stub) Build(Action<EngineApiClientStub>? configure = null)
    {
        var live = new FakeLive();
        var clock = new ManualClock();
        EngineApiClientStub? captured = null;
        var api = EngineApiClientStub.Create(stub =>
        {
            captured = stub;
            stub.SetHandler(nameof(IEngineApiClient.StartWatchTogetherAsync), _ =>
                Task.FromResult(WatchTogetherOutcome<WatchTogetherStartResultDto>.Ok(new() { Session = Room(1), Invited = [Maya] })));
            stub.SetHandler(nameof(IEngineApiClient.LeaveWatchTogetherAsync), _ => Task.FromResult(WatchTogetherOutcome<bool>.Ok(true)));
            configure?.Invoke(stub);
        });
        return (new WatchTogetherState(api, live, new FixedProfile(Me), clock), live, clock, captured!);
    }

    private static Task<WatchTogetherOutcome<WatchTogetherStartResultDto>> Start(WatchTogetherState state) =>
        state.StartAsync(Asset, Work, hostOnlyControl: false, [Maya]);

    [Fact]
    public async Task StartingARoom_KeepsItAndAsksForItsPushes()
    {
        var (state, live, _, _) = Build();

        var outcome = await Start(state);

        Assert.True(outcome.IsOk);
        Assert.Equal(RoomId, state.Session?.SessionId);
        Assert.True(state.IsHost);
        Assert.Equal([RoomId], live.Subscribed);
    }

    [Fact]
    public async Task APushedChange_IsTakenOnlyWhenItIsNewerThanWhatIsKnown()
    {
        var (state, live, _, _) = Build();
        await Start(state);

        live.PushChanged(Room(5, WatchTogetherPlayStates.Paused));
        live.PushChanged(Room(3, WatchTogetherPlayStates.Playing));

        Assert.Equal(5, state.Session?.Version);
        Assert.Equal(WatchTogetherPlayStates.Paused, state.Session?.State);
    }

    [Fact]
    public async Task WhoJustPaused_ShowsForThreeSecondsAndThenGoes()
    {
        var (state, live, clock, _) = Build();
        await Start(state);
        live.PushChanged(Room(2, WatchTogetherPlayStates.Paused, new WatchTogetherLastActionDto
        {
            ProfileId = Maya,
            DisplayName = "Maya",
            Action = WatchTogetherControlActions.Pause,
            AtUtc = Now,
        }));

        Assert.Equal("Maya paused", state.ActionLabel);
        clock.Current = Now.AddSeconds(2.9);
        Assert.Equal("Maya paused", state.ActionLabel);
        clock.Current = Now.AddSeconds(3.1);
        Assert.Null(state.ActionLabel);
        state.Dispose();
    }

    [Fact]
    public async Task AReportThatShowsTheRoomMovedOn_ReadsTheRoomAgain()
    {
        var (state, _, _, stub) = Build(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.ReportWatchTogetherAsync), _ => Task.FromResult(WatchTogetherOutcome<WatchTogetherSyncAdviceDto>.Ok(new()
            {
                Action = WatchTogetherAdviceKinds.Seek,
                TargetPositionSeconds = 300d,
                ShowCatchingUp = true,
                Version = 9,
            })));
            stub.SetHandler(nameof(IEngineApiClient.GetWatchTogetherSessionAsync), _ =>
                Task.FromResult(WatchTogetherOutcome<WatchTogetherSessionDto>.Ok(Room(9, WatchTogetherPlayStates.Playing))));
        });
        await Start(state);

        var advice = await state.ReportAsync(10d, isBuffering: false);

        Assert.Equal(WatchTogetherAdviceKinds.Seek, advice?.Action);
        Assert.Equal(9, state.Session?.Version);
        Assert.Contains(nameof(IEngineApiClient.GetWatchTogetherSessionAsync), stub.Calls);
    }

    [Fact]
    public async Task CatchingUpAndTheSlowConnectionNote_FollowTheLatestAdvice()
    {
        var shown = new Queue<WatchTogetherSyncAdviceDto>(
        [
            new() { Action = WatchTogetherAdviceKinds.Seek, ShowCatchingUp = true, SuggestLowerQuality = true, Version = 1 },
            new() { Action = WatchTogetherAdviceKinds.None, Version = 1 },
        ]);
        var (state, _, _, _) = Build(stub => stub.SetHandler(nameof(IEngineApiClient.ReportWatchTogetherAsync),
            _ => Task.FromResult(WatchTogetherOutcome<WatchTogetherSyncAdviceDto>.Ok(shown.Dequeue()))));
        await Start(state);

        await state.ReportAsync(0d, isBuffering: true);
        Assert.True(state.CatchingUp);
        Assert.True(state.SuggestLowerQuality);

        await state.ReportAsync(1d, isBuffering: false);
        Assert.False(state.CatchingUp);
        Assert.False(state.SuggestLowerQuality);
    }

    [Fact]
    public async Task AReportTheRoomRefusesBecauseThePersonIsNotInIt_EndsTheRoomForThem()
    {
        var (state, live, _, _) = Build(stub => stub.SetHandler(nameof(IEngineApiClient.ReportWatchTogetherAsync),
            _ => Task.FromResult(WatchTogetherOutcome<WatchTogetherSyncAdviceDto>.Refused(WatchTogetherRefusals.NotMember, "You are not in that session."))));
        await Start(state);

        var advice = await state.ReportAsync(5d, isBuffering: false);

        Assert.Null(advice);
        Assert.Null(state.Session);
        Assert.Equal("The session ended.", state.Notice);
        Assert.Equal([RoomId], live.Unsubscribed);
    }

    [Fact]
    public async Task WhenTheRoomEnds_ThePersonIsToldInPlainWords()
    {
        var (state, live, _, _) = Build();
        await Start(state);

        live.PushEnded(new WatchTogetherEndedDto { SessionId = RoomId, Reason = WatchTogetherEndReasonsForTests.HostLeft, Message = "The host left, so it ended." });

        Assert.Null(state.Session);
        Assert.Equal("The host left, so it ended.", state.Notice);
    }

    [Fact]
    public async Task LeavingARoom_LeavesHereEvenWhenTheEngineCannotBeReached()
    {
        var (state, _, _, _) = Build(stub => stub.SetHandler(nameof(IEngineApiClient.LeaveWatchTogetherAsync),
            _ => Task.FromResult(WatchTogetherOutcome<bool>.Down())));
        await Start(state);

        await state.LeaveAsync();

        Assert.Null(state.Session);
        Assert.Null(state.Notice);
    }

    [Fact]
    public async Task AnInvitation_ArrivesOverTheLiveChannelAndJoiningMovesThePersonIntoTheRoom()
    {
        var (state, live, _, _) = Build(stub => stub.SetHandler(nameof(IEngineApiClient.JoinWatchTogetherAsync),
            _ => Task.FromResult(WatchTogetherOutcome<WatchTogetherSessionDto>.Ok(Room(2)))));
        var invite = new WatchTogetherInviteDto { SessionId = RoomId, AssetId = Asset, WorkId = Work, HostDisplayName = "Maya", InvitedAtUtc = Now };

        live.PushInvited(invite);
        Assert.Single(state.Invites);

        var outcome = await state.JoinAsync(invite);

        Assert.True(outcome.IsOk);
        Assert.Empty(state.Invites);
        Assert.Equal(RoomId, state.Session?.SessionId);
        Assert.Equal([RoomId], live.Subscribed);
    }

    [Fact]
    public async Task AJoinTheEngineRefuses_SaysItsSentenceAndStaysOutside()
    {
        var (state, _, _, _) = Build(stub => stub.SetHandler(nameof(IEngineApiClient.JoinWatchTogetherAsync),
            _ => Task.FromResult(WatchTogetherOutcome<WatchTogetherSessionDto>.Refused(WatchTogetherRefusals.KidNotAllowed, "A parent has not allowed this profile to join."))));
        var invite = new WatchTogetherInviteDto { SessionId = RoomId, AssetId = Asset, HostDisplayName = "Maya", InvitedAtUtc = Now };

        var outcome = await state.JoinAsync(invite);

        Assert.False(outcome.IsOk);
        Assert.Null(state.Session);
        Assert.Equal("A parent has not allowed this profile to join.", state.Notice);
    }

    [Fact]
    public async Task WhenTheLiveConnectionComesBackUp_TheRoomsPushesAreAskedForAgain()
    {
        var (state, live, _, _) = Build();
        await Start(state);

        live.PushConnected();

        Assert.Equal([RoomId, RoomId], live.Subscribed);
    }

    [Fact]
    public async Task SwitchingProfile_LetsGoOfTheRoomTheOldProfileJoined()
    {
        var live = new FakeLive();
        var profile = new FixedProfile(Me);
        var api = EngineApiClientStub.Create(stub => stub.SetHandler(nameof(IEngineApiClient.StartWatchTogetherAsync), _ =>
            Task.FromResult(WatchTogetherOutcome<WatchTogetherStartResultDto>.Ok(new() { Session = Room(1) }))));
        var state = new WatchTogetherState(api, live, profile, new ManualClock());
        await Start(state);

        profile.ProfileId = Maya;
        state.EnsureSameProfile();

        Assert.Null(state.Session);
    }

    // The Engine's end reasons live in the Engine project; the Dashboard only shows the sentence, so the tests need just a label.
    private static class WatchTogetherEndReasonsForTests
    {
        public const string HostLeft = "host-left";
    }
}
