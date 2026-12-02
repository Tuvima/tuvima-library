using System.Globalization;

namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>
/// When background conversion may run (spec section 6b, D5, D9, D11). All times are the computer's wall clock: callers pass local
/// time. A person watching is never blocked by these rules; they only decide whether background work may start.
/// </summary>
public static class ConversionSchedule
{
    /// <summary>
    /// True when a background (automatic) conversion may start: Mobile versions is on, nothing is paused, and it is an active
    /// hour, or "also when idle" is on and nobody is playing and no ingestion is running. Pause blocks everything.
    /// </summary>
    public static bool CanStartBackground(
        DateTimeOffset now,
        MobileVersionSettings settings,
        bool isSomeonePlaying,
        bool isIngesting,
        bool isPaused)
    {
        if (!settings.Enabled || isPaused)
        {
            return false;
        }
        if (settings.ActiveHours.IsActiveAt(now))
        {
            return true;
        }
        return settings.AlsoWhenIdle && !isSomeonePlaying && !isIngesting;
    }

    /// <summary>"Make now": ignores the hours and the idle rule (and whether automatic conversion is on), but never Pause.</summary>
    public static bool CanStartOnDemand(bool isPaused) => !isPaused;

    /// <summary>
    /// The sentence Settings shows for the job: "Running until 5:00 AM", "Waiting for 1:00 AM", "Paused until 3 PM",
    /// "Paused: someone is watching".
    /// </summary>
    public static string StateText(
        DateTimeOffset now,
        MobileVersionSettings settings,
        bool isSomeonePlaying,
        bool isIngesting,
        bool isPaused)
    {
        if (isPaused)
        {
            if (settings.PausedUntil is { } until && !settings.IsPausedUntilResumed)
            {
                return "Paused until " + FormatPauseEnd(until, now);
            }
            return settings.IsPausedUntilResumed ? "Paused until resumed" : "Paused";
        }
        if (!settings.Enabled)
        {
            return "Off";
        }

        var inActiveHour = settings.ActiveHours.IsActiveAt(now);
        if (inActiveHour)
        {
            return settings.ActiveHours.ActiveRunEnd(now) is { } end
                ? "Running until " + FormatHour(end)
                : "Running";
        }

        if (settings.AlsoWhenIdle)
        {
            if (isSomeonePlaying)
            {
                return "Paused: someone is watching";
            }
            if (isIngesting)
            {
                return "Paused: the library is being scanned";
            }
            return "Running while idle";
        }

        if (settings.ActiveHours.NextActiveStart(now) is { } start)
        {
            return "Waiting for " + FormatWaitingStart(start, now);
        }
        return "Waiting: no active hours are set";
    }

    /// <summary>
    /// Whole minutes one film will take at the measured speed, rounded up (a 2-hour film at 3 times real time is 40 minutes).
    /// Null when there is no usable speed or the film has no length.
    /// </summary>
    public static int? EstimateMinutes(TimeSpan filmDuration, double timesRealTime)
    {
        if (!double.IsFinite(timesRealTime) || timesRealTime <= 0 || filmDuration <= TimeSpan.Zero)
        {
            return null;
        }
        return (int)Math.Ceiling(filmDuration.TotalMinutes / timesRealTime);
    }

    // "5:00 AM": the top of an hour, always with minutes (Running and Waiting lines).
    private static string FormatHour(DateTimeOffset moment)
        => FormatClock(moment, alwaysShowMinutes: true);

    // A start more than a day away names its weekday ("Tue 1:00 AM").
    private static string FormatWaitingStart(DateTimeOffset start, DateTimeOffset now)
        => start - now > TimeSpan.FromHours(24)
            ? start.ToString("ddd", CultureInfo.InvariantCulture) + " " + FormatHour(start)
            : FormatHour(start);

    // "3 PM", "3:30 PM"; a pause that ends on another day names the weekday.
    private static string FormatPauseEnd(DateTimeOffset until, DateTimeOffset now)
    {
        var clock = FormatClock(until, alwaysShowMinutes: false);
        return until.Date != now.Date
            ? until.ToString("ddd", CultureInfo.InvariantCulture) + " " + clock
            : clock;
    }

    private static string FormatClock(DateTimeOffset moment, bool alwaysShowMinutes)
    {
        var hour12 = moment.Hour % 12 == 0 ? 12 : moment.Hour % 12;
        var suffix = moment.Hour < 12 ? "AM" : "PM";
        return alwaysShowMinutes || moment.Minute != 0
            ? string.Create(CultureInfo.InvariantCulture, $"{hour12}:{moment.Minute:00} {suffix}")
            : string.Create(CultureInfo.InvariantCulture, $"{hour12} {suffix}");
    }
}
