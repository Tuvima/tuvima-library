using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Models;

namespace MediaEngine.Application.LiveTv;

/// <summary>
/// How one live stream is made for one player, decided by the playback decision ladder in the shell (spec live-tv-and-dvr D4): copy or encode the
/// picture, keep or convert the sound, and the largest picture. A live stream is always cut into pieces (repackaged at the lightest), because
/// pause and rewind need the pieces; "direct" never applies to live.
/// </summary>
/// <param name="Rung">One of <see cref="PlaybackRungs"/>: repackage, convert sound or encode picture.</param>
/// <param name="Code">A short fixed word for the log.</param>
/// <param name="CopyVideo">True when the picture is copied as it arrives.</param>
/// <param name="CopyAudio">True when the sound is copied as it arrives.</param>
/// <param name="AudioCodec">The FFmpeg sound encoder when the sound is converted ("aac", "ac3", "eac3").</param>
/// <param name="AudioChannels">The most channels the converted sound keeps.</param>
/// <param name="MaxHeight">The tallest picture the player or the connection takes, or null for the source's own.</param>
/// <param name="Path">How the stream is made, in the words every player shows.</param>
public sealed record LiveStreamPlan(
    string Rung, string Code, bool CopyVideo, bool CopyAudio, string AudioCodec, int AudioChannels, int? MaxHeight, PlaybackPathDto Path);

/// <summary>Looks at a channel's stream to learn what is in it, so the ladder can choose how to play it.</summary>
public interface ILiveStreamProbe
{
    /// <summary>The stream's picture and sound, or null when it could not be read in time (the Engine then encodes, which always plays).</summary>
    Task<MediaProbeResult?> ProbeAsync(string address, TimeSpan timeout, CancellationToken ct);
}

/// <summary>What the packager is asked to make.</summary>
/// <param name="Address">The channel's stream address. Never logged.</param>
/// <param name="Directory">Where the pieces and the playlist are written.</param>
/// <param name="SegmentSeconds">The length of each piece.</param>
/// <param name="ListSegments">How many pieces the playlist keeps (the rewind window); older pieces are removed.</param>
public sealed record LiveStreamRun(string Address, LiveStreamPlan Plan, string Directory, int SegmentSeconds, int ListSegments);

/// <summary>
/// Turns a live stream into HLS pieces and a playlist until told to stop. <see cref="RunAsync"/> returns when the stream ends or is stopped; it
/// never returns an address in its error text.
/// </summary>
public interface ILiveStreamPackager
{
    /// <summary>The name of the playlist the packager writes into <see cref="LiveStreamRun.Directory"/>.</summary>
    const string PlaylistName = "index.m3u8";

    Task<LiveStreamEnd> RunAsync(LiveStreamRun run, CancellationToken ct);
}

/// <summary>How a packager run ended. <see cref="Detail"/> is for "Show details" and is free of addresses.</summary>
public sealed record LiveStreamEnd(bool Ok, string? Detail);
