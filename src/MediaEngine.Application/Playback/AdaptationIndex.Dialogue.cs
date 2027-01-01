using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Models;

namespace MediaEngine.Application.Playback;

public sealed partial class AdaptationIndex
{
    // A scene can distribute the details from one paragraph across several
    // speakers. Count each clue once, ignoring common names and catchphrases.
    private sealed record Exchange(int Passage, long Start, long End, int Shared, double Strength);

    private bool SpecificPhrase(string[] dialogue, string[] passage, int length)
    {
        var required = length < 7 ? 3 : 2;
        for (var i = 0; i <= dialogue.Length - length; i++)
        {
            var phrase = dialogue.AsSpan(i, length);
            if (passage.AsSpan().IndexOf(phrase) >= 0 &&
                phrase.ToArray().Distinct().Count(w => w.Length >= 4 && Weight(w) >= 3.5) >= required)
            {
                return true;
            }
        }
        return false;
    }

    private static bool RelatedDetails(string[] words, string[] cueWords, HashSet<string> details)
    {
        // Scattered words alone can match a different conversation. Two
        // must be close in both versions, even when the speaker reverses them.
        for (var i = 0; i < words.Length; i++)
        {
            if (!details.Contains(words[i]))
            {
                continue;
            }
            for (var j = i + 1; j < words.Length && j <= i + 12; j++)
            {
                if (words[j] == words[i] || !details.Contains(words[j]))
                {
                    continue;
                }
                var a = Array.IndexOf(cueWords, words[i]);
                var b = Array.IndexOf(cueWords, words[j]);
                if (a >= 0 && b >= 0 && Math.Abs(a - b) <= 16)
                {
                    return true;
                }
            }
        }
        return false;
    }

    internal AdaptationCandidate[] AddExchanges(AdaptationCandidate[] original, IReadOnlyList<SubtitleLine> lines, CancellationToken ct)
    {
        if (original.Length >= 60)
        {
            return original;
        }
        var result = original.ToList();
        foreach (var item in Exchanges(lines, ct))
        {
            if (result.Count == 60)
            {
                break;
            }
            if (!result.Any(c => c.Screen.Start <= item.Screen.End && item.Screen.Start <= c.Screen.End ||
                c.Book.SpineIndex == item.Book.SpineIndex && c.Book.Start <= item.Book.End && item.Book.Start <= c.Book.End))
            {
                result.Add(item);
            }
        }
        return result.OrderBy(c => c.Screen.Start).Select((c, i) => c with { Index = i }).ToArray();
    }

    internal AdaptationCandidate[] Exchanges(IReadOnlyList<SubtitleLine> lines, CancellationToken ct)
    {
        if (_passages.Count < 100 || lines.Count is 0 or > 12000 || lines.Sum(l => (long)l.Text.Length) > 1000000)
        {
            return [];
        }
        var cues = lines.OrderBy(l => l.StartMs).ToArray();
        var details = cues.Select(l => ReadingSyncIndex.Words(l.Text).Where(t => t.Length >= 4 &&
            t is not ("should" or "would" or "must" or "might" or "thinking" or "feel" or "giving" or "making") &&
            _postings.TryGetValue(t, out var hits) && hits.Count <= 75).Distinct().ToArray()).ToArray();
        var options = new List<Exchange>();
        for (var i = 0; i < cues.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (details[i].Length == 0)
            {
                continue;
            }
            var terms = new HashSet<string>();
            var scores = new Dictionary<int, (int Shared, int Rare, double Strength)>();
            var length = 0;
            for (var j = i; j < cues.Length && j < i + 10; j++)
            {
                var cue = cues[j];
                length += cue.Text.Length + 1;
                if (cue.StartMs < 0 || cue.EndMs <= cue.StartMs || cue.EndMs > 86400000 ||
                    cue.EndMs - cues[i].StartMs > 30000 || cue.EndMs - cue.StartMs > 15000 ||
                    j > i && cue.StartMs - cues[j - 1].EndMs is < 0 or > 3000 ||
                    length > 600 || cue.Text.Contains('♪') || cue.Text.Contains('['))
                {
                    break;
                }
                var added = false;
                foreach (var term in details[j].Where(terms.Add))
                {
                    added = true;
                    var hits = _postings[term];
                    var weight = Weight(term);
                    foreach (var p in hits)
                    {
                        var old = scores.GetValueOrDefault(p);
                        scores[p] = (old.Shared + 1, old.Rare + (hits.Count <= 42 ? 1 : 0), old.Strength + weight);
                    }
                }
                if (!added || terms.Count < 4)
                {
                    continue;
                }
                var best = scores.MaxBy(x => x.Value.Strength);
                var passage = _passages[best.Key];
                if (best.Value.Shared < 4 || best.Value.Rare < 3 ||
                    !details[i].Any(passage.Terms.Contains) || !details[j].Any(passage.Terms.Contains) ||
                    scores.Any(x => !Nearby(x.Key, best.Key) && x.Value.Strength >= best.Value.Strength * .8))
                {
                    continue;
                }
                if (best.Value.Shared <= 5 && !RelatedDetails(passage.Words,
                    ReadingSyncIndex.Words(string.Join(" ", cues[i..(j + 1)].Select(l => l.Text))), terms))
                {
                    continue;
                }
                options.Add(new(best.Key, cues[i].StartMs, cue.EndMs, best.Value.Shared, best.Value.Strength));
            }
        }
        var result = new List<AdaptationCandidate>();
        foreach (var hit in options.OrderByDescending(o => o.Strength).ThenBy(o => o.End - o.Start))
        {
            var p = _passages[hit.Passage];
            if (result.Any(c => c.Screen.Start <= hit.End && hit.Start <= c.Screen.End ||
                c.Book.SpineIndex == p.Spine && Math.Abs(c.Book.Start - p.Offset) < Width))
            {
                continue;
            }
            result.Add(new(result.Count, new(PlacementKind.Time, hit.Start, hit.End),
                new(PlacementKind.Passage, p.Offset, p.Offset + p.Words.Length - 1, p.Spine, ReadingSyncIndex.Check(p.Words)),
                AlignmentEvidence.Similarity, hit.Shared, 0, Math.Round(hit.Strength / (hit.Strength + 50), 4)));
            if (result.Count == 60)
            {
                break;
            }
        }
        return result.ToArray();
    }
}
