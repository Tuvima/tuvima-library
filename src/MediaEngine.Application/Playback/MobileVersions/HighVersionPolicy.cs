using MediaEngine.Contracts.Authentication;

namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>Whether a High version would add anything, and what one costs (spec D14, A9).</summary>
public static class HighVersionPolicy
{
    private const int HighHeightPx = 1080;

    /// <summary>About how much room one hour of High takes (spec D14).</summary>
    public const double GigabytesPerHour = 2.5;

    /// <summary>The plain reason shown when High is not offered for a film.</summary>
    public const string AddsNothingReason = "High would add nothing: this film is already 1080p or lower and plays on every device Library knows about.";

    /// <summary>
    /// False when the original is already 1080p or lower and plays on every device Library knows about: High would add nothing,
    /// so it is not offered and rules do not make it. An unknown height (0 or less) cannot be shown to add nothing, so it counts as useful.
    /// </summary>
    public static bool IsUseful(int originalHeightPx, bool originalCodecPlaysEverywhere)
        => originalHeightPx <= 0 || originalHeightPx > HighHeightPx || !originalCodecPlaysEverywhere;

    /// <summary>About how many bytes a High version of a film this long takes.</summary>
    public static long EstimateBytes(double durationSeconds) =>
        durationSeconds > 0 ? (long)(durationSeconds / 3600.0 * GigabytesPerHour * 1024 * 1024 * 1024) : 0;

    /// <summary>
    /// True when a film's picture codec plays on every device Library knows about. A device that has not said what it plays is left out of the
    /// answer; when no device has said anything, only H.264 counts as playing everywhere. An unknown codec is never "everywhere".
    /// </summary>
    public static bool CodecPlaysEverywhere(string? videoCodec, IReadOnlyList<ClientCapabilitiesDto> devices)
    {
        var codec = Normalise(videoCodec);
        if (codec.Length == 0)
        {
            return false;
        }

        var reporting = devices.Where(device => device.VideoCodecs.Count > 0).ToList();
        return reporting.Count == 0
            ? codec == "h264"
            : reporting.All(device => device.VideoCodecs.Any(listed => Normalise(listed) == codec));
    }

    private static string Normalise(string? codec) => (codec ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "avc" or "avc1" or "h.264" => "h264",
        "h265" or "h.265" or "hev1" or "hvc1" => "hevc",
        var other => other,
    };
}
