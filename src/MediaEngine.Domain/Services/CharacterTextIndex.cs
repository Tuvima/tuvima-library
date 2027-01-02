using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MediaEngine.Domain.Services;

/// <summary>English dialogue attribution and narrated actions are evidence of participation. Frequency alone never is.</summary>
public sealed partial class CharacterTextIndex
{
    public sealed record Hit(Guid Person, long Mention, long? Appearance, long? Speech = null);
    private readonly Dictionary<string, Guid> _names;
    private readonly Dictionary<string, HashSet<Guid>> _shared;
    private readonly Dictionary<string, Guid> _standalone = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Guid> _addressKeys = new(StringComparer.OrdinalIgnoreCase);
    private (Guid Person, string Response, long End)? _request;
    private readonly Dictionary<string, Guid> _spokenVariants = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<Guid> _exact = [];
    private readonly Dictionary<Guid, (long First, long? Speech, long? Confirmed)> _found = [];

    public CharacterTextIndex(IEnumerable<(Guid Id, string Name)> people, bool narration = false)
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

        _shared = aliases.Where(p => p.Value.Count > 1)
            .ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
        foreach (var group in roster)
        {
            // A full one-word identity is stronger than a fragment of a longer
            // name, but only in an attributed action, never for a bare reference.
            if (group.Count() == 1 && _shared.ContainsKey(Fold(group.First().Name)))
            {
                Register(_standalone, Fold(group.First().Name), group.Key);
            }
        }
        if (narration)
        {
            foreach (var (alias, ids) in aliases)
            {
                if (AddressKey(alias) is { } key)
                {
                    foreach (var id in ids)
                    {
                        Register(_addressKeys, key, id);
                    }
                }
            }
            // The narration roster supplies separately verified familiar names under
            // the same ID. Block exact names and collisions, even ambiguous ones.
            var possible = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in roster.Where(g => g.Any(p => p.Name.Contains(' '))))
            {
                foreach (var (_, name) in group.Where(p => p.Name.Length is >= 4 and <= 32 && p.Name.All(char.IsAsciiLetter)))
                {
                    if (!aliases.TryGetValue(name, out var ids) || ids.Count != 1)
                    {
                        continue;
                    }
                    foreach (var variant in SpokenVariants(name))
                    {
                        if (possible.TryGetValue(variant, out var other) && other != group.Key)
                        {
                            possible[variant] = Guid.Empty;
                        }
                        else
                        {
                            possible[variant] = group.Key;
                        }
                    }
                }
            }
            foreach (var (variant, id) in possible)
            {
                if (id != Guid.Empty && !aliases.ContainsKey(variant))
                {
                    _spokenVariants.Add(variant, id);
                }
            }
        }

        _names = aliases.Where(p => p.Value.Count == 1).ToDictionary(p => p.Key, p => p.Value.Single(), StringComparer.OrdinalIgnoreCase);
    }

    public void Add(string text, long end, bool subtitles = false)
    {
        text = Fold(text);
        var tokens = Word().Matches(text);
        // Keep context inside this passage. A later full name can never resolve
        // an earlier ambiguous reference or an unrelated chapter.
        List<(Guid Id, int Offset)>? introductions = null;
        if (!subtitles && _addressKeys.Count > 0)
        {
            ReadExchange(text, end);
        }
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
                if (after - start > 80)
                {
                    continue;
                }
                var candidate = text[start..after];
                var exact = _names.TryGetValue(candidate, out var person);
                var shared = false;
                if (!exact && !subtitles && i == j && _shared.TryGetValue(candidate, out var options))
                {
                    shared = true;
                    if (!ResolveLocal(candidate, options, introductions, start, out person))
                    {
                        continue;
                    }
                }
                if (!exact && !shared && (subtitles || j != i || !_spokenVariants.TryGetValue(candidate, out person)
                    || !_exact.Any(id => id != person)))
                {
                    continue;
                }
                if (exact && j > i && _shared.Count != 0)
                {
                    (introductions ??= []).Add((person, start));
                }

                var before = text.AsSpan(0, start).TrimEnd();
                var tail = text.AsSpan(after).TrimStart();
                var direct = subtitles && (before.IsEmpty && tail.StartsWith(":") && tail.Length > 1 ||
                    before.SequenceEqual("[") && tail.StartsWith("]") && tail.Length > 1);
                var lead = before.Length > 48 ? before[^48..] : before;
                // Variants need an earlier exact cast anchor in this excerpt and
                // explicit dialogue attribution. Never use them for bare mentions.
                var attributed = !subtitles && !Indirect().IsMatch(lead)
                    && (SpeechAfter().IsMatch(tail) || SpeechBefore().IsMatch(lead));
                var participates = attributed || (!subtitles && !Indirect().IsMatch(lead) && Action().IsMatch(tail));
                if (!exact && !(shared ? participates : attributed))
                {
                    continue;
                }
                if (exact && _spokenVariants.Count != 0)
                {
                    _exact.Add(person);
                }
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

    private static void Register(Dictionary<string, Guid> keys, string key, Guid person)
    {
        keys[key] = keys.TryGetValue(key, out var previous) && previous != person ? Guid.Empty : person;
    }

    private bool ResolveLocal(string name, HashSet<Guid> options, List<(Guid Id, int Offset)>? introductions,
        int offset, out Guid person)
    {
        person = Guid.Empty;
        if (introductions != null)
        {
            for (var i = introductions.Count - 1; i >= 0 && offset - introductions[i].Offset <= 600; i--)
            {
                var id = introductions[i].Id;
                if (!options.Contains(id))
                {
                    continue;
                }
                if (person != Guid.Empty && person != id)
                {
                    return false;
                }
                person = id;
            }
        }
        return person != Guid.Empty || (_standalone.TryGetValue(name, out person) && person != Guid.Empty);
    }

    // Whisper may substitute vowels. Only use this weaker match for an
    // addressed command followed immediately by the corresponding response.
    private static string? AddressKey(string word)
    {
        if (word.Length is < 5 or > 24 || !word.All(char.IsAsciiLetter))
        {
            return null;
        }
        var key = Vowel().Replace(word.ToLowerInvariant(), "_");
        return key.Count(c => c != '_') >= 2 ? key : null;
    }

    private void ReadExchange(string text, long end)
    {
        if (_request is { } request && end > request.End && end - request.End <= 12000)
        {
            var response = Response().Match(text);
            if (response.Success && response.Groups[1].Value.Equals(request.Response, StringComparison.OrdinalIgnoreCase))
            {
                var known = _found.TryGetValue(request.Person, out var hit);
                _found[request.Person] = (known ? hit.First : end, hit.Speech, hit.Confirmed ?? end);
            }
        }
        _request = null;
        var command = Command().Match(text);
        if (!command.Success)
        {
            return;
        }
        var name = command.Groups[2].Value;
        if (AddressKey(name) is not { } key || !_addressKeys.TryGetValue(key, out var person) || person == Guid.Empty)
        {
            return;
        }
        var responseVerb = command.Groups[1].Value.ToLowerInvariant() switch
        {
            "go" => "went",
            "leave" => "left",
            "come" => "came",
            "stand" => "stood",
            "sit" => "sat",
            "kneel" => "knelt",
            "stop" => "stopped",
            _ => "turned",
        };
        _request = (person, responseVerb, end);
    }

    [GeneratedRegex("[aeiouy]+")]
    private static partial Regex Vowel();

    [GeneratedRegex("""(?:^|["“])\s*((?i:go|leave|come|stand|sit|kneel|stop|turn))[,!]\s+([A-Z][a-z]+)[,!.?]""")]
    private static partial Regex Command();

    [GeneratedRegex("""(?:^|[.!?]["”]?\s+)(?:he|she|they|the (?:woman|man|child|boy|girl)) (?:turned and )?(went|left|came|stood|sat|knelt|stopped|turned)\b""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Response();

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

    // A single internal vowel substitution with optional consonant deduplication.
    // Never generate variants of arbitrary surnames or full names.
    private static IEnumerable<string> SpokenVariants(string name)
    {
        const string vowels = "aeiou";
        var simple = new string(name.Where((c, i) => i == 0 || c != name[i - 1] || vowels.Contains(c)).ToArray());
        if (simple.Length < 4)
        {
            yield break;
        }
        for (var i = 1; i < simple.Length - 1; i++)
        {
            if (vowels.Contains(simple[i]))
            {
                foreach (var vowel in vowels)
                {
                    yield return simple[..i] + vowel + simple[(i + 1)..];
                }
            }
        }
    }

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
    [GeneratedRegex(@"^(?:laughed|nodded|smiled|turned|stepped|rose|spoke|sprang|leapt|knelt|stood up|got up|sat down|wondered|met (?-i:(?=\p{Lu}))|shook (?:his|her|their) head|was (?:fighting|tearing at|struggling))\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Action();

    [GeneratedRegex(@"\b(?:if|unless|perhaps|whether|remembered|imagined|recalled|about|of|that|when)\s*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Indirect();

    [GeneratedRegex(@"(?:^|[^\p{L}])" + Attribution + "$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SpeechBefore();
}
