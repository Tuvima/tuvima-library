using MediaEngine.Application.Services;
using MediaEngine.Contracts.Playback;

namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>
/// What the Engine is doing right now that the conversion schedule cares about (spec D5, D11, section 6b): whether someone is watching and
/// whether the library is being scanned. Settings words and the conversion work read the same answer.
/// </summary>
public interface IMobileVersionActivity
{
    /// <summary>True while a player is playing a film or a conversion for a viewer is running.</summary>
    bool IsSomeonePlaying { get; }

    /// <summary>True while the library is being scanned and identified.</summary>
    bool IsIngesting { get; }

    /// <summary>How many versions are being made right now.</summary>
    int RunningCount { get; }
}

/// <summary>Reads who is watching from the playback activity list and whether ingestion is working from the ingestion progress feed.</summary>
public sealed class MobileVersionActivity(
    TimeProvider clock,
    PlaybackActivityRegistry playback,
    IIngestionQueueProgressService ingestion) : IMobileVersionActivity
{
    private int _running;

    /// <summary>A paused player counts as watching for this long: someone who paused a film is coming back.</summary>
    internal static readonly TimeSpan PausedPlayerCounts = TimeSpan.FromMinutes(15);

    public bool IsSomeonePlaying
    {
        get
        {
            var now = clock.GetUtcNow();
            return playback.Watches.Any(watch => PlaybackActivityRegistry.IsLive(watch, now, PausedPlayerCounts))
                || playback.Encodes.Any(encode => encode.Kind == PlayingNowKinds.PlaybackEncode);
        }
    }

    public bool IsIngesting => ingestion.Current is { State: "working" };

    public int RunningCount => Volatile.Read(ref _running);

    internal void SetRunning(int count) => Volatile.Write(ref _running, count);
}
