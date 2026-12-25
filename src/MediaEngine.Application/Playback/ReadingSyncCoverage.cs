using System.Text.Json;
using MediaEngine.Contracts.Playback;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Playback;

// Each call covers one recording of one book revision. Retain the underlying
// observations so later checks can improve the choice without rewriting history.
internal static class ReadingSyncCoverage
{
    internal static ReadingSyncAnchorDto[] Read(IEnumerable<string> windows) =>
        Reconcile(windows.SelectMany(json => JsonSerializer.Deserialize<ReadingSyncAnchorDto[]>(json) ?? []));

    internal static ReadingSyncAnchorDto[] Reconcile(IEnumerable<ReadingSyncAnchorDto> observations)
    {
        var passages = new List<ReadingSyncAnchorDto>();
        var sentences = new List<ReadingSyncAnchorDto>();
        foreach (var anchor in observations)
        {
            (anchor.IsSentence ? sentences : passages).Add(anchor);
        }

        foreach (var group in sentences.GroupBy(a => (a.SpineIndex, a.FirstWord, a.LastWord, a.WordCheck)))
        {
            var sorted = group.OrderBy(a => a.StartMs).ThenBy(a => a.EndMs).ToArray();
            for (var first = 0; first < sorted.Length;)
            {
                // Bound drift against the first observation, never chain across
                // repeated readings. Choose a real take, including its context.
                var next = first + 1;
                while (next < sorted.Length && sorted[next].StartMs < sorted[first].EndMs &&
                       sorted[next].StartMs - sorted[first].StartMs <= 1000 &&
                       Math.Abs(sorted[next].EndMs - sorted[first].EndMs) <= 1000)
                {
                    next++;
                }
                passages.Add(sorted[first + (next - first - 1) / 2]);
                first = next;
            }
        }
        return passages.OrderBy(a => a.StartMs).ToArray();
    }
}

// Activity stays in memory. Multiple playback ticks on one pass are a
// single visit. Consume one opportunity per return, including cache hits.
internal sealed class ReadingSyncVisits
{
    private readonly Dictionary<(SyncPair Pair, long Bucket), (long Last, bool Returned)> _recent = [];
    private readonly Lock _gate = new();

    internal void Visit(SyncPair pair, long target, long now)
    {
        lock (_gate)
        {
            var key = (pair, target / 24000);
            var returning = _recent.TryGetValue(key, out var prior) &&
                now - prior.Last < 86400000 && (prior.Returned || now - prior.Last >= 30000);
            _recent[key] = (now, returning);
            if (_recent.Count > 128)
            {
                _recent.Remove(_recent.MinBy(entry => entry.Value.Last).Key);
            }
        }
    }

    internal (SyncPair Pair, long Center)? Take(long now)
    {
        lock (_gate)
        {
            foreach (var (key, visit) in _recent)
            {
                if (visit.Returned && now - visit.Last is >= 60000 and < 86400000)
                {
                    _recent.Remove(key);
                    return (key.Pair, key.Bucket * 24000 + 12000);
                }
            }
            return null;
        }
    }

    internal void Clear()
    {
        lock (_gate)
        {
            _recent.Clear();
        }
    }
}
