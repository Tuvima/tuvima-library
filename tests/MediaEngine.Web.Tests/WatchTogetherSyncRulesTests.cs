using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Web.Services.WatchTogether;

namespace MediaEngine.Web.Tests;

/// <summary>
/// What the player does with the Engine's advice (watch-together spec D5, section 4), and how the Dashboard tells a person's own pause or jump
/// from one the room caused. Both are pure rules, so they are checked here without a player.
/// </summary>
public sealed class WatchTogetherSyncRulesTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);

    private static WatchTogetherSyncAdviceDto Advice(string action, double target = 100d, double factor = 1d, double rate = 1d) => new()
    {
        Action = action,
        TargetPositionSeconds = target,
        SpeedFactor = factor,
        Rate = rate,
        State = action == WatchTogetherAdviceKinds.Hold ? WatchTogetherPlayStates.Paused : WatchTogetherPlayStates.Playing,
    };

    private static WatchTogetherPlayerSample Sample(bool playing, double position, double seconds, double rate = 1d) =>
        new(playing, position, rate, Start.AddSeconds(seconds));

    // -- The plan ------------------------------------------------------------------------------------------------------

    [Fact]
    public void WhenTheRoomIsHeldAndThePlayerIsPlaying_ItPausesAtTheRoomsPlace()
    {
        var steps = WatchTogetherAdvicePlan.Plan(Advice(WatchTogetherAdviceKinds.Hold, target: 100d), new(true, 103d, 1d));

        Assert.Equal(
            [new WatchTogetherPlayerStep(WatchTogetherPlayerStepKind.Pause), new(WatchTogetherPlayerStepKind.Seek, 100d)],
            steps);
    }

    [Fact]
    public void WhenTheRoomIsHeldAndThePlayerAlreadyWaitsAtThePlace_NothingIsDone()
    {
        var steps = WatchTogetherAdvicePlan.Plan(Advice(WatchTogetherAdviceKinds.Hold, target: 100d), new(false, 100.2d, 1d));

        Assert.Empty(steps);
    }

    [Fact]
    public void WhenThePlayerIsInStep_NothingIsDone()
    {
        var steps = WatchTogetherAdvicePlan.Plan(Advice(WatchTogetherAdviceKinds.None), new(true, 100.4d, 1d));

        Assert.Empty(steps);
    }

    [Fact]
    public void WhenThePlayerIsInStepButStillNudged_ItGoesBackToTheRoomsSpeed()
    {
        var steps = WatchTogetherAdvicePlan.Plan(Advice(WatchTogetherAdviceKinds.None, rate: 1d), new(true, 100d, 1.15d));

        Assert.Equal([new WatchTogetherPlayerStep(WatchTogetherPlayerStepKind.SetRate, 1d)], steps);
    }

    [Fact]
    public void WhenThePlayerIsABitBehind_ItPlaysAtTheNudgedSpeed()
    {
        var steps = WatchTogetherAdvicePlan.Plan(Advice(WatchTogetherAdviceKinds.Nudge, factor: 1.15d), new(true, 98.5d, 1d));

        Assert.Equal([new WatchTogetherPlayerStep(WatchTogetherPlayerStepKind.SetRate, 1.15d)], steps);
    }

    [Fact]
    public void WhenThePlayerIsFarOut_ItJumpsToTheRoomAndPlaysAtTheRoomsSpeed()
    {
        var steps = WatchTogetherAdvicePlan.Plan(Advice(WatchTogetherAdviceKinds.Seek, target: 100d, rate: 1d), new(false, 90d, 1.15d));

        Assert.Equal(
        [
            new WatchTogetherPlayerStep(WatchTogetherPlayerStepKind.Seek, 100d),
            new(WatchTogetherPlayerStepKind.Play),
            new(WatchTogetherPlayerStepKind.SetRate, 1d),
        ],
        steps);
    }

    // -- The person's own actions ----------------------------------------------------------------------------------------

    [Fact]
    public void APlayerThatKeepsPlayingAtItsOwnSpeed_ReportsNothing()
    {
        var detector = new WatchTogetherLocalActionDetector();
        detector.Observe(Sample(true, 10d, 0d));

        Assert.Null(detector.Observe(Sample(true, 10.5d, 0.5d)));
        Assert.Null(detector.Observe(Sample(true, 11d, 1d)));
    }

    [Fact]
    public void WhenThePersonPauses_TheRoomIsToldAtTheirPlace()
    {
        var detector = new WatchTogetherLocalActionDetector();
        detector.Observe(Sample(true, 10d, 0d));

        var action = detector.Observe(Sample(false, 10.4d, 0.5d));

        Assert.Equal(new WatchTogetherLocalAction(WatchTogetherControlActions.Pause, 10.4d, 1d), action);
    }

    [Fact]
    public void WhenThePersonJumpsOnTheTimeline_TheRoomIsToldTheNewPlace()
    {
        var detector = new WatchTogetherLocalActionDetector();
        detector.Observe(Sample(true, 10d, 0d));

        var action = detector.Observe(Sample(true, 240d, 0.5d));

        Assert.Equal(WatchTogetherControlActions.Seek, action?.Action);
        Assert.Equal(240d, action?.Position);
    }

    [Fact]
    public void WhenThePersonChangesTheSpeed_TheRoomIsToldTheNewSpeed()
    {
        var detector = new WatchTogetherLocalActionDetector();
        detector.Observe(Sample(true, 10d, 0d));

        var action = detector.Observe(Sample(true, 10.75d, 0.5d, rate: 1.5d));

        Assert.Equal(WatchTogetherControlActions.Speed, action?.Action);
        Assert.Equal(1.5d, action?.Rate);
    }

    [Fact]
    public void WhatTheRoomMadeThePlayerDo_IsNotSentBackToTheRoom()
    {
        var detector = new WatchTogetherLocalActionDetector();
        detector.Observe(Sample(true, 10d, 0d));
        // The room paused everyone and the bridge paused this player.
        detector.Applied(Sample(false, 10d, 0.5d));

        Assert.Null(detector.Observe(Sample(false, 10d, 1d)));
        Assert.Null(detector.Observe(Sample(false, 10d, 1.5d)));
    }

    [Fact]
    public void AfterTheSettlingTime_ThePersonsOwnPauseCountsAgain()
    {
        var detector = new WatchTogetherLocalActionDetector();
        detector.Observe(Sample(true, 10d, 0d));
        detector.Applied(Sample(true, 10d, 0.5d));
        detector.Observe(Sample(true, 12.5d, 3d));

        var action = detector.Observe(Sample(false, 13d, 3.5d));

        Assert.Equal(WatchTogetherControlActions.Pause, action?.Action);
    }

    [Fact]
    public void WhenThePlayerCouldNotDoWhatTheRoomAsked_ThatIsNotTakenForAPersonPausing()
    {
        // The browser would not start playing without a tap: the bridge asked for Play, the player stayed paused. That is not a Pause for the room.
        var detector = new WatchTogetherLocalActionDetector();
        detector.Observe(Sample(false, 10d, 0d));
        detector.Applied(Sample(true, 10d, 0.5d));

        Assert.Null(detector.Observe(Sample(false, 10d, 1d)));
        Assert.Null(detector.Observe(Sample(false, 10d, 3d)));
    }
}
