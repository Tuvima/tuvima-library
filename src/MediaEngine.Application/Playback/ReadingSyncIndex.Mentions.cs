using System.Net;
using MediaEngine.Contracts.Playback;
using VersOne.Epub;

namespace MediaEngine.Application.Playback;

public sealed partial class ReadingSyncIndex
{
    // Read only for an explicit lookup. Reuse the alignment tokenizer, without
    // allocating another book-wide voting index or returning any book text.
    public static async Task<StoryMention[]> MentionsAsync(string path, string term,
        IEnumerable<ReadingSyncMatchDto> matches, long through, CancellationToken ct, bool suggest = false)
    {
        var eligible = matches.Where(m => m.Anchor.IsSentence && m.Anchor.EndMs <= through).ToArray();
        if (eligible.Length == 0)
        {
            return [];
        }
        ct.ThrowIfCancellationRequested();
        var book = await EpubReader.ReadBookAsync(path).ConfigureAwait(false);
        return Mentions(term, eligible, through, section =>
        {
            ct.ThrowIfCancellationRequested();
            return section >= book.ReadingOrder.Count ? "" :
                WebUtility.HtmlDecode(Tags.Replace(book.ReadingOrder[section].Content ?? "", " "));
        }, suggest);
    }

    internal static StoryMention[] Mentions(string term, IEnumerable<ReadingSyncMatchDto> matches,
        long through, Func<int, string> read, bool suggest = false)
    {
        var query = Words(term);
        if (!suggest && query.Length == 0)
        {
            return [];
        }
        var found = new List<StoryMention>();
        foreach (var group in matches.Where(m => m.Anchor is { IsSentence: true, SpineIndex: >= 0, StartMs: >= 0 } a &&
                     a.EndMs > a.StartMs && a.EndMs <= through).OrderByDescending(m => m.Anchor.StartMs)
                     .GroupBy(m => m.Anchor.SpineIndex))
        {
            var text = read(group.Key);
            var words = Words(text);
            var original = suggest ? Tokens.Matches(text.Replace("’", "").Replace("'", "")).Select(m => m.Value).ToArray() : [];
            if (suggest && original.Length != words.Length)
            {
                continue;
            }
            foreach (var match in group)
            {
                var a = match.Anchor;
                if (a.FirstWord < 0 || a.LastWord >= words.Length || a.MatchedWords <= 0 || (!suggest && a.MatchedWords < query.Length) ||
                    a.LastWord - a.FirstWord + 1 != a.MatchedWords)
                {
                    continue;
                }
                var sentence = words[a.FirstWord..(a.LastWord + 1)];
                if (Check(sentence) != a.WordCheck || (!suggest && sentence.AsSpan().IndexOf(query.AsSpan()) < 0))
                {
                    continue;
                }
                if (a.MatchedWords < 6)
                {
                    var first = a.FirstWord - a.ContextBefore;
                    if (a.ContextBefore < 0 || a.ContextBefore > 6 - a.MatchedWords || first < 0 ||
                        first > words.Length - 6 || Check(words[first..(first + 6)]) != a.ContextCheck)
                    {
                        continue;
                    }
                }
                if (!suggest)
                {
                    found.Add(new(term, match));
                    continue;
                }
                // Skip initial capitals. These are repeated words, never cast or identity claims.
                for (var i = a.FirstWord + 1; i <= a.LastWord; i++)
                {
                    var token = original[i];
                    if (token.Length is >= 4 and <= 48 && char.IsUpper(token[0]) && token.Skip(1).Any(char.IsLower))
                    {
                        found.Add(new(token, match));
                    }
                }
            }
        }
        if (suggest)
        {
            // Overlapping windows on one printed sentence count only once.
            return found.GroupBy(hit => hit.Term, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.DistinctBy(hit => (hit.Passage.Anchor.SpineIndex, hit.Passage.Anchor.FirstWord))
                    .OrderByDescending(hit => hit.Passage.Anchor.StartMs).ToArray())
                .Where(group => group.Length > 1)
                .OrderByDescending(group => group.Length)
                .ThenByDescending(group => group[0].Passage.Anchor.StartMs)
                .Select(group => group[0]).Take(5).ToArray();
        }
        // Prefer a spread of moments over many hits in the same conversation.
        var result = new List<StoryMention>();
        foreach (var hit in found.OrderByDescending(x => x.Passage.Anchor.StartMs))
        {
            if (result.Count == 0 || result[^1].Passage.Anchor.StartMs - hit.Passage.Anchor.StartMs >= 30000)
            {
                result.Add(hit);
                if (result.Count == 5)
                {
                    break;
                }
            }
        }
        return result.ToArray();
    }
}
