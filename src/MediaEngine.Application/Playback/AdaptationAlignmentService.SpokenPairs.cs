using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Models;

namespace MediaEngine.Application.Playback;

public sealed partial class AdaptationAlignmentService
{
    internal sealed partial class DialogueBook
    {
        private readonly record struct Fragment(string A, string B, string C, string D);
        private readonly record struct Spot(int Section, int Word);

        // Two short phrases can survive an edit even when the words between
        // them change. A single short fragment never establishes a pairing.
        internal IEnumerable<AdaptationCandidate> SpokenPairs(SubtitleLine[] speech, CancellationToken ct)
        {
            var words = new List<string>();
            var times = new List<SubtitleLine>();
            var groups = new List<int>();
            var group = 0;
            foreach (var cue in speech)
            {
                ct.ThrowIfCancellationRequested();
                if (cue.StartMs < 0 || cue.EndMs <= cue.StartMs || cue.EndMs - cue.StartMs > 4000 ||
                    cue.EndMs > 86400000 || cue.Text.Contains('[') || cue.Text.Contains('♪'))
                {
                    group++;
                    continue;
                }
                if (times.Count > 0 && cue.StartMs - times[^1].EndMs is < 0 or > 3000)
                {
                    group++;
                }
                foreach (var token in ReadingSyncIndex.Words(cue.Text))
                {
                    times.Add(cue);
                    words.Add(token);
                    groups.Add(group);
                }
            }

            static Fragment At(IReadOnlyList<string> text, int i) => new(text[i], text[i + 1], text[i + 2], text[i + 3]);
            var tokens = words.ToArray();
            var locations = new Dictionary<Fragment, int>();
            for (var i = 0; i + 3 < words.Count; i++)
            {
                if (groups[i] != groups[i + 3])
                {
                    continue;
                }
                var fragment = At(words, i);
                if (!locations.TryAdd(fragment, i))
                {
                    locations[fragment] = -1;
                }
            }
            var spots = new Dictionary<int, Spot>();
            for (var s = 0; s < _words.Length; s++)
            {
                ct.ThrowIfCancellationRequested();
                var section = _words[s];
                for (var p = 0; p + 3 < section.Length; p++)
                {
                    if (locations.TryGetValue(At(section, p), out var i) && i >= 0 && !spots.TryAdd(i, new(s, p)))
                    {
                        spots[i] = new(-1, -1);
                    }
                }
            }
            foreach (var (i, first) in spots.OrderBy(k => k.Key))
            {
                ct.ThrowIfCancellationRequested();
                if (first.Section < 0)
                {
                    continue;
                }
                for (var j = i + 4; j <= i + 32 && j + 3 < words.Count && groups[i] == groups[j + 3] &&
                    times[j + 3].EndMs - times[i].StartMs <= 15000; j++)
                {
                    if (!spots.TryGetValue(j, out var last) || last.Section != first.Section ||
                        last.Word - first.Word is < 4 or > 36)
                    {
                        continue;
                    }
                    var section = _words[first.Section];
                    if (last.Word - first.Word == j - i &&
                        tokens.AsSpan(i, j + 4 - i)
                            .SequenceEqual(section.AsSpan(first.Word, last.Word + 4 - first.Word)))
                    {
                        continue;
                    }
                    var spoken = words.GetRange(i, j + 4 - i);
                    var written = section[first.Word..(last.Word + 4)];
                    if (spoken.Any(Negative) || spoken.Count(w => w.Length > 3) < 3)
                    {
                        continue;
                    }
                    var a = words.GetRange(i, 4).Select(Detail).Where(k => k.Length > 0).ToArray();
                    var b = words.GetRange(j, 4).Select(Detail).Where(k => k.Length > 0).ToArray();
                    if (a.Length == 0 || b.Length == 0 || a.Union(b).Count() < 3)
                    {
                        continue;
                    }
                    // A cut may drop an entire clause. Veto denials attached to
                    // either quote or a shared action, not unrelated omitted prose.
                    var actions = spoken.Select(Key).Where(k => k.StartsWith('@')).ToArray();
                    if (written.Take(4).Any(Negative) ||
                        section.Skip(Math.Max(0, first.Word - 2)).Take(Math.Min(2, first.Word)).Any(Negative) ||
                        written.Skip(Math.Max(0, written.Length - 6)).Any(Negative) ||
                        Denied(section, first.Word, written.Length, actions))
                    {
                        continue;
                    }
                    var start = Math.Max(0, first.Word - 25);
                    var span = section[start..Math.Min(section.Length, start + 90)];
                    yield return new(0, new(PlacementKind.Time, times[i].StartMs, times[j + 3].EndMs),
                        new(PlacementKind.Passage, start, start + span.Length - 1, first.Section, ReadingSyncIndex.Check(span)),
                        AlignmentEvidence.Similarity, written.Intersect(spoken).Count(), 4, Math.Round(8d / Math.Max(written.Length, spoken.Count), 4));
                    break;
                }
            }
        }
    }
}
