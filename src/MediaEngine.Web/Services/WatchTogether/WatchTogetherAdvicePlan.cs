using MediaEngine.Contracts.WatchTogether;

namespace MediaEngine.Web.Services.WatchTogether;

public enum WatchTogetherPlayerStepKind
{
    Seek,
    SetRate,
    Pause,
    Play,
}

/// <summary>One thing to do to the player: jump to a place, change its speed, pause it or start it.</summary>
public readonly record struct WatchTogetherPlayerStep(WatchTogetherPlayerStepKind Kind, double Value = 0d);

/// <summary>How this player is doing right now.</summary>
public readonly record struct WatchTogetherPlayerView(bool IsPlaying, double Position, double Rate);

/// <summary>
/// Turns the Engine's one-line advice into the few things the player must do (watch-together spec D5, section 4). The Engine is the clock and
/// has already decided how far out the player is; this only maps "none", "nudge", "seek" and "hold" onto play, pause, seek and speed, and leaves
/// the player alone when it already does what the room does, so a settled room costs nothing.
/// </summary>
public static class WatchTogetherAdvicePlan
{
    /// <summary>A paused player this close to the room's place is left where it is (a jump for a few tenths of a second would only flicker).</summary>
    public const double HoldSeekThresholdSeconds = 0.5d;

    private const double RateTolerance = 0.001d;

    public static IReadOnlyList<WatchTogetherPlayerStep> Plan(WatchTogetherSyncAdviceDto advice, WatchTogetherPlayerView player)
    {
        ArgumentNullException.ThrowIfNull(advice);
        var steps = new List<WatchTogetherPlayerStep>();

        switch (advice.Action)
        {
            case WatchTogetherAdviceKinds.Hold:
                // The room is paused or waiting: stop where the room is.
                if (player.IsPlaying)
                {
                    steps.Add(new(WatchTogetherPlayerStepKind.Pause));
                }

                if (Math.Abs(player.Position - advice.TargetPositionSeconds) > HoldSeekThresholdSeconds)
                {
                    steps.Add(new(WatchTogetherPlayerStepKind.Seek, advice.TargetPositionSeconds));
                }

                AddRate(steps, player, advice.Rate);
                break;

            case WatchTogetherAdviceKinds.Seek:
                steps.Add(new(WatchTogetherPlayerStepKind.Seek, advice.TargetPositionSeconds));
                AddPlay(steps, player);
                AddRate(steps, player, advice.Rate);
                break;

            case WatchTogetherAdviceKinds.Nudge:
                AddPlay(steps, player);
                AddRate(steps, player, advice.SpeedFactor);
                break;

            default:
                // None: in step. The only job left is to be at the room's own speed again after a nudge.
                AddPlay(steps, player);
                AddRate(steps, player, advice.Rate);
                break;
        }

        return steps;
    }

    private static void AddPlay(List<WatchTogetherPlayerStep> steps, WatchTogetherPlayerView player)
    {
        if (!player.IsPlaying)
        {
            steps.Add(new(WatchTogetherPlayerStepKind.Play));
        }
    }

    private static void AddRate(List<WatchTogetherPlayerStep> steps, WatchTogetherPlayerView player, double rate)
    {
        if (rate > 0d && Math.Abs(player.Rate - rate) > RateTolerance)
        {
            steps.Add(new(WatchTogetherPlayerStepKind.SetRate, rate));
        }
    }
}
