using System.Text.RegularExpressions;
using MediaEngine.Contracts.Details;
using MediaEngine.Storage;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

/// <summary>Pure projection over the authorized subtitle prefix. No future cue, biography or graph label is returned.</summary>
internal static partial class SceneProjector
{
    [GeneratedRegex(@"^(?:\[(?<who>[^\]]+)\]|\((?<who>[^)]+)\)|(?<who>[\p{L} .'-]{2,50}):)\s*")]
    private static partial Regex Prefix();

    [GeneratedRegex(@"\b(?<other>\p{Lu}\p{L}+), (?<name>\p{Lu}\p{L}+)['’]s (?<role>(?:older |younger )?(?<kind>brother|sister|son|daughter|husband|wife))\b")]
    private static partial Regex Family();

    [GeneratedRegex(@"\b(?:not|if|never|maybe|possibly|isn't|isn’t|might|could|would|rumour|rumor)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Uncertain();

    [GeneratedRegex(@"<[^>]*>|\[[^\]]*\]|\([^)]*\)")]
    private static partial Regex Directions();

    [GeneratedRegex(@"\b[\p{L}]+(?:[-'’][\p{L}]+)*\b")]
    private static partial Regex Words();

    private static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    {
        "man", "woman", "boy", "girl", "officer", "doctor", "mother", "father", "mom", "dad",
        "you", "him", "her", "the", "and", "young", "old", "unknown", "voice", "guard", "narrator",
        "both", "all", "sir", "miss", "lady", "captain", "king", "mrs", "child", "driver", "uncle", "aunt"
    };

    internal static LensScene? Read(PrivateWorldStore store, WorldFile file, double? seconds, CancellationToken ct)
    {
        if (file.Media is not ("Movies" or "TV") || seconds is not double at || !double.IsFinite(at) || at < 0)
        {
            return null;
        }

        var cues = store.Dialogue(file, at);
        if (cues.Count == 0 || cues[0].End < (at - 30) * 1000)
        {
            return null;
        }

        var cast = store.SceneCast(file);
        return Project(cues, cast, store.SceneRelations(file), at, ct);
    }

    private static Dictionary<string, LensCastRow> Aliases(IEnumerable<LensCastRow> cast)
    {
        var result = new Dictionary<string, LensCastRow>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in cast.Where(x => !x.Name.Contains('/'))
            .SelectMany(x => Words().Matches(x.Name).Select(m => (Alias: m.Value, Row: x)))
            .Where(x => x.Alias.Length >= 3 && !Generic.Contains(x.Alias))
            .GroupBy(x => x.Alias, StringComparer.OrdinalIgnoreCase))
        {
            var rows = group.Select(x => x.Row).Distinct().ToList();
            if (rows.Select(x => x.Qid).Where(q => q.Length > 0).Distinct().Count() > 1 ||
                rows.Select(x => x.Performer).Where(p => p != null).Distinct().Count() > 1 ||
                rows.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
            {
                continue;
            }

            var best = rows.OrderByDescending(x => x.Qid.Length).First();
            result[group.Key] = best with
            {
                Performer = rows.FirstOrDefault(x => x.Performer != null)?.Performer,
                Portrait = rows.FirstOrDefault(x => x.Portrait != null)?.Portrait
            };
        }
        return result;
    }

    internal static LensScene? Project(IEnumerable<LensCueRow> cues, IEnumerable<LensCastRow> cast,
        IReadOnlyList<LensRelationRow> relations, double seconds, CancellationToken ct = default)
    {
        var people = cast.ToArray();
        var names = Aliases(people);
        var reserved = people.SelectMany(x => Words().Matches(x.Name).Select(m => m.Value))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        // A shared first name on distinct graph endpoints (e.g. a sibling
        // and a child) is never sufficient to reveal an actor.
        foreach (var group in relations.GroupBy(r => r.Label.Split(' ')[0], StringComparer.OrdinalIgnoreCase))
        {
            if (group.Select(x => x.Object).Distinct().Skip(1).Any())
            {
                names.Remove(group.Key);
            }
        }

        var captions = new Dictionary<string, int>(StringComparer.Ordinal);
        var spoken = new Dictionary<string, LensEvidence>(StringComparer.Ordinal);
        var history = new Dictionary<string, List<LensEvidence>>();
        var connections = new Dictionary<string, List<LensEvidence>>();
        LensScene? scene = null;
        foreach (var cue in cues.Where(x => x.Start >= 0 && x.End >= x.Start && x.End / 1000d <= seconds)
                     .OrderBy(x => x.End))
        {
            ct.ThrowIfCancellationRequested();
            var text = cue.Text.Trim();
            if (text.Length is 0 or > 600 || text.Contains('♪') || text.Contains('♫'))
            {
                continue;
            }

            var prefix = Prefix().Match(text);
            var tag = prefix.Groups["who"].Value.Trim();
            var line = Directions().Replace(text[prefix.Length..], " ").Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var at = cue.End / 1000d;
            // No credit? Require two explicit labels and a separate earlier spoken
            // mention before enabling a caption-only identity. Never attach cast art.
            if (tag.Length >= 3 && char.IsUpper(tag[0]) && tag.All(char.IsLetter) &&
                !reserved.Contains(tag) && !Generic.Contains(tag))
            {
                captions[tag] = captions.GetValueOrDefault(tag) + 1;
                if (captions[tag] == 2 && spoken.TryGetValue(tag, out var introduction))
                {
                    names[tag] = new("", tag, null, null);
                    history[tag] = [introduction];
                }
            }
            string? speaker = null;
            if (names.TryGetValue(tag, out var who) && !line.Contains(" - ", StringComparison.Ordinal) &&
                !line.StartsWith('-') && history.TryGetValue(who.Name, out var earlier) &&
                earlier.Any(x => x.Seconds * 1000 <= cue.Start && x.Kind == "Mention"))
            {
                speaker = Words().Matches(who.Name).First(m => m.Value.Equals(tag, StringComparison.OrdinalIgnoreCase)).Value;
            }

            var hits = new Dictionary<string, string>();
            var tokens = Words().Matches(line);
            for (var i = 0; i < tokens.Count; i++)
            {
                var word = tokens[i].Value;
                if (word.EndsWith("'s", StringComparison.Ordinal) || word.EndsWith("’s", StringComparison.Ordinal))
                {
                    word = word[..^2];
                }

                if (word.Length > 2 && char.IsUpper(word[0]) && !reserved.Contains(word) && !names.ContainsKey(word))
                {
                    spoken[word] = new(at, word, "Mention", line);
                }

                if (!char.IsUpper(word[0]) || !names.TryGetValue(word, out var person))
                {
                    continue;
                }

                if (i + 1 < tokens.Count && char.IsUpper(tokens[i + 1].Value[0]) &&
                    tokens[i + 1].Index == tokens[i].Index + word.Length + 1 &&
                    !person.Name.Contains(tokens[i + 1].Value, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                hits.TryAdd(person.Name, word);
            }
            if (speaker != null)
            {
                hits.TryAdd(who!.Name, speaker);
            }

            foreach (var (key, alias) in hits)
            {
                var person = names[alias];
                if (!history.TryGetValue(key, out var prior))
                {
                    history[key] = prior = [];
                }

                if (!connections.TryGetValue(key, out var links))
                {
                    connections[key] = links = [];
                }

                if (speaker != null && who!.Name != key)
                {
                    links.Add(new(at, speaker, "Speaker", line));
                    if (!connections.TryGetValue(who.Name, out var from))
                    {
                        connections[who.Name] = from = [];
                    }

                    from.Add(new(at, alias, "Mention", line));
                }
                if (person.Qid.Length > 0 && Family().Match(line) is { Success: true } family &&
                    family.Groups["name"].Value == alias && !Uncertain().IsMatch(line))
                {
                    var kind = family.Groups["kind"].Value switch
                    {
                        "brother" or "sister" => "sibling",
                        "son" or "daughter" => "child",
                        _ => "spouse"
                    };
                    var other = family.Groups["other"].Value;
                    if (relations.Count(r => r.Subject == person.Qid && r.Kind == kind &&
                        r.Label.Split(' ')[0] == other) == 1)
                    {
                        links.Add(new(at, $"{other} · {family.Groups["role"].Value}", "Family", line));
                    }
                }
                if (at >= seconds - 15 && (scene == null || scene.Seconds < at ||
                    links.Any(item => item.Kind == "Family" && item.Seconds == at)))
                {
                    scene = new(alias, speaker, person.Performer, person.Portrait, at, line,
                        prior.TakeLast(6).Where(x => x.Seconds < at).TakeLast(5).Reverse().ToArray(), links.TakeLast(8).Reverse().ToArray());
                }

                prior.Add(new(at, alias, speaker != null && who!.Name == key ? "Speaker" : "Mention", line));
            }
        }
        return scene;
    }
}
