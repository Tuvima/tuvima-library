using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MediaEngine.Domain.Services;

/// <summary>English dialogue attribution and narrated actions are evidence of participation. Frequency alone never is.</summary>
public sealed partial class CharacterTextIndex
{
    public sealed record Hit(Guid Person, long Mention, long? Appearance, long? Speech = null);
    private readonly Dictionary<string, Guid> _names;
    private readonly Dictionary<Guid, (long First, long? Speech, long? Confirmed)> _found = [];

    public CharacterTextIndex(IEnumerable<(Guid Id, string Name)> people)
    {
        var aliases = new Dictionary<string, HashSet<Guid>>(StringComparer.OrdinalIgnoreCase);
        var roster = people.ToLookup(p => p.Id);
        foreach (var (id, original) in roster.SelectMany(group => group))
        {
            var label = Fold(original);
            var familiar = label.Length == 3 && roster[id].Any(p => p.Name.Contains(' '));
            var words = Word().Matches(label).Select(m => m.Value).ToArray();
            if (words.Length is 0 or > 4 || string.Join(" ", words) != label)
            {
                continue;
            }

            foreach (var name in new[] { label, words[0], words[^1] })
            {
                if ((name.Length < 4 && !familiar) || !char.IsUpper(name[0]) || name is "King" or "Lord" or "Lady" or "Queen" or "Black" or "White" or "Grey" or "Tree" or "Ring" or "Dark" or "Gold" or "Prince" or "Captain" or "Stranger" or "Green" or "Stone")
                {
                    continue;
                }

                if (!aliases.TryGetValue(name, out var ids))
                {
                    aliases[name] = ids = [];
                }
                ids.Add(id);
            }
        }

        _names = aliases.Where(p => p.Value.Count == 1).ToDictionary(p => p.Key, p => p.Value.Single(), StringComparer.OrdinalIgnoreCase);
    }

    public void Add(string text, long end, bool subtitles = false)
    {
        text = Fold(text);
        var tokens = Word().Matches(text);
        for (var i = 0; i < tokens.Count; i++)
        {
            var start = tokens[i].Index;
            if (!char.IsUpper(text[start]))
            {
                continue;
            }
            for (var j = Math.Min(i + 3, tokens.Count - 1); j >= i; j--)
            {
                var after = tokens[j].Index + tokens[j].Length;
                if (after - start > 80 || !_names.TryGetValue(text[start..after], out var person))
                {
                    continue;
                }

                var before = text.AsSpan(0, start).TrimEnd();
                var tail = text.AsSpan(after).TrimStart();
                var direct = subtitles && (before.IsEmpty && tail.StartsWith(":") && tail.Length > 1 ||
                    before.SequenceEqual("[") && tail.StartsWith("]") && tail.Length > 1);
                var lead = before.Length > 48 ? before[^48..] : before;
                var participates = !subtitles && !Indirect().IsMatch(lead)
                    && (SpeechAfter().IsMatch(tail) || SpeechBefore().IsMatch(lead) || Action().IsMatch(tail));
                if (!_found.TryGetValue(person, out var prior))
                {
                    prior = (end, null, null);
                }
                // Require independent sections or cues. A future confirmation never promotes the first reference.
                var confirmed = prior.Confirmed ?? (direct || participates && prior.Speech < end ? end : (long?)null);
                _found[person] = (prior.First, prior.Speech ?? (participates ? end : null), confirmed);
                i = j;
                break;
            }
        }
    }

    public Hit[] Results() => _found.Select(p => new Hit(p.Key, p.Value.First, p.Value.Confirmed, p.Value.Speech)).ToArray();

    // A second independent attribution in a later clip unlocks at that later cue.
    public static Hit[] MergeSamples(IEnumerable<Hit> hits) => hits.GroupBy(h => h.Person).Select(group =>
    {
        var speech = group.Select(h => h.Speech).OfType<long>().Distinct().Order().Take(2).ToArray();
        var appearance = group.Min(h => h.Appearance);
        if (speech.Length == 2 && (appearance == null || speech[1] < appearance))
        {
            appearance = speech[1];
        }
        return new Hit(group.Key, group.Min(h => h.Mention), appearance, group.Min(h => h.Speech));
    }).ToArray();

    // Collapse diacritics before computing uniqueness, including collisions
    // with unaccented spellings. Never pick a nearest name by edit distance.
    private static string Fold(string value)
    {
        if (Ascii.IsValid(value))
        {
            return value;
        }
        var normalized = value.Normalize(NormalizationForm.FormD);
        return new string(normalized.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());
    }

    [GeneratedRegex(@"[\p{L}\p{M}]+")]
    private static partial Regex Word();

    private const string Attribution = @"(?:said|asked|replied|answered|whispered|shouted|muttered|cried|yelled|exclaimed|murmured|shrieked|screamed|growled|retorted|called out|interrupted|added|protested)";

    [GeneratedRegex("^" + Attribution + @"\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SpeechAfter();

    // Only accept actions with the named character as the immediate subject.
    // Keep the two-cue threshold and the same progress gate as speech.
    [GeneratedRegex(@"^(?:laughed|nodded|smiled|turned|stepped|rose|spoke|sprang|leapt|knelt|stood up|got up|sat down|shook (?:his|her|their) head|was (?:fighting|tearing at|struggling))\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Action();

    [GeneratedRegex(@"\b(?:if|unless|perhaps|whether|remembered|imagined|recalled|about|of|that|when)\s*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Indirect();

    [GeneratedRegex(@"(?:^|[^\p{L}])" + Attribution + "$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SpeechBefore();
}
