using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Models;

namespace MediaEngine.Application.Playback;

public sealed partial class AdaptationAlignmentService
{
    internal sealed partial class DialogueBook
    {
        // A screenplay may condense several paragraphs. Rank the wider context
        // but place the preview only on a concentrated group of shared details.
        private Dictionary<string, List<(int Section, int Word)>>? _locations;

        private static string Detail(string word)
        {
            var key = Key(word);
            if (key is "very" or "much" or "down" or "many" or "yourself" or "having" or "while" or
                "suddenly" or "still" or "well" or "until" or "here" or "also" or "again" or "make" or
                "going" or "should" or "other" or "others" or "would" or "might" or "really" or
                "which" or "went" or "little" or "like" or "even" or "back" or "over" or "away")
            {
                return "";
            }
            if (word.Length == 3 && word is not ("the" or "and" or "his" or "her" or "him" or "she" or
                "its" or "you" or "our" or "was" or "has" or "had" or "can" or "any" or "all" or "are" or "but" or
                "for" or "out" or "did" or "who" or "how" or "one" or "two" or "now" or "too" or "why" or "get"))
            {
                return word;
            }
            return key.Length > 4 && key.EndsWith('s') && !key.EndsWith("ss", StringComparison.Ordinal)
                ? key[..^1] : key;
        }

        // A denial in another sentence is common in a full page of prose.
        // Withhold when it directly precedes one of the supporting details.
        private static bool Denied(string[] section, int start, int length, string[] clues)
        {
            var negative = -10;
            for (var i = Math.Max(0, start - 3); i < start + length; i++)
            {
                if (Negative(section[i]))
                {
                    negative = i;
                }
                else if (i >= start && i - negative <= 3 && clues.Contains(Detail(section[i])))
                {
                    return true;
                }
            }
            return false;
        }

        private Dictionary<string, List<(int Section, int Word)>> Locations(CancellationToken ct)
        {
            if (_locations != null)
            {
                return _locations;
            }
            Anchors(ct);
            var index = new Dictionary<string, List<(int, int)>>(StringComparer.Ordinal);
            for (var section = 0; section < _sceneWords!.Length; section++)
            {
                ct.ThrowIfCancellationRequested();
                var words = _sceneWords[section];
                for (var i = 0; i < words.Length; i++)
                {
                    var key = Detail(words[i]);
                    if (key.Length == 0)
                    {
                        continue;
                    }
                    if (!index.TryGetValue(key, out var hits))
                    {
                        index.Add(key, hits = []);
                    }
                    if (hits.Count <= 64)
                    {
                        hits.Add((section, i));
                    }
                }
            }
            return _locations = index;
        }

        internal IEnumerable<(AdaptationCandidate Item, string Text)> ContextMatches(IReadOnlyList<SubtitleLine> lines,
            int? spine, int? word, long? at, CancellationToken ct, string? trackLanguage = null)
        {
            if (_words.Sum(s => s.Length) < 500)
            {
                yield break;
            }
            var language = LanguageCode(trackLanguage);
            var index = Locations(ct);
            var terms = lines.Select(l => SceneWords(ReadingSyncIndex.Words(l.Text), language)).ToArray();
            var counts = terms.SelectMany(t => t).Select(Detail).CountBy(t => t).ToDictionary();
            for (var i = 0; i < lines.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var cue = lines[i];
                if (cue.StartMs < 0 || cue.EndMs <= cue.StartMs || cue.EndMs > 86400000 ||
                    cue.EndMs - cue.StartMs > 15000 || cue.Text.Length > 400 || cue.Text.Contains('♪') ||
                    cue.Text.Contains('[') || terms[i].Length is < 5 or > 48 || terms[i].Any(Negative) ||
                    spine == null && (cue.EndMs > at || at - cue.StartMs >= 45000))
                {
                    continue;
                }
                var keys = terms[i].Select(Detail).Where(k => k.Length > 0).Distinct().ToArray();
                var clues = keys.Where(k => index.TryGetValue(k, out var hits) && hits.Count <= 64).ToArray();
                if (clues.Length < 4 || clues.Count(k => counts[k] == 1) < 2)
                {
                    continue;
                }
                var hits = clues.SelectMany(k => index[k].Select(p => (p.Section, p.Word, Key: k)))
                    .OrderBy(p => p.Section).ThenBy(p => p.Word).ToArray();
                if (hits.Length > 256)
                {
                    continue;
                }
                // Compare against the whole book, even from a selected page.
                var ranked = new List<(int Section, int Start, double Score, int Shared)>();
                for (var h = 0; h < hits.Length; h++)
                {
                    var seed = hits[h];
                    if (index[seed.Key].Count > 16)
                    {
                        continue;
                    }
                    var nearby = new HashSet<string>();
                    var context = new HashSet<string>();
                    var start = Math.Max(0, seed.Word - 45);
                    foreach (var hit in hits)
                    {
                        if (hit.Section != seed.Section || Math.Abs(hit.Word - seed.Word) > 120)
                        {
                            continue;
                        }
                        context.Add(hit.Key);
                        if (hit.Word >= start && hit.Word < start + 90)
                        {
                            nearby.Add(hit.Key);
                        }
                    }
                    if (nearby.Count < 3 || context.Count < 4 || context.Count * 3 < keys.Length ||
                        context.Count(k => index[k].Count <= 16) < 2 || context.Count(k => counts[k] == 1) < 2 ||
                        keys.Any(k => k.StartsWith('@') && !context.Contains(k)))
                    {
                        continue;
                    }
                    var score = context.Sum(k => (nearby.Contains(k) ? 1d : .5) / Math.Log2(2 + index[k].Count));
                    ranked.Add((seed.Section, start, score, context.Count));
                }
                if (ranked.Count == 0)
                {
                    continue;
                }
                var best = ranked.MaxBy(r => r.Score);
                if (ranked.Any(r => (r.Section != best.Section || Math.Abs(r.Start - best.Start) >= 90) &&
                        r.Score >= best.Score * .8) ||
                    spine != null && (spine != best.Section || word == null || word < best.Start || word >= best.Start + 90))
                {
                    continue;
                }
                var section = _words[best.Section];
                var span = section[best.Start..Math.Min(section.Length, best.Start + 90)];
                var raw = ReadingSyncIndex.Words(cue.Text);
                if (word >= best.Start + span.Length || Denied(_sceneWords![best.Section], best.Start, span.Length, clues) ||
                    span.AsSpan().IndexOf(raw) >= 0 || Enumerable.Range(0, Math.Max(0, raw.Length - 8))
                        .Any(k => span.AsSpan().IndexOf(raw.AsSpan(k, 9)) >= 0))
                {
                    continue;
                }
                yield return (new(0, new(PlacementKind.Time, cue.StartMs, cue.EndMs),
                    new(PlacementKind.Passage, best.Start, best.Start + span.Length - 1, best.Section, ReadingSyncIndex.Check(span)),
                    AlignmentEvidence.Similarity, best.Shared, 0, Math.Round((double)best.Shared / keys.Length, 4)), cue.Text);
            }
        }
    }
}
