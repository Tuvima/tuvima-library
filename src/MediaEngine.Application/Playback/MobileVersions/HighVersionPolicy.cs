namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>Whether a High version would add anything (spec D14, A9).</summary>
public static class HighVersionPolicy
{
    private const int HighHeightPx = 1080;

    /// <summary>
    /// False when the original is already 1080p or lower and plays on every device Library knows about: High would add nothing,
    /// so it is not offered and rules do not make it. An unknown height (0 or less) cannot be shown to add nothing, so it counts as useful.
    /// </summary>
    public static bool IsUseful(int originalHeightPx, bool originalCodecPlaysEverywhere)
        => originalHeightPx <= 0 || originalHeightPx > HighHeightPx || !originalCodecPlaysEverywhere;
}
