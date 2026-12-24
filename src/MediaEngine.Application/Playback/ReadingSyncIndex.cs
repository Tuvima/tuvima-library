using System.Net;
using System.Text.RegularExpressions;
using MediaEngine.AI.Whisper;
using MediaEngine.Contracts.Playback;
using VersOne.Epub;

namespace MediaEngine.Application.Playback;

/// <summary>One revision in memory. Only matched coordinates survive a restart.</summary>
public sealed class ReadingSyncIndex
{
    private readonly Dictionary<(string, string, string), List<(int Spine, int Word)>> _triples = [];
    private readonly int[] _lengths;
    private readonly HashSet<(int Spine, int Word)> _sentenceEnds = [];
    private static readonly Regex SentenceEnd = new(@"[.!?…]+[”’""')\]]*(?:\s+|$)", RegexOptions.NonBacktracking);
    private static readonly Regex Tags = new("<[^>]+>", RegexOptions.NonBacktracking);
    private static readonly Regex Tokens = new(@"[\p{L}\p{Nd}]+", RegexOptions.NonBacktracking);

    public string? Language { get; private init; }

    public static async Task<ReadingSyncIndex> LoadAsync(string path, CancellationToken ct)
    {
        var book = await EpubReader.ReadBookAsync(path).ConfigureAwait(false);
        return new ReadingSyncIndex(book.ReadingOrder.Select(section =>
        {
            ct.ThrowIfCancellationRequested();
            return WebUtility.HtmlDecode(Tags.Replace(section.Content ?? "", " "));
        }))
        { Language = book.Schema?.Package?.Metadata?.Languages?.FirstOrDefault() };
    }

    private static string[] Words(string text) =>
        Tokens.Matches(text.Replace("’", "").Replace("'", "").ToLowerInvariant()).Select(m => m.Value).ToArray();

    public ReadingSyncIndex(IEnumerable<string> sections)
    {
        var lengths = new List<int>();
        foreach (var section in sections)
        {
            var normalized = section.Replace("’", "").Replace("'", "").ToLowerInvariant();
            var tokens = Tokens.Matches(normalized);
            var words = tokens.Select(m => m.Value).ToArray();
            for (var n = 0; n < words.Length; n++)
            {
                var position = tokens[n].Index + tokens[n].Length;
                var limit = n + 1 < words.Length ? tokens[n + 1].Index : normalized.Length;
                if ((n + 1 == words.Length || normalized.AsSpan(position, limit - position).ContainsAny(" \t\r\n")) &&
                    SentenceEnd.IsMatch(normalized.AsSpan(position, limit - position)) &&
                    words[n] is not ("mr" or "mrs" or "ms" or "dr" or "prof" or "capt" or "st") &&
                    !(words[n].Length == 1 && char.IsLetter(words[n][0])))
                {
                    _sentenceEnds.Add((lengths.Count, n));
                }
            }
            for (var i = 0; i + 2 < words.Length; i++)
            {
                var key = (words[i], words[i + 1], words[i + 2]);
                if (!_triples.TryGetValue(key, out var hits))
                {
                    _triples[key] = hits = [];
                }

                if (hits.Count < 9)
                {
                    hits.Add((lengths.Count, i));
                }
            }
            lengths.Add(words.Length);
        }
        _lengths = lengths.ToArray();
    }

    // Word counts only nominate search windows. They are never returned as matches.
    public IEnumerable<long> EstimateStarts(long duration)
    {
        var total = _lengths.Sum();
        var offset = 0;
        foreach (var length in _lengths)
        {
            if (length >= 250)
            {
                yield return Math.Max(0, (long)(duration * (double)offset / total) - 4000);
            }

            offset += length;
        }
    }

    public ReadingSyncAnchorDto? Match(IReadOnlyList<TranscriptionSegment> segments, long start) =>
        Align(segments, start).FirstOrDefault();

    public IReadOnlyList<ReadingSyncAnchorDto> Align(IReadOnlyList<TranscriptionSegment> segments, long start)
    {
        var words = segments.SelectMany(s => Words(s.Text).Select(w => (Word: w, Segment: s))).ToArray();
        if (words.Length < 6)
        {
            return [];
        }

        var votes = new Dictionary<(int Spine, int Shift), List<int>>();
        for (var i = 0; i + 2 < words.Length; i++)
        {
            if (!_triples.TryGetValue((words[i].Word, words[i + 1].Word, words[i + 2].Word), out var hits)
                || hits.Count > 8)
            {
                continue;
            }

            foreach (var (spine, word) in hits)
            {
                var key = (spine, word - i);
                if (!votes.TryGetValue(key, out var offsets))
                {
                    votes[key] = offsets = [];
                }

                offsets.Add(i);
            }
        }

        var ranked = votes.OrderByDescending(x => x.Value.Count).ToArray();
        if (ranked.Length == 0)
        {
            return [];
        }

        var (best, offsetsForBest) = ranked[0];
        var competitor = ranked.Skip(1).FirstOrDefault(x =>
            x.Key.Spine != best.Spine || Math.Abs(x.Key.Shift - best.Shift) > 3);
        if (offsetsForBest.Count < 4 || (competitor.Value?.Count ?? 0) * 2 >= offsetsForBest.Count)
        {
            return [];
        }

        // Keep just the longest contiguous chain of matching words. Never bridge gaps or repeated dialogue.
        var chain = offsetsForBest.Select((v, i) => (v, run: v - i)).GroupBy(x => x.run)
            .MaxBy(g => g.Count())!;
        var first = chain.First().v;
        var last = chain.Last().v + 2;
        var from = words[first].Segment.StartMs;
        var to = words[last].Segment.EndMs;
        if (last - first < 5 || from < 0 || to <= from)
        {
            return [];
        }

        var result = new List<ReadingSyncAnchorDto>();
        var sentenceStart = -1;
        for (var n = first; n <= last; n++)
        {
            var word = best.Shift + n;
            if (word == 0 || _sentenceEnds.Contains((best.Spine, word - 1)))
            {
                sentenceStart = n;
            }

            if (sentenceStart < 0 || !_sentenceEnds.Contains((best.Spine, word)))
            {
                continue;
            }

            // Require a complete sentence with distinct, monotonic word times and
            // the same minimum evidence as the existing passage verifier.
            if (n - sentenceStart >= 5 && Timed(sentenceStart, n))
            {
                result.Add(Anchor(sentenceStart, n, true));
            }
            sentenceStart = -1;
        }

        if (!result.Any(a => a.FirstWord == best.Shift + first && a.LastWord == best.Shift + last))
        {
            result.Insert(0, Anchor(first, last, false));
        }
        return result;

        bool Timed(int left, int right)
        {
            for (var i = left; i <= right; i++)
            {
                var segment = words[i].Segment;
                if (segment.EndMs <= segment.StartMs || segment.StartMs < from || segment.EndMs > to ||
                    (i > 0 && segment.StartMs < words[i - 1].Segment.EndMs) ||
                    (i + 1 < words.Length && segment.EndMs > words[i + 1].Segment.StartMs))
                {
                    return false;
                }
            }
            return true;
        }

        ReadingSyncAnchorDto Anchor(int left, int right, bool sentence)
        {
            // Same UTF-16 checksum as the reader. Reject offsets that drifted during DOM parsing.
            var check = 2166136261u;
            foreach (var c in string.Join(" ", words[left..(right + 1)].Select(w => w.Word)))
            {
                check = unchecked((check ^ c) * 16777619u);
            }

            return new(best.Spine, best.Shift + left, best.Shift + right, start + words[left].Segment.StartMs,
                start + words[right].Segment.EndMs, right - left + 1, check)
            {
                IsSentence = sentence,
            };
        }
    }
}
