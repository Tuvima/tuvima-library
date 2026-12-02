using MediaEngine.Contracts.WatchTogether;

namespace MediaEngine.Web.Services.WatchTogether;

/// <summary>One look at this player: is it playing, where, how fast, and when.</summary>
public readonly record struct WatchTogetherPlayerSample(bool IsPlaying, double Position, double Rate, DateTimeOffset At);

/// <summary>What this person just did to their own player that the room should hear about.</summary>
public readonly record struct WatchTogetherLocalAction(string Action, double Position, double Rate);

/// <summary>
/// Tells "this person paused, played, jumped or changed the speed" apart from "the player did that because the room told it to". Anyone may
/// pause or seek (spec D5), so a person's own action goes to the room; what the room itself caused never echoes back. Kept pure: the bridge
/// feeds it a sample each tick and calls <see cref="Applied"/> whenever it changes the player itself.
/// </summary>
public sealed class WatchTogetherLocalActionDetector
{
    /// <summary>After the bridge moves the player, the player settles for this long before its movement counts as the person's own.</summary>
    public static readonly TimeSpan QuietAfterApply = TimeSpan.FromSeconds(2);

    /// <summary>A position this far from where playing would have taken it is a jump the person made (a drag on the timeline, a skip).</summary>
    public const double JumpSeconds = 2.5d;

    private const double RateTolerance = 0.01d;

    private WatchTogetherPlayerSample? _last;
    private DateTimeOffset _quietUntil = DateTimeOffset.MinValue;

    /// <summary>Forget everything (a new title or a new room starts from what the player shows next).</summary>
    public void Reset()
    {
        _last = null;
        _quietUntil = DateTimeOffset.MinValue;
    }

    /// <summary>The bridge changed the player itself: take the new state as the starting point and ignore its settling.</summary>
    public void Applied(WatchTogetherPlayerSample now)
    {
        _last = now;
        _quietUntil = now.At + QuietAfterApply;
    }

    public WatchTogetherLocalAction? Observe(WatchTogetherPlayerSample sample)
    {
        var last = _last;
        _last = sample;
        if (last is not { } before || sample.At < _quietUntil)
        {
            return null;
        }

        if (before.IsPlaying != sample.IsPlaying)
        {
            return new(sample.IsPlaying ? WatchTogetherControlActions.Play : WatchTogetherControlActions.Pause, sample.Position, sample.Rate);
        }

        var expected = before.Position + (before.IsPlaying ? (sample.At - before.At).TotalSeconds * before.Rate : 0d);
        if (Math.Abs(sample.Position - expected) > JumpSeconds)
        {
            return new(WatchTogetherControlActions.Seek, sample.Position, sample.Rate);
        }

        if (Math.Abs(sample.Rate - before.Rate) > RateTolerance)
        {
            return new(WatchTogetherControlActions.Speed, sample.Position, sample.Rate);
        }

        return null;
    }
}
