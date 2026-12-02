using System.Text;
using MediaEngine.Storage.LiveTv;

namespace MediaEngine.Application.LiveTv;

public enum TunerUseKind
{
    /// <summary>Someone is watching a channel live.</summary>
    Live,

    /// <summary>A recording is running.</summary>
    Recording,
}

/// <summary>One thing using one stream of a source.</summary>
/// <param name="Id">The live stream id or the recording id.</param>
public sealed record TunerUse(
    Guid Id, TunerUseKind Kind, Guid SourceId, string ChannelName, string? Title, Guid? ProfileId, string? ProfileName, DateTimeOffset StartedAt);

/// <summary>What a refusal says: the sentence, the source, its limit and what is using it.</summary>
public sealed record LiveTvBusy(Guid SourceId, string SourceName, int Limit, string Message, IReadOnlyList<TunerUse> InUse);

/// <summary>
/// Counts the streams of each source that are in use right now, live viewing and recording alike (spec live-tv-and-dvr D7, D12): a tuner has as
/// many as it has tuners, an IPTV provider as many as the person set, and a recording from IPTV counts like a tuner. Nothing is ever started
/// past the limit, and a refusal names what is using the streams.
/// </summary>
public sealed class LiveTvTunerLedger
{
    /// <summary>The choice every busy sentence ends with.</summary>
    public const string StopOneToContinue = " Stop one to continue.";

    private readonly object _gate = new();
    private readonly List<TunerUse> _uses = [];

    /// <summary>Takes a stream for <paramref name="use"/>, or says the source is full and what is using it. Taking the same id twice is one use.</summary>
    public bool TryReserve(LiveTvSource source, TunerUse use, out LiveTvBusy? busy)
    {
        lock (_gate)
        {
            if (_uses.Any(existing => existing.Id == use.Id))
            {
                busy = null;
                return true;
            }

            var current = _uses.Where(existing => existing.SourceId == source.Id).ToList();
            if (current.Count >= Math.Max(1, source.MaxStreams))
            {
                busy = new LiveTvBusy(source.Id, source.Name, Math.Max(1, source.MaxStreams), BuildMessage(source, current), current);
                return false;
            }

            _uses.Add(use);
            busy = null;
            return true;
        }
    }

    /// <summary>Gives a stream back. False when it was not held.</summary>
    public bool Release(Guid id)
    {
        lock (_gate)
        {
            return _uses.RemoveAll(use => use.Id == id) > 0;
        }
    }

    public IReadOnlyList<TunerUse> InUse(Guid sourceId)
    {
        lock (_gate)
        {
            return [.. _uses.Where(use => use.SourceId == sourceId).OrderBy(use => use.StartedAt)];
        }
    }

    public bool IsHeld(Guid id)
    {
        lock (_gate)
        {
            return _uses.Any(use => use.Id == id);
        }
    }

    /// <summary>The plain sentence for a full source, naming what is using it, for example "Both tuners on HDHomeRun are busy: Alex is watching KABC and News at Ten is recording on KNBC. Stop one to continue."</summary>
    public static string BuildMessage(LiveTvSource source, IReadOnlyList<TunerUse> uses)
    {
        var limit = Math.Max(1, source.MaxStreams);
        var subject = (source.Kind, limit) switch
        {
            (LiveTvSourceKinds.NetworkTuner, 1) => $"The tuner on {source.Name} is busy",
            (LiveTvSourceKinds.NetworkTuner, 2) => $"Both tuners on {source.Name} are busy",
            (LiveTvSourceKinds.NetworkTuner, _) => $"All {limit} tuners on {source.Name} are busy",
            (_, 1) => $"The one stream {source.Name} allows is in use",
            (_, 2) => $"Both streams {source.Name} allows are in use",
            _ => $"All {limit} streams {source.Name} allows are in use",
        };

        var text = new StringBuilder(subject);
        if (uses.Count > 0)
        {
            text.Append(": ").Append(JoinWithAnd(uses.Select(Describe)));
        }

        return text.Append('.').Append(StopOneToContinue).ToString();
    }

    private static string Describe(TunerUse use) => use.Kind == TunerUseKind.Recording
        ? $"{use.Title ?? "A recording"} is recording on {use.ChannelName}"
        : $"{use.ProfileName ?? "Someone"} is watching {use.ChannelName}";

    private static string JoinWithAnd(IEnumerable<string> parts)
    {
        var list = parts.ToList();
        return list.Count switch
        {
            0 => string.Empty,
            1 => list[0],
            _ => string.Join(", ", list.Take(list.Count - 1)) + " and " + list[^1],
        };
    }
}
