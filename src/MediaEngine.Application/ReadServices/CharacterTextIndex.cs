using System.Text.RegularExpressions;

namespace MediaEngine.Application.ReadServices;

/// <summary>English dialogue attribution is evidence of participation. Frequency alone never is.</summary>
internal sealed partial class CharacterTextIndex
{
    internal sealed record Hit(Guid Person, long Mention, long? Appearance, long? Speech = null);
    private readonly Dictionary<string, Guid> _names;
    private readonly Dictionary<Guid, (long First, long? Speech, long? Confirmed)> _found = [];

    internal CharacterTextIndex(IEnumerable<(Guid Id, string Name)> people)
    {
        var aliases = new Dictionary<string, HashSet<Guid>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, label) in people)
        {
            var words = Word().Matches(label).Select(m => m.Value).ToArray();
            if (words.Length is 0 or > 4 || string.Join(" ", words) != label)
            {
                continue;
            }

            foreach (var name in new[] { label, words[0], words[^1] })
            {
                if (name.Length < 4 || !char.IsUpper(name[0]) || name is "King" or "Lord" or "Lady" or "Queen" or "Black" or "White" or "Grey" or "Tree" or "Ring" or "Dark" or "Gold" or "Prince" or "Captain" or "Stranger" or "Green" or "Stone")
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

    internal void Add(string text, long end, bool subtitles = false)
    {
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
                var speaks = !subtitles && (SpeechAfter().IsMatch(tail) || SpeechBefore().IsMatch(before.Length > 24 ? before[^24..] : before));
                if (!_found.TryGetValue(person, out var prior))
                {
                    prior = (end, null, null);
                }
                // Require independent sections or cues. A future confirmation never promotes the first reference.
                var confirmed = prior.Confirmed ?? (direct || speaks && prior.Speech < end ? end : (long?)null);
                _found[person] = (prior.First, prior.Speech ?? (speaks ? end : null), confirmed);
                i = j;
                break;
            }
        }
    }

    internal Hit[] Results() => _found.Select(p => new Hit(p.Key, p.Value.First, p.Value.Confirmed, p.Value.Speech)).ToArray();

    // A second independent attribution in a later clip unlocks at that later cue.
    internal static Hit[] MergeSamples(IEnumerable<Hit> hits) => hits.GroupBy(h => h.Person).Select(group =>
    {
        var speech = group.Select(h => h.Speech).OfType<long>().Distinct().Order().Take(2).ToArray();
        var appearance = group.Min(h => h.Appearance);
        if (speech.Length == 2 && (appearance == null || speech[1] < appearance))
        {
            appearance = speech[1];
        }
        return new Hit(group.Key, group.Min(h => h.Mention), appearance, group.Min(h => h.Speech));
    }).ToArray();

    [GeneratedRegex(@"[\p{L}\p{M}]+")]
    private static partial Regex Word();

    [GeneratedRegex(@"^(?:said|asked|replied|answered|whispered|shouted|muttered|cried|yelled|laughed|nodded)\b", RegexOptions.CultureInvariant)]
    private static partial Regex SpeechAfter();

    [GeneratedRegex(@"(?:^|[^\p{L}])(?:said|asked|replied|answered|whispered|shouted|muttered|cried|yelled)$", RegexOptions.CultureInvariant)]
    private static partial Regex SpeechBefore();
}
