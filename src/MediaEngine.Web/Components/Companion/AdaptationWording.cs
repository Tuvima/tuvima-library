using System.Text.RegularExpressions;

namespace MediaEngine.Web.Components.Companion;

// Compare only the excerpts the profile can already see. A missing caption is
// never evidence of a missing scene. Ignore unmatched openings and endings.
internal static class AdaptationWording
{
    internal sealed record Change(string Before, string? Original, string? Adapted, string After);

    private static readonly Regex Word = new(@"[\p{L}\p{Nd}]+(?:['’][\p{L}\p{Nd}]+)*",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);

    internal static IEnumerable<Change> Find(string original, string adapted)
    {
        if (original.Length > 2000 || adapted.Length > 2000)
        {
            yield break;
        }
        var left = Word.Matches(original).ToArray();
        var right = Word.Matches(adapted).ToArray();
        var a = Anchors(left);
        var b = Anchors(right);
        var common = a.Where(x => x.Value >= 0 && b.GetValueOrDefault(x.Key, -1) >= 0)
            .OrderBy(x => x.Value).Select(x => (L: x.Value, R: b[x.Key])).ToArray();
        for (var i = 1; i < common.Length; i++)
        {
            var (l, r) = common[i - 1];
            var (nextL, nextR) = common[i];
            if (nextL - l is < 3 or > 15 || nextR - r is < 3 or > 15 ||
                nextL == l + 3 && nextR == r + 3)
            {
                continue;
            }

            var oldWords = Slice(left, l + 3, nextL);
            var newWords = Slice(right, r + 3, nextR);
            if (!string.Equals(oldWords, newWords, StringComparison.OrdinalIgnoreCase))
            {
                yield return new(Slice(left, l, l + 3)!, oldWords, newWords, Slice(left, nextL, nextL + 3)!);
            }
        }
    }

    private static string? Slice(Match[] words, int start, int end) =>
        start == end ? null : string.Join(" ", words[start..end].Select(w => w.Value));

    private static Dictionary<string, int> Anchors(Match[] words)
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i + 3 <= words.Length; i++)
        {
            var phrase = Slice(words, i, i + 3)!.Replace('’', '\'');
            if (!result.TryAdd(phrase, i))
            {
                result[phrase] = -1;
            }
        }
        return result;
    }
}
