namespace MediaEngine.Web.Services.LiveTv;

/// <summary>
/// Turns the playlist address the Engine hands out for a live stream (<c>/stream/hls/{grant}/{streamId}/playlist.m3u8</c>) into the address the
/// player uses on the Dashboard's own origin (<c>/engine-hls/...</c>, the signed adaptive route), so the player never talks to the Engine
/// directly. Any other shape is not a stream address and gives null.
/// </summary>
public static class LiveTvStreamUrl
{
    private const string EnginePrefix = "/stream/hls/";
    private const string DashboardPrefix = "/engine-hls/";

    public static string? ForPlayer(string? engineUrl)
    {
        if (string.IsNullOrWhiteSpace(engineUrl))
        {
            return null;
        }

        var path = engineUrl.Trim();
        if (path.StartsWith("/api/v1/stream/hls/", StringComparison.OrdinalIgnoreCase))
        {
            path = path["/api/v1".Length..];
        }

        return path.StartsWith(EnginePrefix, StringComparison.OrdinalIgnoreCase)
            ? DashboardPrefix + path[EnginePrefix.Length..]
            : null;
    }
}
