using System.Net;
using System.Text.RegularExpressions;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Models;
using VersOne.Epub;

namespace MediaEngine.Application.Playback;

/// <summary>Optional in-process encoder. Never route private excerpts to a provider.</summary>
public interface ILocalPassageEncoder
{
    float[][] Encode(IReadOnlyList<string> windows, CancellationToken ct);
}

/// <summary>Build once per EPUB revision. Word coordinates use the same normalization as Reading Sync.</summary>
public sealed partial class AdaptationIndex
{
    private const int Width = 90;
    private static readonly Regex Tags = new("<[^>]+>", RegexOptions.NonBacktracking);
    private static readonly Regex Contents = new(
        @"<title[^>]*>\s*(?:table of )?contents\s*</title>|<nav\b[^>]*epub:type\s*=\s*['""]toc['""]",
        RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private readonly List<Passage> _passages = [];
    private readonly Dictionary<string, List<int>> _postings = new(StringComparer.Ordinal);
    private readonly ILocalPassageEncoder? _encoder;
    private readonly float[][]? _vectors;
    private sealed record Passage(int Spine, int Offset, string[] Words, HashSet<string> Terms);
    private sealed record Window(long Start, SubtitleLine[] Cues, string[] Words);
    private sealed record Hit(int Passage, double Score, double Margin, int Shared, int Phrase, Window Source);

    public static async Task<AdaptationIndex> LoadAsync(string path, CancellationToken ct, ILocalPassageEncoder? encoder = null)
    {
        var (sections, _) = await ReadSectionsAsync(path).ConfigureAwait(false);
        return encoder == null ? new AdaptationIndex(sections, ct) : new AdaptationIndex(sections, ct, encoder);
    }

    internal static async Task<(string[] Sections, string? Language)> ReadSectionsAsync(string path)
    {
        var epub = await EpubReader.ReadBookAsync(path).ConfigureAwait(false);
        return (epub.ReadingOrder.Select(section => SectionText(section.Content ?? "")).ToArray(),
            epub.Schema?.Package?.Metadata?.Languages?.FirstOrDefault());
    }

    // Keep a slot for navigation documents. Removing the spine entry would shift reader positions.
    internal static string SectionText(string html)
    {
        var text = WebUtility.HtmlDecode(Tags.Replace(html, " "));
        return text.Length < 20000 && Contents.IsMatch(html) ? "" : text;
    }

    internal AdaptationIndex(IEnumerable<string> sections, CancellationToken ct)
    {
        var spine = -1;
        foreach (var text in sections)
        {
            ct.ThrowIfCancellationRequested();
            spine++;
            var words = ReadingSyncIndex.Words(text);
            for (var offset = 0; offset + 6 <= words.Length; offset += 35)
            {
                if (_passages.Count >= 16000)
                {
                    throw new InvalidDataException("Book exceeds the alignment limit.");
                }
                var span = words[offset..Math.Min(offset + Width, words.Length)];
                var terms = Terms(span);
                foreach (var term in terms)
                {
                    if (!_postings.TryGetValue(term, out var list))
                    {
                        list = [];
                        _postings.Add(term, list);
                    }
                    list.Add(_passages.Count);
                }
                _passages.Add(new(spine, offset, span, terms));
                if (span.Length < Width)
                {
                    break;
                }
            }
        }
    }

    internal AdaptationIndex(IEnumerable<string> sections, CancellationToken ct, ILocalPassageEncoder encoder)
        : this(sections, ct)
    {
        ArgumentNullException.ThrowIfNull(encoder);
        _encoder = encoder;
        if (_passages.Count > 0)
        {
            _vectors = encoder.Encode(_passages.Select(p => string.Join(' ', p.Words)).ToArray(), ct);
        }
    }

    private static HashSet<string> Terms(IEnumerable<string> words) =>
        words.Where(w => w.Length >= 3 && w.Length <= 80).ToHashSet(StringComparer.Ordinal);

    private double Weight(string term)
    {
        var df = _postings.GetValueOrDefault(term)?.Count ?? 0;
        return Math.Log((_passages.Count + 1d) / (df + 1d));
    }

    private static IEnumerable<Window> Windows(IReadOnlyList<SubtitleLine> lines, CancellationToken ct)
    {
        var timed = lines.Where(l => l.StartMs >= 0 && l.EndMs > l.StartMs && l.EndMs <= 86400000 &&
            l.EndMs - l.StartMs <= 15000 && l.Text.Length is > 0 and <= 4096 && !l.Text.Contains('♪'))
            .OrderBy(l => l.StartMs).ToArray();
        var cursor = 0;
        for (long time = 0; cursor < timed.Length; time += 15000)
        {
            ct.ThrowIfCancellationRequested();
            while (cursor < timed.Length && timed[cursor].StartMs < time - 18000)
            {
                cursor++;
            }
            var cues = timed.Skip(cursor).TakeWhile(l => l.StartMs < time + 18000).Take(256).ToArray();
            var words = ReadingSyncIndex.Words(string.Join(' ', cues.Select(l => l.Text)));
            if (words.Length > 512)
            {
                continue;
            }
            if (words.Length >= 5)
            {
                yield return new(time, cues, words);
            }
        }
    }

    private static int LongestPhrase(string[] a, string[] b)
    {
        Span<int> runs = stackalloc int[Width + 1];
        runs.Clear();
        var best = 0;
        foreach (var word in a)
        {
            for (var i = b.Length; i > 0; i--)
            {
                runs[i] = word == b[i - 1] ? runs[i - 1] + 1 : 0;
                best = Math.Max(best, runs[i]);
            }
        }
        return best;
    }

    private bool Nearby(int a, int b) =>
        _passages[a].Spine == _passages[b].Spine && Math.Abs(_passages[a].Offset - _passages[b].Offset) < Width;

    private Dictionary<long, Hit> Rank(IReadOnlyList<SubtitleLine> lines, CancellationToken ct)
    {
        var windows = Windows(lines, ct).ToArray();
        var hits = new Dictionary<long, Hit>();
        if (windows.Length == 0 || _passages.Count == 0)
        {
            return hits;
        }
        var vectors = _encoder?.Encode(windows.Select(w => string.Join(' ', w.Words)).ToArray(), ct);
        var sums = new double[_passages.Count];
        var counts = new int[_passages.Count];
        for (var k = 0; k < windows.Length; k++)
        {
            ct.ThrowIfCancellationRequested();
            var w = windows[k];
            Array.Clear(sums);
            Array.Clear(counts);
            var terms = Terms(w.Words);
            foreach (var term in terms)
            {
                if (!_postings.TryGetValue(term, out var indices))
                {
                    continue;
                }
                var rarity = Weight(term);
                foreach (var i in indices)
                {
                    sums[i] += rarity * rarity;
                    counts[i]++;
                }
            }

            var ranked = Enumerable.Range(0, sums.Length).Where(i => counts[i] >= 3)
                .OrderByDescending(i => sums[i]).Take(12).Select(i =>
                {
                    var p = _passages[i];
                    var phrase = LongestPhrase(w.Words, p.Words);
                    var similarity = 0d;
                    if (vectors != null && _vectors != null)
                    {
                        similarity = Math.Clamp(TensorDot(vectors[k], _vectors[i]), 0, 1);
                    }
                    var score = sums[i] / (25 * Math.Sqrt(terms.Count * p.Terms.Count)) +
                        Math.Min(phrase, 12) * .04 + similarity * .35;
                    return new Hit(i, score, 0, counts[i], phrase, w);
                }).OrderByDescending(h => h.Score).ToArray();
            if (ranked.Length == 0)
            {
                continue;
            }
            var top = ranked[0];
            var next = ranked.FirstOrDefault(x => !Nearby(x.Passage, top.Passage));
            hits.Add(w.Start, top with { Margin = top.Score - (next?.Score ?? 0) });
        }
        return hits;
    }

    private static double TensorDot(float[] a, float[] b)
    {
        if (a.Length != b.Length)
        {
            throw new InvalidDataException("Mismatched local embedding dimensions.");
        }
        double result = 0;
        for (var i = 0; i < a.Length; i++)
        {
            result += a[i] * b[i];
        }
        return result;
    }

    // A vow or quotation can occur in multiple chapters. Only reconsider a book position
    // between two agreeing anchors, with both a repeated phrase and new participant evidence.
    // Never change a cue or force a flashback into linear order.
    internal AdaptationCandidate[] ResolveRepeatedDialogue(AdaptationCandidate[] scenes,
        IReadOnlyList<SubtitleLine> lines, CancellationToken ct)
    {
        var resolved = scenes.ToArray();
        for (var i = 1; i + 1 < scenes.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var scene = scenes[i];
            var chapter = scenes[i - 1].Book.SpineIndex;
            if (chapter == null || chapter == scene.Book.SpineIndex || chapter != scenes[i + 1].Book.SpineIndex ||
                scene.PhraseLength < 5 || scene.Decision != AlignmentDecision.Pending || scene.Corrected)
            {
                continue;
            }

            var old = _passages.FirstOrDefault(p => p.Spine == scene.Book.SpineIndex && p.Offset == scene.Book.Start);
            if (old == null)
            {
                continue;
            }

            var text = string.Join(" ", lines.Where(l => Math.Abs(l.StartMs - scene.Screen.Start) <= 10000)
                .OrderBy(l => l.StartMs).Take(128).Select(l => l.Text));
            var words = ReadingSyncIndex.Words(text);
            var terms = Terms(words);
            var names = Regex.Matches(text, @"\b\p{Lu}\p{Ll}{3,}\b").Select(m => m.Value.ToLowerInvariant())
                .Where(t => !old.Terms.Contains(t) && Weight(t) >= 1).ToHashSet(StringComparer.Ordinal);
            if (names.Count == 0 || words.Length > 512)
            {
                continue;
            }

            var options = _passages.Where(p => p.Spine == chapter && p.Terms.Overlaps(names) &&
                    !scenes.Any(x => x.Book.SpineIndex == chapter && Math.Abs(x.Book.Start - p.Offset) < Width))
                .Select(p => (Passage: p, Phrase: LongestPhrase(words, p.Words), Shared: p.Terms.Count(terms.Contains)))
                .Where(x => x.Phrase >= Math.Max(5, scene.PhraseLength - 1) && x.Shared >= 6)
                .OrderByDescending(x => x.Phrase).ThenByDescending(x => x.Shared).ToArray();
            if (options.Length == 0)
            {
                continue;
            }

            var best = options[0];
            var p = best.Passage;
            if (options.Skip(1).Any(x => Math.Abs(x.Passage.Offset - p.Offset) >= Width && x.Phrase == best.Phrase))
            {
                continue;
            }

            var score = p.Terms.Where(terms.Contains).Sum(t => Weight(t) * Weight(t)) /
                (25 * Math.Sqrt(terms.Count * p.Terms.Count)) + Math.Min(best.Phrase, 12) * .04;
            resolved[i] = scene with
            {
                Book = new(PlacementKind.Passage, p.Offset, p.Offset + p.Words.Length - 1, p.Spine, ReadingSyncIndex.Check(p.Words)),
                SharedWords = best.Shared,
                PhraseLength = best.Phrase,
                Score = Math.Round(score, 4),
                ContextAdjusted = true
            };
        }
        return resolved;
    }

    // A rare word elsewhere in the ranking window can inflate a stock sentence.
    // Check the dialogue the reviewer will actually see. Keep paraphrases supported
    // by successive windows and longer quotations even if they use common words.
    internal bool HasLocalEvidence(string[] passage, IEnumerable<SubtitleLine> cues, long time)
    {
        var text = string.Join(" ", cues.Where(c => Math.Abs(c.StartMs - time) <= 6500)
            .OrderBy(c => c.StartMs).Take(8).Select(c => c.Text));
        var words = Terms(ReadingSyncIndex.Words(text));
        words.IntersectWith(passage);
        if (words.Any(t => Weight(t) >= 3.5))
        {
            return true;
        }

        return Regex.Matches(text, @"\b\p{Lu}\p{Ll}{3,}\b").Select(m => m.Value.ToLowerInvariant())
            .Any(t => words.Contains(t) && Weight(t) >= 3);
    }

    // A speech cue can be just one word. Use the complete continuous phrase
    // that earned the score so jumping and spoiler checks refer to that phrase.
    internal static SubtitleLine? SpokenPhrase(SubtitleLine[] cues, string[] passage, out int phraseLength)
    {
        var runs = new int[passage.Length + 1];
        var timeline = new List<SubtitleLine>();
        SubtitleLine? result = null;
        var best = 4;
        foreach (var cue in cues)
        {
            if (timeline.Count > 0 && cue.StartMs - timeline[^1].EndMs is < 0 or > 1500)
            {
                Array.Clear(runs);
            }
            foreach (var word in ReadingSyncIndex.Words(cue.Text))
            {
                timeline.Add(cue);
                for (var j = passage.Length; j > 0; j--)
                {
                    var length = runs[j] = passage[j - 1] == word ? runs[j - 1] + 1 : 0;
                    if (length > best && cue.EndMs - timeline[^length].StartMs <= 15000)
                    {
                        best = length;
                        result = timeline[^length] with { EndMs = cue.EndMs };
                    }
                }
            }
        }
        phraseLength = result == null ? 0 : best;
        return result;
    }

    public AdaptationCandidate[] Match(IReadOnlyList<SubtitleLine> subtitles, IReadOnlyList<SubtitleLine> speech, CancellationToken ct)
    {
        var main = Rank(subtitles.Count == 0 ? speech : subtitles, ct);
        var other = Rank(subtitles.Count == 0 ? [] : speech, ct);
        var selected = new List<AdaptationCandidate>();
        foreach (var hit in main.Values.OrderByDescending(h => h.Score))
        {
            ct.ThrowIfCancellationRequested();
            var w = hit.Source;
            var agree = other.TryGetValue(w.Start, out var alt) && Nearby(alt.Passage, hit.Passage);
            var stable = new[] { w.Start - 15000, w.Start + 15000 }
                .Any(t => main.TryGetValue(t, out var adjacent) && Nearby(hit.Passage, adjacent.Passage));
            if (hit.Margin < .05 || (hit.Phrase < 5 &&
                (hit.Shared < 5 || hit.Score < .20 || !stable || (!agree && hit.Margin < .10))))
            {
                continue;
            }
            var p = _passages[hit.Passage];
            // Short repeated dialogue often aligns with the wrong scene. Require distinctive
            // vocabulary in the book as well as agreement in time or an extended phrase.
            if (_passages.Count >= 50 && hit.Phrase < 7)
            {
                var distinct = Terms(w.Words).Where(p.Terms.Contains).Select(Weight).Where(x => x >= 3.5).ToArray();
                var strongPhrase = hit.Phrase >= 5 && distinct.Any(x => x >= 4.5);
                if (!strongPhrase && distinct.Length < (hit.Phrase >= 5 ? 2 : 3))
                {
                    continue;
                }
            }
            // In a novel, stock lines turn up even in unrelated episodes. A
            // short quotation must carry its own distinguishing evidence.
            // Rewritten exchanges are evaluated separately across nearby cues.
            if (subtitles.Count > 0 && _passages.Count >= 100 && hit.Phrase < 9 && !agree &&
                (hit.Phrase < 5 || !SpecificPhrase(w.Words, p.Words, hit.Phrase)))
            {
                continue;
            }
            var phraseLength = hit.Phrase;
            SubtitleLine? cue = null;
            if (subtitles.Count == 0 && hit.Phrase >= 5)
            {
                cue = SpokenPhrase(w.Cues, p.Words, out phraseLength);
                if (cue == null)
                {
                    continue;
                }
            }
            cue ??= w.Cues.MaxBy(line => Terms(ReadingSyncIndex.Words(line.Text))
                .Where(p.Terms.Contains).Sum(Weight))!;
            if (selected.Any(x => Math.Abs(x.Screen.Start - cue.StartMs) < 35000 ||
                (x.Book.SpineIndex == p.Spine && Math.Abs(x.Book.Start - p.Offset) < Width)))
            {
                continue;
            }

            var evidence = hit.Phrase >= 5 ? AlignmentEvidence.Phrase :
                agree ? AlignmentEvidence.Corroborated : AlignmentEvidence.Similarity;
            selected.Add(new(0, new(PlacementKind.Time, cue.StartMs, cue.EndMs),
                new(PlacementKind.Passage, p.Offset, p.Offset + p.Words.Length - 1, p.Spine,
                    ReadingSyncIndex.Check(p.Words)), evidence, hit.Shared, phraseLength, Math.Round(hit.Score, 4)));
            if (selected.Count == 60)
            {
                break;
            }
        }
        var ordered = selected.OrderBy(x => x.Screen.Start).Select((x, i) => x with { Index = i }).ToArray();
        var resolved = ResolveRepeatedDialogue(ordered, subtitles.Count == 0 ? speech : subtitles, ct);
        if (_passages.Count < 50 || subtitles.Count == 0)
        {
            return resolved;
        }

        return resolved.Where(c =>
        {
            if (c.ContextAdjusted || c.PhraseLength is < 5 or >= 9)
            {
                return true;
            }

            var passage = _passages.First(p => p.Spine == c.Book.SpineIndex && p.Offset == c.Book.Start);
            return (c.SharedWords >= 5 || c.PhraseLength >= 7) &&
                HasLocalEvidence(passage.Words, subtitles, c.Screen.Start);
        }).Select((c, i) => c with { Index = i }).ToArray();
    }
}
