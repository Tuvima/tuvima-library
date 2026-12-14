using MediaEngine.Api.Services.WatchTogether;
using MediaEngine.Application.WatchTogether;
using MediaEngine.Contracts.WatchTogether;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Watch Together sync (spec D5, D9 and section 4) with fake players: each plays by its own slightly wrong clock, reports to the Engine,
/// and does only what the Engine's answer says. The Engine's clock is the only truth.
/// </summary>
public sealed class WatchTogetherSyncTests
{
    private const double Step = 0.25d;
    private const double ReportEvery = 1d;

    // Slack for the part of a second a player runs on between the Engine seeing its position and the next report.
    private const double Measure = WatchTogetherSyncRules.ToleranceSeconds + 0.1d;

    private static readonly Guid Asset = Guid.NewGuid();

    private sealed class FakePlayer(WatchTogetherPerson person, double clockSkew)
    {
        public WatchTogetherPerson Person { get; } = person;
        public double Position { get; set; }
        public double Speed { get; set; } = 1d;
        public bool Playing { get; set; } = true;
        public bool Buffering { get; set; }
        public double SinceReport { get; set; }
        public int Jumps { get; set; }
        public int Nudges { get; set; }
        public bool SawLowerQualityNote { get; set; }

        public void Tick(double seconds)
        {
            if (Playing && !Buffering)
            {
                Position += seconds * Speed * clockSkew;
            }
        }

        /// <summary>Does only what the Engine said; a player never decides on its own.</summary>
        public void Obey(WatchTogetherSyncAdviceDto advice)
        {
            SawLowerQualityNote |= advice.SuggestLowerQuality;
            switch (advice.Action)
            {
                case WatchTogetherAdviceKinds.Hold:
                    Playing = false;
                    if (Math.Abs(Position - advice.TargetPositionSeconds) > WatchTogetherSyncRules.ToleranceSeconds)
                    {
                        Position = advice.TargetPositionSeconds;
                    }

                    break;
                case WatchTogetherAdviceKinds.Seek:
                    Jumps++;
                    Position = advice.TargetPositionSeconds;
                    Playing = true;
                    Speed = advice.SpeedFactor;
                    break;
                case WatchTogetherAdviceKinds.Nudge:
                    Nudges++;
                    Playing = true;
                    Speed = advice.SpeedFactor;
                    break;
                default:
                    Playing = true;
                    Speed = advice.SpeedFactor;
                    break;
            }
        }
    }

    private sealed class Room
    {
        public Room(params double[] skews)
        {
            Clock = new WatchTogetherClock(new DateTimeOffset(2026, 12, 1, 20, 0, 0, TimeSpan.Zero));
            Publisher = new SpyWatchTogetherPublisher();
            Sessions = new WatchTogetherSessionService(Publisher, Clock, MediaEngine.Application.WatchTogether.NullWatchTogetherAnnouncer.Instance);
            Players = skews.Select((skew, index) => new FakePlayer(WatchTogetherPeople.Person($"Person {index}"), skew)).ToList();
            var created = Sessions.Create(Players[0].Person, Asset, hostOnlyControl: false).Value!;
            SessionId = created.SessionId;
            foreach (var player in Players.Skip(1))
            {
                Sessions.Invite(SessionId, Players[0].Person.ProfileId, player.Person.ProfileId);
                Assert.True(Sessions.Join(SessionId, player.Person).IsOk);
            }

            // The room starts playing for everyone.
            Assert.True(Sessions.Control(SessionId, Players[0].Person.ProfileId, new WatchTogetherControlRequestDto { Action = WatchTogetherControlActions.Play }).IsOk);
        }

        public WatchTogetherClock Clock { get; }
        public SpyWatchTogetherPublisher Publisher { get; }
        public WatchTogetherSessionService Sessions { get; }
        public List<FakePlayer> Players { get; }
        public Guid SessionId { get; }

        public double RoomPosition => Sessions.Get(SessionId, Players[0].Person.ProfileId).Value!.PositionSeconds;

        /// <summary>Runs <paramref name="seconds"/> of real time: every player plays, reports on its own beat and obeys the answer.</summary>
        public double Run(double seconds, Action<double>? beforeStep = null, Func<FakePlayer, bool>? silent = null)
        {
            var worst = 0d;
            for (var elapsed = 0d; elapsed < seconds - 1e-9; elapsed += Step)
            {
                beforeStep?.Invoke(elapsed);
                Clock.Advance(TimeSpan.FromSeconds(Step));
                Sessions.Sweep();
                foreach (var player in Players)
                {
                    player.Tick(Step);
                    player.SinceReport += Step;
                    if (player.SinceReport + 1e-9 >= ReportEvery && silent?.Invoke(player) != true)
                    {
                        player.SinceReport = 0;
                        var advice = Sessions.Report(
                            SessionId,
                            player.Person.ProfileId,
                            new WatchTogetherReportDto { PositionSeconds = player.Position, IsBuffering = player.Buffering });
                        if (advice.IsOk)
                        {
                            player.Obey(advice.Value!);
                        }
                    }
                }

                worst = Math.Max(worst, MaxDrift());
            }

            return worst;
        }

        public double MaxDrift() => Players.Max(player => Math.Abs(player.Position - RoomPosition));
    }

    [Fact]
    public void PlayersWithSlightlyWrongClocks_StayWithinOneAndAHalfSecondsOfEachOtherForTwentyMinutes()
    {
        // One runs 2% fast, one 2% slow, one exact: left alone they would be a minute apart within twenty minutes.
        var room = new Room(1.0, 1.02, 0.98, 1.0);

        var worst = room.Run(20 * 60);

        Assert.True(worst <= Measure, $"The worst drift from the room was {worst:0.00} s.");
        Assert.True(room.Players.Sum(player => player.Nudges) > 0, "The slow and fast clocks should have been nudged.");
        Assert.Equal(0, room.Players.Sum(player => player.Jumps));
    }

    [Fact]
    public void ADriftBetweenOneAndAHalfAndThreeSeconds_IsClosedWithASpeedNudge_NotAJump()
    {
        var room = new Room(1.0, 1.0);
        room.Run(10);
        var late = room.Players[1];
        late.Position -= 2.5d;

        var worst = room.Run(60);

        Assert.True(late.Nudges > 0);
        Assert.Equal(0, late.Jumps);
        Assert.True(Math.Abs(late.Position - room.RoomPosition) <= Measure, "The late player should have caught up.");
        Assert.True(worst <= 2.5d + 0.1d);
    }

    [Fact]
    public void ADriftOverThreeSeconds_IsClosedWithOneJumpAndTheLabelOnlyShowsThen()
    {
        var room = new Room(1.0, 1.0);
        room.Run(10);
        var stalled = room.Players[1];
        stalled.Position -= 6d;

        var advice = room.Sessions.Report(
            room.SessionId,
            stalled.Person.ProfileId,
            new WatchTogetherReportDto { PositionSeconds = stalled.Position }).Value!;

        Assert.Equal(WatchTogetherAdviceKinds.Seek, advice.Action);
        Assert.True(advice.ShowCatchingUp);
        Assert.True(Math.Abs(advice.TargetPositionSeconds - room.RoomPosition) < 0.01d);
        stalled.Obey(advice);
        Assert.True(room.MaxDrift() <= WatchTogetherSyncRules.ToleranceSeconds);
    }

    [Fact]
    public void ADriftUnderThreeSeconds_NeverShowsTheCatchingUpLabel()
    {
        var room = new Room(1.0, 1.0);
        room.Run(10);
        var late = room.Players[1];
        late.Position -= 2.9d;

        var advice = room.Sessions.Report(
            room.SessionId, late.Person.ProfileId, new WatchTogetherReportDto { PositionSeconds = late.Position }).Value!;

        Assert.Equal(WatchTogetherAdviceKinds.Nudge, advice.Action);
        Assert.False(advice.ShowCatchingUp);
        Assert.True(advice.SpeedFactor > 1d, "A player that is behind plays a little faster.");
    }

    [Fact]
    public void AWayAheadPlayer_IsToldToPlaySlower()
    {
        var room = new Room(1.0, 1.0);
        room.Run(10);
        var ahead = room.Players[1];
        ahead.Position += 2d;

        var advice = room.Sessions.Report(
            room.SessionId, ahead.Person.ProfileId, new WatchTogetherReportDto { PositionSeconds = ahead.Position }).Value!;

        Assert.Equal(WatchTogetherAdviceKinds.Nudge, advice.Action);
        Assert.True(advice.SpeedFactor < 1d);
        Assert.True(advice.DriftSeconds > 0);
    }

    [Fact]
    public void ANudgeThatDoesNotCloseTheGap_GivesWayToAJump()
    {
        var room = new Room(1.0, 1.0);
        room.Run(10);
        var stubborn = room.Players[1];
        var reports = 0;

        // The player keeps reporting a position 2 seconds behind and ignores the nudge, so only a jump can help.
        string? last = null;
        for (var second = 0; second < 25; second++)
        {
            room.Clock.Advance(TimeSpan.FromSeconds(1));
            foreach (var other in room.Players.Where(player => player != stubborn))
            {
                other.Position = room.RoomPosition;
                room.Sessions.Report(room.SessionId, other.Person.ProfileId, new WatchTogetherReportDto { PositionSeconds = other.Position });
            }

            var advice = room.Sessions.Report(
                room.SessionId,
                stubborn.Person.ProfileId,
                new WatchTogetherReportDto { PositionSeconds = room.RoomPosition - 2d }).Value!;
            reports++;
            last = advice.Action;
            if (advice.Action == WatchTogetherAdviceKinds.Seek)
            {
                break;
            }
        }

        Assert.Equal(WatchTogetherAdviceKinds.Seek, last);
        Assert.InRange(reports, 15, 17);
    }

    [Fact]
    public void WhenAnyMemberPauses_EveryPlayerHoldsAtTheSamePositionAndTheRoomSaysWhoDidIt()
    {
        var room = new Room(1.0, 1.01, 0.99);
        room.Run(30);

        var paused = room.Sessions.Control(
            room.SessionId, room.Players[2].Person.ProfileId, new WatchTogetherControlRequestDto { Action = WatchTogetherControlActions.Pause }).Value!;
        var worst = room.Run(20);

        Assert.Equal(WatchTogetherPlayStates.Paused, paused.State);
        Assert.Equal(room.Players[2].Person.ProfileId, paused.LastAction!.ProfileId);
        Assert.Equal("Person 2", paused.LastAction.DisplayName);
        Assert.Equal(WatchTogetherControlActions.Pause, paused.LastAction.Action);
        Assert.True(room.Players.All(player => !player.Playing));
        Assert.True(worst <= Measure, $"Players drifted {worst:0.00} s while paused.");
        Assert.Equal(paused.PositionSeconds, room.RoomPosition, precision: 3);
    }

    [Fact]
    public void ASeekByOneMember_MovesEveryoneWithinOneAndAHalfSeconds()
    {
        var room = new Room(1.0, 1.0, 1.0);
        room.Run(20);

        room.Sessions.Control(
            room.SessionId, room.Players[1].Person.ProfileId,
            new WatchTogetherControlRequestDto { Action = WatchTogetherControlActions.Seek, PositionSeconds = 900 });
        room.Players[1].Position = 900;

        // Everyone else jumps on their very next report, so one report beat later all of them are back within tolerance.
        room.Run(ReportEvery + Step);
        var later = room.Run(30);

        Assert.True(room.RoomPosition >= 900);
        Assert.True(room.Players.All(player => player.Jumps >= (player == room.Players[1] ? 0 : 1)));
        Assert.True(later <= Measure, $"Worst drift after the jump was {later:0.00} s.");
    }

    [Fact]
    public void AChangedSpeed_IsFollowedByEveryoneAndTheyStayInStep()
    {
        var room = new Room(1.0, 1.0);
        room.Run(10);

        room.Sessions.Control(
            room.SessionId, room.Players[0].Person.ProfileId, new WatchTogetherControlRequestDto { Action = WatchTogetherControlActions.Speed, Rate = 1.5 });
        var worst = room.Run(120);

        Assert.True(room.Players.All(player => Math.Abs(player.Speed - 1.5) < 0.2));
        Assert.True(worst <= Measure + 1.5d * 1d, $"Drift after a speed change was {worst:0.00} s.");
        Assert.True(room.MaxDrift() <= Measure + 0.5d);
    }

    [Fact]
    public void ASlowJoinerWhoBuffersForFourSeconds_HoldsTheRoomOnlyThatLong_AndNobodyDrifts()
    {
        var room = new Room(1.0, 1.0, 1.0);
        room.Run(15);
        var slow = room.Players[2];
        var before = room.RoomPosition;

        slow.Buffering = true;
        var worst = room.Run(4);
        var heldAt = room.RoomPosition;
        slow.Buffering = false;
        worst = Math.Max(worst, room.Run(10));

        Assert.True(heldAt - before <= 1.5d, "The room should have stopped moving once the slow player began waiting.");
        Assert.True(worst <= Measure, $"Worst drift {worst:0.00} s.");
        Assert.True(room.Players.All(player => player.Playing), "Everyone is playing again.");
        Assert.False(slow.SawLowerQualityNote);
    }

    [Fact]
    public void ASlowJoinerWhoBuffersForever_IsWaitedForNoLongerThanTenSeconds_ThenToldToLowerQuality()
    {
        var room = new Room(1.0, 1.0, 1.0);
        room.Run(15);
        var slow = room.Players[2];
        var startedAt = room.RoomPosition;

        // The slow player's own report starts the wait (within one report beat); the wait then runs its ten seconds.
        slow.Buffering = true;
        room.Run(12);
        var after = room.Sessions.Get(room.SessionId, room.Players[0].Person.ProfileId).Value!;

        Assert.Equal(WatchTogetherPlayStates.Playing, after.State);
        Assert.True(slow.SawLowerQualityNote, "The slow player gets a plain note and a lower-quality stream.");
        Assert.True(after.Members.Single(member => member.ProfileId == slow.Person.ProfileId).IsBehind);

        // From here the others carry on without them: the room keeps its own clock and the others stay in step.
        var worstOthers = 0d;
        var before = room.RoomPosition;
        for (var second = 0; second < 20; second++)
        {
            room.Run(1);
            worstOthers = Math.Max(
                worstOthers,
                room.Players.Where(player => player != slow).Max(player => Math.Abs(player.Position - room.RoomPosition)));
        }

        Assert.True(room.RoomPosition - before >= 19d, "The room did not stop again for the slow player.");
        Assert.True(worstOthers <= Measure, $"The others drifted {worstOthers:0.00} s.");
        Assert.True(room.RoomPosition - startedAt <= 12d + 20d - 8d, "The wait counted as at most ten seconds of standing still.");
    }

    [Fact]
    public void ASlowPlayerThatWasLetGo_DoesNotHoldTheRoomAgainWhileItKeepsBuffering()
    {
        var room = new Room(1.0, 1.0);
        room.Run(10);
        var slow = room.Players[1];
        slow.Buffering = true;
        room.Run(11);

        var at = room.RoomPosition;
        room.Run(5);

        Assert.True(room.RoomPosition - at >= 4.5d, "The room kept playing.");
    }

    [Fact]
    public void ALetGoPlayerThatCatchesUp_IsWaitedForAgainIfItStallsLater()
    {
        var room = new Room(1.0, 1.0);
        room.Run(10);
        var slow = room.Players[1];
        slow.Buffering = true;
        room.Run(11);
        slow.Buffering = false;
        room.Run(15);
        Assert.False(room.Sessions.Get(room.SessionId, room.Players[0].Person.ProfileId).Value!.Members.Single(m => m.ProfileId == slow.Person.ProfileId).IsBehind);

        slow.Buffering = true;
        room.Run(2);

        var state = room.Sessions.Get(room.SessionId, room.Players[0].Person.ProfileId).Value!;
        Assert.Equal(WatchTogetherPlayStates.Waiting, state.State);
        Assert.Equal(slow.Person.ProfileId, state.WaitingForProfileId);
    }

    [Fact]
    public void AMemberWhoStopsReporting_IsLetGoOfAfterThirtySeconds_AndTheOthersStayInStep()
    {
        var room = new Room(1.0, 1.0, 1.0);
        room.Run(10);
        var gone = room.Players[2];

        var worst = room.Run(35, silent: player => player == gone);

        Assert.False(room.Sessions.IsMember(room.SessionId, gone.Person.ProfileId));
        Assert.Contains(room.Publisher.Removed, removal => removal.ProfileId == gone.Person.ProfileId);
        Assert.True(room.Players.Where(player => player != gone).All(player => Math.Abs(player.Position - room.RoomPosition) <= Measure));
        Assert.True(worst >= 0);
    }

    [Fact]
    public void TheRoomPosition_ComesOnlyFromTheEnginesClock()
    {
        var room = new Room(1.0);
        var first = room.RoomPosition;

        room.Clock.Advance(TimeSpan.FromSeconds(42));

        Assert.Equal(first + 42d, room.RoomPosition, precision: 6);
    }
}
