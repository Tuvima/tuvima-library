using System.Net;
using System.Text.RegularExpressions;
using MediaEngine.AI.Whisper;
using MediaEngine.Contracts.Playback;
using VersOne.Epub;

namespace MediaEngine.Application.Playback;

/// <summary>One revision in memory. Only matched coordinates survive a restart.</summary>
public sealed partial class ReadingSyncIndex
{
    // Dictionary ids preserve exact word equality without retaining one string per occurrence.
    private readonly List<string> _terms = [];
    private readonly Dictionary<string, int> _vocabulary = new(StringComparer.Ordinal);
    private readonly Dictionary<(int, int, int), (int Spine, int Word)> _first = [];
    private readonly Dictionary<(int, int, int), List<(int Spine, int Word)>> _repeated = [];
    private readonly List<int[]> _sections = [];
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

    internal static string[] Words(string text) =>
        Tokens.Matches(text.Replace("’", "").Replace("'", "").ToLowerInvariant()).Select(m => m.Value).ToArray();

    internal static async Task<string?> VerifiedTextAsync(string path, ReadingSyncAnchorDto anchor, CancellationToken ct)
    {
        var book = await EpubReader.ReadBookAsync(path).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (anchor.SpineIndex < 0 || anchor.SpineIndex >= book.ReadingOrder.Count)
        {
            return null;
        }

        var text = WebUtility.HtmlDecode(Tags.Replace(book.ReadingOrder[anchor.SpineIndex].Content ?? "", " "));
        return VerifiedText(text, anchor);
    }

    internal static string? VerifiedText(string text, ReadingSyncAnchorDto anchor)
    {
        if (!anchor.IsSentence || anchor.FirstWord < 0 || anchor.LastWord < anchor.FirstWord ||
            anchor.LastWord - anchor.FirstWord > 120 || anchor.EndMs <= anchor.StartMs || anchor.StartMs < 0)
        {
            return null;
        }

        var tokens = Regex.Matches(text, @"[\p{L}\p{Nd}]+(?:['’]+[\p{L}\p{Nd}]+)*", RegexOptions.NonBacktracking);
        if (anchor.LastWord >= tokens.Count)
        {
            return null;
        }

        var last = tokens[anchor.LastWord];
        var snippet = text[tokens[anchor.FirstWord].Index..(last.Index + last.Length)];
        var words = Words(snippet);
        if (snippet.Length > 1600 || words.Length != anchor.LastWord - anchor.FirstWord + 1 ||
            Check(words) != anchor.WordCheck)
        {
            return null;
        }

        if (words.Length < 6)
        {
            var context = anchor.FirstWord - anchor.ContextBefore;
            if (anchor.ContextBefore < 0 || context < 0 || anchor.LastWord - context >= 6 || context > tokens.Count - 6)
            {
                return null;
            }

            var end = tokens[context + 5];
            if (Check(Words(text[tokens[context].Index..(end.Index + end.Length)])) != anchor.ContextCheck)
            {
                return null;
            }
        }
        return snippet;
    }

    public ReadingSyncIndex(IEnumerable<string> sections)
    {
        foreach (var section in sections)
        {
            var normalized = section.Replace("’", "").Replace("'", "").ToLowerInvariant();
            var vocabulary = _vocabulary.GetAlternateLookup<ReadOnlySpan<char>>();
            var words = new int[Tokens.Count(normalized)];
            var n = 0;
            var tokens = Tokens.EnumerateMatches(normalized);
            var more = tokens.MoveNext();
            while (more)
            {
                var token = tokens.Current;
                var word = normalized.AsSpan(token.Index, token.Length);
                if (!vocabulary.TryGetValue(word, out var id))
                {
                    id = _vocabulary.Count;
                    _terms.Add(word.ToString());
                    _vocabulary.Add(_terms[id], id);
                }
                words[n] = id;
                more = tokens.MoveNext();
                var end = token.Index + token.Length;
                var gap = normalized.AsSpan(end, (more ? tokens.Current.Index : normalized.Length) - end);
                if ((!more || gap.ContainsAny(" \t\r\n")) && SentenceEnd.IsMatch(gap) &&
                    word is not ("mr" or "mrs" or "ms" or "dr" or "prof" or "capt" or "st") &&
                    !(word.Length == 1 && char.IsLetter(word[0])))
                {
                    _sentenceEnds.Add((_sections.Count, n));
                }
                n++;
            }
            _sections.Add(words);
        }

        // Most triples occur once. Keep only their coordinates inline and allocate
        // a list on the second occurrence. The ninth hit disqualifies a triple.
        _first.EnsureCapacity(_sections.Sum(words => Math.Max(0, words.Length - 2)));
        for (var spine = 0; spine < _sections.Count; spine++)
        {
            var words = _sections[spine];
            for (var i = 0; i + 2 < words.Length; i++)
            {
                var key = (words[i], words[i + 1], words[i + 2]);
                if (_first.TryAdd(key, (spine, i)))
                {
                    continue;
                }
                if (!_repeated.TryGetValue(key, out var hits))
                {
                    _repeated[key] = hits = [_first[key]];
                }
                if (hits.Count < 9)
                {
                    hits.Add((spine, i));
                }
            }
        }
    }

    // Word counts only nominate search windows. They are never returned as matches.
    public IEnumerable<long> EstimateStarts(long duration)
    {
        var total = _sections.Sum(words => words.Length);
        var offset = 0;
        foreach (var section in _sections)
        {
            var length = section.Length;
            if (length >= 250)
            {
                yield return Math.Max(0, (long)(duration * (double)offset / total) - 4000);
            }

            offset += length;
        }
    }

    public ReadingSyncAnchorDto? Match(IReadOnlyList<TranscriptionSegment> segments, long start) =>
        Align(segments, start).FirstOrDefault();

    public IReadOnlyList<ReadingSyncAnchorDto> Align(IReadOnlyList<TranscriptionSegment> segments, long start,
        bool focused = false, Func<IReadOnlyList<ReadingSyncAnchorDto>>? previous = null)
    {
        var words = segments.SelectMany(s => Words(s.Text).Select(w => (Word: w, Id: _vocabulary.GetValueOrDefault(w, -1), Segment: s))).ToArray();
        if (words.Length < 6)
        {
            return [];
        }

        var votes = new Dictionary<(int Spine, int Shift), List<int>>();
        for (var i = 0; i + 2 < words.Length; i++)
        {
            var triple = (words[i].Id, words[i + 1].Id, words[i + 2].Id);
            if (!_first.TryGetValue(triple, out var first))
            {
                continue;
            }
            if (!_repeated.TryGetValue(triple, out var hits))
            {
                Vote(first.Spine, first.Word);
            }
            else if (hits.Count <= 8)
            {
                foreach (var (spine, word) in hits)
                {
                    Vote(spine, word);
                }
            }

            void Vote(int spine, int word)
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

        // Background checks keep the longest exact run. A focused check can
        // also recover independent runs across a name or contraction and
        // retains each exact run as separate evidence.
        var result = new List<ReadingSyncAnchorDto>();
        var runs = ranked.Where(x => x.Key == best || (focused && x.Key.Spine == best.Spine && Math.Abs(x.Key.Shift - best.Shift) <= 3))
            .SelectMany(x => x.Value.Select((v, i) => (v, run: v - i)).GroupBy(p => p.run)
                .Where(g => g.Count() >= 4)
                .Select(g => Extend(g.First().v, g.Last().v + 2, x.Key.Shift)))
            .Distinct()
            .OrderByDescending(run => run.Right - run.Left)
            .ToArray();
        // Preserve the strongest run. One repeated word at a join can
        // make two runs overlap without invalidating the longer match.
        var accepted = new List<(int Left, int Right, int Shift)>();
        IReadOnlyList<ReadingSyncAnchorDto>? earlier = null;
        foreach (var run in runs.Take(focused ? runs.Length : 1))
        {
            var (left, right, shift) = run;
            if (accepted.Any(other =>
                !(other.Right < left && other.Right + other.Shift < left + shift) &&
                !(other.Left > right && other.Left + other.Shift > right + shift)))
            {
                continue;
            }
            var begin = words[left].Segment.StartMs;
            var end = words[right].Segment.EndMs;
            if (begin < 0 || end <= begin)
            {
                continue;
            }
            accepted.Add(run);
            var insertion = result.Count;
            for (var i = left; i <= right; i++)
            {
                if (i + shift != 0 && !_sentenceEnds.Contains((best.Spine, i + shift - 1)))
                {
                    continue;
                }
                var j = i;
                while (j <= right && !_sentenceEnds.Contains((best.Spine, j + shift)))
                {
                    j++;
                }
                // A verified beginning can still improve the fallback when
                // the excerpt ends partway through a sentence.
                var complete = j <= right;
                // A leading word may include silence. Require a positive onset,
                // a full exact run and an independently timed preceding sentence.
                var onset = words[i].Segment.StartMs;
                if (focused && start > 0 && onset < 100)
                {
                    if (onset <= 0 || !complete || j - i < 5 || previous == null)
                    {
                        continue;
                    }
                    earlier ??= previous();
                    if (!earlier.Any(a => a.IsSentence && a.SpineIndex == best.Spine &&
                            a.LastWord == i + shift - 1 && a.EndMs < start &&
                            start + onset - a.EndMs <= 1000))
                    {
                        continue;
                    }
                }
                if (!complete && (!focused || i == left || right - i < 1))
                {
                    break;
                }
                j = Math.Min(j, right);
                if ((!focused && j - i < 5) || !Timed(i, j, begin, end))
                {
                    continue;
                }
                var sentence = Anchor(i, j, complete, shift);
                if (sentence.MatchedWords < 6)
                {
                    var context = Math.Clamp(i - (6 - sentence.MatchedWords) / 2, left, right - 5);
                    sentence = sentence with
                    {
                        ContextBefore = i - context,
                        ContextCheck = Anchor(context, context + 5, false, shift).WordCheck,
                    };
                }
                result.Add(sentence);
            }
            if (result.Count == insertion || result[insertion].FirstWord != left + shift || result[insertion].LastWord != right + shift)
            {
                result.Insert(insertion, Anchor(left, right, false, shift));
            }
        }
        if (focused && accepted.Count != 0)
        {
            RecoverSentences();
        }
        return result;

        // Exact runs establish location first. A recognition error inside a long
        // sentence need not discard its observed boundaries. Never change the
        // exact passages or let a correction vote for a different location.
        void RecoverSentences()
        {
            var section = _sections[best.Spine];
            var first = Math.Max(0, best.Shift - 3);
            var last = Math.Min(section.Length - 1, best.Shift + words.Length + 2);
            for (var left = first; left <= last; left++)
            {
                if (left > 0 && !_sentenceEnds.Contains((best.Spine, left - 1)))
                {
                    continue;
                }
                var right = left;
                while (right <= last && !_sentenceEnds.Contains((best.Spine, right)))
                {
                    right++;
                }
                if (right > last)
                {
                    break;
                }
                var length = right - left + 1;
                if (length < 12 || result.Any(a => a.IsSentence && a.FirstWord == left))
                {
                    continue;
                }
                // Require a single placement consistent with the established
                // runs. The same words may occur twice in the excerpt.
                ReadingSyncAnchorDto? candidate = null;
                for (var shift = best.Shift - 3; shift <= best.Shift + 3; shift++)
                {
                    var i = left - shift;
                    if (i < 0 || i + length - 3 >= words.Length ||
                        start > 0 && words[i].Segment.StartMs < 100 ||
                        !TrySpan(left, right, i, out var j) ||
                        !Timed(i, j, words[i].Segment.StartMs, words[j].Segment.EndMs))
                    {
                        continue;
                    }
                    if (accepted.Any(run => (run.Right >= i && run.Left <= j ||
                            run.Right + run.Shift >= left && run.Left + run.Shift <= right) &&
                        (run.Shift < shift || run.Shift > right - j)))
                    {
                        continue;
                    }
                    if (candidate != null)
                    {
                        candidate = null;
                        break;
                    }
                    candidate = new(best.Spine, left, right, start + words[i].Segment.StartMs,
                        start + words[j].Segment.EndMs, length,
                        Check(Enumerable.Range(left, length).Select(n => _terms[section[n]])))
                    { IsSentence = true };
                }
                if (candidate != null)
                {
                    result.Add(candidate);
                }
            }
        }

        bool TrySpan(int left, int right, int i, out int end)
        {
            var section = _sections[best.Spine];
            end = -1;
            var errors = 0;
            var consecutive = 0;
            var anchored = false;
            (int First, int Second, string Spoken)? join = null;
            var joins = 0;
            for (var n = left; n <= right; n++, i++)
            {
                if (i >= words.Length)
                {
                    return false;
                }
                var spoken = words[i].Word;
                if (section[n] == words[i].Id || IsExpansion(spoken, _terms[section[n]]))
                {
                    consecutive++;
                    anchored |= consecutive >= 6 && accepted.Any(run =>
                        run.Shift == n - i && run.Left <= i - 5 && run.Right >= i);
                    continue;
                }
                if (consecutive < 3 || n == right)
                {
                    return false;
                }
                consecutive = 0;
                var term = _terms[section[n]];
                var next = _terms[section[n + 1]];
                if (i + 1 < words.Length && ReferenceEquals(words[i].Segment, words[i + 1].Segment) &&
                    IsThousands(term, next, spoken, words[i + 1].Word))
                {
                    i++;
                    n++;
                }
                else if (term.Length >= 3 && spoken.Length >= term.Length + 2 &&
                         spoken.StartsWith(term, StringComparison.Ordinal) && n + 1 < right)
                {
                    // A name split into two tokens in print can sound like one.
                    // Only accept the same collapse twice in this sentence.
                    var pair = (section[n], section[n + 1], spoken);
                    join ??= pair;
                    if (join != pair || ++joins > 2)
                    {
                        return false;
                    }
                    n++;
                }
                else if (++errors > 2 || right - n < 3)
                {
                    return false;
                }
            }
            var last = i - 1;
            end = last;
            return anchored && (joins == 0 || joins == 2 && errors == 0) &&
                (consecutive >= 3 || joins == 2 && consecutive >= 1 &&
                    accepted.Any(run => run.Shift == right - last && run.Left <= last && run.Right >= last + 2));
        }

        // Common triples cannot vote for a location. Once six consecutive
        // words establish one, verify its edges against the actual EPUB, so
        // a phrase like "on the other side of the" cannot split a sentence.
        (int Left, int Right, int Shift) Extend(int left, int right, int shift)
        {
            var section = _sections[best.Spine];
            while (left > 0 && left + shift > 0 && words[left - 1].Id == section[left + shift - 1])
            {
                left--;
            }
            while (right + 1 < words.Length && right + shift + 1 < section.Length &&
                   words[right + 1].Id == section[right + shift + 1])
            {
                right++;
            }
            return (left, right, shift);
        }

        bool Timed(int left, int right, long begin, long end)
        {
            if (left != right && ReferenceEquals(words[left].Segment, words[right].Segment))
            {
                return false;
            }
            for (var i = left; i <= right; i++)
            {
                var segment = words[i].Segment;
                // Whisper sometimes collapses a single interior token to a point.
                // We only seek to sentence boundaries. Keep both edges strictly timed
                // and require the point to be shared by two real, adjacent words.
                if (segment.EndMs == segment.StartMs &&
                    (i == left || i == right ||
                     words[i - 1].Segment.EndMs != segment.StartMs ||
                     words[i + 1].Segment.StartMs != segment.EndMs ||
                     words[i - 1].Segment.StartMs >= segment.StartMs ||
                     words[i + 1].Segment.EndMs <= segment.EndMs))
                {
                    return false;
                }
                // A hyphenated word can occupy two EPUB tokens but has
                // one Whisper time span. Never split that span at a boundary.
                if (segment.EndMs < segment.StartMs || segment.StartMs < begin || segment.EndMs > end ||
                    (i > left && ReferenceEquals(segment, words[i - 1].Segment) && segment.Text.Any(char.IsWhiteSpace)) ||
                    (i > 0 && segment.StartMs < words[i - 1].Segment.EndMs &&
                     (i == left || !ReferenceEquals(segment, words[i - 1].Segment))) ||
                    (i + 1 < words.Length && segment.EndMs > words[i + 1].Segment.StartMs &&
                     (i == right || !ReferenceEquals(segment, words[i + 1].Segment))))
                {
                    return false;
                }
            }
            return true;
        }

        ReadingSyncAnchorDto Anchor(int left, int right, bool sentence, int shift)
        {
            // Same UTF-16 checksum as the reader. Reject offsets that drifted during DOM parsing.
            var check = Check(words[left..(right + 1)].Select(w => w.Word));
            return new(best.Spine, shift + left, shift + right, start + words[left].Segment.StartMs,
                start + words[right].Segment.EndMs, right - left + 1, check)
            {
                IsSentence = sentence,
            };
        }
    }

    internal static uint Check(IEnumerable<string> words)
    {
        var check = 2166136261u;
        foreach (var c in string.Join(" ", words))
        {
            check = unchecked((check ^ c) * 16777619u);
        }
        return check;
    }

    private static bool IsExpansion(string spoken, string printed) => (spoken, printed) is
        ("dr", "doctor") or ("mr", "mister") or ("prof", "professor") or ("capt", "captain");

    private static bool IsThousands(string term, string next, string digit, string group) =>
        next == "thousand" && group == "000" && digit.Length == 1 && digit[0] is >= '1' and <= '9' &&
        Thousands[digit[0] - '1'] == term;

    private static readonly string[] Thousands = ["one", "two", "three", "four", "five", "six", "seven", "eight", "nine"];
}
