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

    /// <summary>True while "Run now" is in force: waiting automatic work runs outside the active hours (never through a pause) until it is done.</summary>
    bool RunNowActive { get; }

    /// <summary>Starts or ends "Run now". It also ends by itself when a pause is set or the waiting work is done.</summary>
    void SetRunNow(bool active);
}

/// <summary>Reads who is watching from the playback activity list and whether ingestion is working from the ingestion progress feed.</summary>
public sealed class MobileVersionActivity(
    TimeProvider clock,
    PlaybackActivityRegistry playback,
    IIngestionQueueProgressService ingestion) : IMobileVersionActivity
{
    private int _running;
    private int _runNow;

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

    public bool RunNowActive => Volatile.Read(ref _runNow) != 0;

    internal void SetRunning(int count) => Volatile.Write(ref _running, count);

    public void SetRunNow(bool active) => Volatile.Write(ref _runNow, active ? 1 : 0);
}
