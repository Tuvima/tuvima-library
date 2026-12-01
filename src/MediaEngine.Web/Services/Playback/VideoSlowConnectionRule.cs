namespace MediaEngine.Web.Services.Playback;

/// <summary>
/// When a video that keeps stalling is restarted so the Engine can send a smaller picture (slow-connection pictures, issue 1489).
/// The browser measures; this rule only decides whether a restart is worth doing.
/// </summary>
public static class VideoSlowConnectionRule
{
    /// <summary>At most one restart for this reason per film in this long.</summary>
    public static readonly TimeSpan RestartCooldown = TimeSpan.FromSeconds(90);

    private const double KilobitsPerMegabit = 1000d;

    private const double ClearlySlower = 0.7;

    /// <summary>
    /// The connection speed in megabits per second, from the best evidence the browser has: the adaptive player's own bandwidth estimate;
    /// else the rate its buffer grew (seconds of film per second of waiting) times the stream's bitrate; else the transfer sizes of the
    /// stream's requests. Null when none of them can be worked out.
    /// </summary>
    public static double? SpeedMbps(double? hlsMbps, double? bufferedSecondsPerSecond, int? streamBitrateKbps, double? transferMbps)
    {
        if (hlsMbps is > 0 && double.IsFinite(hlsMbps.Value))
        {
            return hlsMbps;
        }

        if (bufferedSecondsPerSecond is { } growth && double.IsFinite(growth) && growth > 0 && streamBitrateKbps is > 0)
        {
            return growth * streamBitrateKbps.Value / 1000d;
        }

        return transferMbps is > 0 && double.IsFinite(transferMbps.Value) ? transferMbps : null;
    }

    /// <summary>
    /// True when a restart can give a smaller picture: the speed is known, the film's bitrate is known, the speed is below the film's
    /// bitrate (at or above it there is nothing to gain), and the last restart for this film (null when there was none) was long enough ago.
    /// </summary>
    public static bool ShouldRestart(double? speedMbps, int? streamBitrateKbps, TimeSpan? sinceLastRestartOfThisFilm, double? lastRestartSpeedMbps = null)
    {
        if (speedMbps is not > 0 || !double.IsFinite(speedMbps.Value) || streamBitrateKbps is not > 0)
        {
            return false;
        }

        if (speedMbps.Value * KilobitsPerMegabit >= streamBitrateKbps.Value)
        {
            return false;
        }

        // A film already restarted for a slow connection is restarted again only when the connection is clearly slower than it was then:
        // at about the same speed the Engine would send the same picture again and the restart would only interrupt the film.
        if (lastRestartSpeedMbps is > 0 && speedMbps.Value > lastRestartSpeedMbps.Value * ClearlySlower)
        {
            return false;
        }

        return sinceLastRestartOfThisFilm is null || sinceLastRestartOfThisFilm.Value >= RestartCooldown;
    }
}
