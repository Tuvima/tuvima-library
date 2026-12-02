using MediaEngine.Contracts.WatchTogether;

namespace MediaEngine.Api.Services.WatchTogether;

/// <summary>
/// The numbers behind Watch Together's sync (watch-together spec D5, D9 and section 4). The Engine is the clock: it knows where the room
/// is now, each player reports where it is, and <see cref="WatchTogetherSyncPlanner"/> turns the difference into one instruction.
/// </summary>
public static class WatchTogetherSyncRules
{
    /// <summary>A player within this many seconds of the room is left alone (D5: "about 1.5 seconds").</summary>
    public const double ToleranceSeconds = 1.5d;

    /// <summary>Between the tolerance and this, a player catches up with a small speed nudge; beyond it, it jumps. Past it the app may also say "Catching up" (section 4).</summary>
    public const double NudgeLimitSeconds = 3d;

    /// <summary>How much faster or slower a nudging player plays (15%).</summary>
    public const double NudgeFraction = 0.15d;

    /// <summary>A nudge that has not closed the gap by now gives way to a jump.</summary>
    public static readonly TimeSpan MaxNudgeDuration = TimeSpan.FromSeconds(15);

    /// <summary>The room never waits longer than this for one slow member (D9).</summary>
    public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(10);

    /// <summary>A member heard from nothing for this long is treated as gone, so a crashed app cannot hold a room open.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(30);

    /// <summary>Most people in one room. Every one of them streams from this computer, so the host's upload is the real limit (D10).</summary>
    public const int MaxMembers = 10;
}

/// <summary>What one player should do now, and what the Engine remembers about the nudge it is running.</summary>
internal readonly record struct WatchTogetherSyncDecision(
    string Action,
    double TargetPositionSeconds,
    double SpeedFactor,
    double DriftSeconds,
    bool ShowCatchingUp,
    DateTimeOffset? NudgeSince);

/// <summary>
/// The drift rule, with no state of its own. While the room plays: within 1.5 seconds do nothing; up to 3 seconds out, nudge the speed by
/// 15% towards the room; further out, or after a nudge that ran 15 seconds without closing the gap, jump to the room's position. While the
/// room is paused or waiting, the player holds at the room's position.
/// </summary>
internal static class WatchTogetherSyncPlanner
{
    public static WatchTogetherSyncDecision Plan(
        string roomState,
        double roomPositionSeconds,
        double roomRate,
        double memberPositionSeconds,
        DateTimeOffset? nudgeSince,
        DateTimeOffset now)
    {
        var drift = memberPositionSeconds - roomPositionSeconds;
        var distance = Math.Abs(drift);

        if (!string.Equals(roomState, WatchTogetherPlayStates.Playing, StringComparison.Ordinal))
        {
            return new(WatchTogetherAdviceKinds.Hold, roomPositionSeconds, roomRate, drift, ShowCatchingUp: false, NudgeSince: null);
        }

        if (distance <= WatchTogetherSyncRules.ToleranceSeconds)
        {
            return new(WatchTogetherAdviceKinds.None, roomPositionSeconds, roomRate, drift, false, null);
        }

        var nudgeFresh = nudgeSince is null || now - nudgeSince.Value < WatchTogetherSyncRules.MaxNudgeDuration;
        if (distance <= WatchTogetherSyncRules.NudgeLimitSeconds && nudgeFresh)
        {
            var factor = drift < 0
                ? roomRate * (1d + WatchTogetherSyncRules.NudgeFraction)
                : roomRate * (1d - WatchTogetherSyncRules.NudgeFraction);
            return new(WatchTogetherAdviceKinds.Nudge, roomPositionSeconds, factor, drift, false, nudgeSince ?? now);
        }

        return new(
            WatchTogetherAdviceKinds.Seek,
            roomPositionSeconds,
            roomRate,
            drift,
            ShowCatchingUp: distance > WatchTogetherSyncRules.NudgeLimitSeconds,
            NudgeSince: null);
    }
}
