using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using MediaEngine.Storage;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

internal enum WorldTextKind { Books, Movies, TV, Comics, Audiobooks, Music }
internal enum WorldTextFormat { Text, Paragraph, Cue }

// One server-owned excerpt per permission, location and reveal boundary. Never accept a path or a URL.
internal sealed record WorldExcerpt(StoryAccount Account, Guid Edition, Guid Asset, string Hash, Guid Source,
    long Revision, string Citation, DateTimeOffset Expires, int? Reveal, WorldTextKind Kind, WorldTextFormat Format,
    string Text, bool Local, bool External, bool Public, bool Display, bool Retain, bool Locked = false)
{
    public override string ToString() => "World excerpt";
}

internal sealed record DiscoveredLink(GrantedConnection Grant, Guid From, Guid To)
{
    public override string ToString() => "Proposed World link";
}

internal sealed record ProposedEntry(string Name, string Type, GrantedConnection Evidence)
{
    public override string ToString() => "Unconfirmed World entry";
}

internal static class WorldDiscovery
{
    // Conservative English relation phrases. No pairing by proximity or model-invented identities.
    private static readonly (string Phrase, Relation Relation, string? Role)[] Phrases =
    [
        ("guards", Relation.WatchesOver, null), ("is a sibling of", Relation.Sibling, null),
        ("is a parent of", Relation.Parent, null), ("takes place aboard", Relation.TakesPlace, null),
        ("is the chief engineer aboard", Relation.Crew, "chief_engineer"),
        ("captains", Relation.Crew, "captain"), ("serves aboard", Relation.Crew, "crew"),
        ("is the executive officer aboard", Relation.Crew, "executive_officer"),
        ("lives in", Relation.LivesIn, null), ("watches over", Relation.WatchesOver, null),
        ("protects", Relation.Protects, null), ("is a member of", Relation.Member, null),
        ("uses", Relation.Uses, null), ("casts", Relation.Uses, null),
        ("is the parent of", Relation.Parent, null), ("is the sibling of", Relation.Sibling, null),
        ("depicts", Relation.Depicts, null), ("takes place at", Relation.TakesPlace, null),
        ("belongs to the species", Relation.Species, null)
    ];

    internal static string? Extract(WorldExcerpt excerpt)
    {
        if (string.IsNullOrWhiteSpace(excerpt.Text) || excerpt.Text.Length > 4096)
        {
            return null;
        }
        var text = excerpt.Text.Trim();
        switch (excerpt.Format)
        {
            case WorldTextFormat.Paragraph when excerpt.Kind == WorldTextKind.Books:
                try
                {
                    using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings
                    {
                        DtdProcessing = DtdProcessing.Prohibit,
                        XmlResolver = null,
                        MaxCharactersInDocument = 4096
                    });
                    var paragraph = XDocument.Load(reader).Root;
                    if (paragraph?.Name.LocalName != "p" || paragraph.Descendants().Any(e =>
                        e.Name.LocalName is not ("em" or "strong" or "i" or "b" or "span")) ||
                        paragraph.DescendantsAndSelf().Any(e => e.Attributes().Any(a => !a.IsNamespaceDeclaration)))
                    {
                        return null;
                    }
                    text = paragraph.Value;
                }
                catch (XmlException)
                {
                    return null;
                }
                break;
            case WorldTextFormat.Cue when excerpt.Kind is WorldTextKind.Movies or WorldTextKind.TV
                or WorldTextKind.Audiobooks or WorldTextKind.Music:
                var lines = text.ReplaceLineEndings("\n").Split('\n');
                if (lines.Length < 2 || lines.Length > 4 || !Regex.IsMatch(lines[0],
                    @"^\d{2}:[0-5]\d:[0-5]\d[.,]\d{3} --> \d{2}:[0-5]\d:[0-5]\d[.,]\d{3}$") ||
                    string.CompareOrdinal(lines[0][..12].Replace(',', '.'), lines[0][17..].Replace(',', '.')) >= 0)
                {
                    return null;
                }
                text = string.Join(" ", lines.Skip(1));
                break;
            case WorldTextFormat.Text:
                break;
            default:
                return null;
        }
        return text.Length <= 500 && !text.Any(char.IsControl) ? text.Trim() : null;
    }

    // A typed noun can introduce a new target for local review. It has no canonical ID,
    // cannot enter the delivery path and cannot create or merge an entry on its own.
    private static readonly (string Phrase, string Type, Relation Relation)[] Introductions =
    [
        ("captains the spacecraft", "spacecraft", Relation.Crew),
        ("captains the sailboat", "sailboat", Relation.Crew),
        ("is a member of the guild", "guild", Relation.Member),
        ("is a member of the organization", "organization", Relation.Member),
        ("captains the vessel", "vessel", Relation.Crew),
        ("uses the device", "object", Relation.Uses),
        ("casts the spell", "spell", Relation.Uses),
        ("lives in the valley", "valley", Relation.LivesIn)
    ];

    internal static ProposedEntry? DiscoverEntry(WorldFile file, WorldIdentities ids, WorldExcerpt source, DateTimeOffset now)
    {
        if (!Allowed(file, ids, source, Destination.BuiltIn, now) || Extract(source) is not { } statement)
        {
            return null;
        }
        foreach (var (phrase, type, relation) in Introductions)
        {
            var parts = statement.TrimEnd('.').Split(" " + phrase + " ", StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || parts[1].Length > 80 ||
                !Regex.IsMatch(parts[1], @"^\p{Lu}[\p{L}\p{M}'’-]*(?: \p{Lu}[\p{L}\p{M}'’-]*){0,3}$") ||
                Matches(ids, parts[1]).Length != 0 || Matches(ids, parts[0]) is not [var id])
            {
                continue;
            }
            var from = ids.Entries[id];
            string? role = relation == Relation.Crew ? "captain" : null;
            if (from.Class.Type == null || from.Name.Length > 80 || from.Name.Any(char.IsControl) ||
                WorldConnections.Describe(from.Class, PrivateWorldService.Types[type], new(id, relation, Guid.Empty, role)) == null)
            {
                return null;
            }
            return new(parts[1], type, new(file.Asset, file.Hash, file.Edition, source.Account.Continuity,
                source.Source, source.Revision, source.Expires, source.Citation, statement, from.Name, from.Class.Type,
                relation.ToString(), parts[1], type, role, source.Reveal, External: false));
        }
        return null;
    }

    private static Guid[] Matches(WorldIdentities ids, string name) => ids.Entries.Values
        .Where(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(x.Alias, name, StringComparison.OrdinalIgnoreCase))
        .Select(x => ids.Resolve(x.Id)).Distinct().Take(2).ToArray();

    internal static bool Allowed(WorldFile file, WorldIdentities ids, WorldExcerpt source, Destination route, DateTimeOffset now) =>
        route is Destination.BuiltIn or Destination.LocalServer && file.Asset != Guid.Empty &&
        file.Edition != Guid.Empty && !string.IsNullOrWhiteSpace(file.Hash) && ids.Account.Work == file.Work &&
        Guid.TryParse(file.Library, out var library) && ids.Account.Library == library &&
        source.Account == ids.Account && source.Edition == file.Edition && source.Asset == file.Asset &&
        source.Hash == file.Hash && source.Source != Guid.Empty && source.Revision > 0 &&
        source.Expires > now && source.Display && source.Retain && source.Public && !source.Locked &&
        source.Local && (route == Destination.BuiltIn || source.External) &&
        (source.Reveal == null || source.Reveal is >= 1 and <= 100 && file.Position is >= 0 and <= 100 && file.Position >= source.Reveal) &&
        Enum.IsDefined(source.Kind) && source.Kind.ToString() == file.Media &&
        !string.IsNullOrWhiteSpace(source.Citation) && source.Citation.Length <= 160 && !source.Citation.Any(char.IsControl);

    // First require a direct assertion, without consulting identities or asking a model for a subtype.
    // Only keep the explicit current-adaptation clause. Do not send a contrasting continuity.
    private static string? SupportedClause(string text)
    {
        if (text.Contains('?') || text.Contains('!'))
        {
            return null;
        }
        // Keep only a positive current-version claim followed by an explicit omission in a different version.
        // A denial, a correction or an additional assertion does not qualify as an omission.
        var contrast = Regex.Match(text,
            @" in this (?:adaptation|version|continuity|edition),? (?:even though|although|while|whereas) the (?:original|novel|comic|film|source) (?:never mentions|does not mention|omits) [\p{L}\p{N}' -]{1,80}\.?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant |
            RegexOptions.NonBacktracking);
        return contrast.Success ? text[..contrast.Index] + "." : text;
    }

    private static IEnumerable<(string From, string To, Relation Relation, string? Role, string? Required)> Claims(string clause)
    {
        var text = clause.TrimEnd('.');
        var phrases = Phrases.Select(p => (p.Phrase, p.Relation, p.Role, Required: (string?)null))
            .Concat(Introductions.Select(i => (i.Phrase, i.Relation, Role: i.Relation == Relation.Crew ? "captain" : null, Required: (string?)i.Type)));
        foreach (var (phrase, relation, role, required) in phrases)
        {
            var parts = text.Split(" " + phrase + " ", StringSplitOptions.TrimEntries);
            if (parts.Length == 2)
            {
                yield return (parts[0], parts[1], relation, role, phrase switch
                {
                    "casts" => "spell",
                    "takes place aboard" => "vessel",
                    _ => required
                });
            }
        }
        const string siblings = " are siblings";
        if (text.EndsWith(siblings, StringComparison.Ordinal) &&
            text[..^siblings.Length].Split(" and ", StringSplitOptions.TrimEntries) is [var left, var right])
        {
            yield return (left, right, Relation.Sibling, null, null);
        }
        if (text.Split(" is protected by ", StringSplitOptions.TrimEntries) is [var beneficiary, var protector])
        {
            yield return (protector, beneficiary, Relation.Protects, null, null);
        }
    }

    internal static DiscoveredLink[] Find(WorldFile file, WorldIdentities ids, Destination route,
        IEnumerable<WorldExcerpt> excerpts, DateTimeOffset now)
    {
        var sources = excerpts.Take(65).ToArray();
        if (sources.Length > 64 || sources.DistinctBy(x => x.Source).Count() != sources.Length)
        {
            return [];
        }

        GuideEntry? Resolve(string name)
        {
            var matches = Matches(ids, name);
            return matches.Length == 1 ? ids.Entries[matches[0]] : null;
        }

        var result = new List<DiscoveredLink>();
        var seen = new HashSet<Connection>();
        foreach (var source in sources.OrderBy(x => x.Source))
        {
            if (!Allowed(file, ids, source, route, now) || Extract(source) is not { Length: > 0 } statement)
            {
                continue;
            }

            var candidates = new List<DiscoveredLink>();
            if (SupportedClause(statement) is not { } clause)
            {
                continue;
            }
            foreach (var (left, right, relation, role, required) in Claims(clause))
            {
                if (Resolve(left) is not { } from || Resolve(right) is not { } to ||
                    from.Id == to.Id || from.Class.Type == null || to.Class.Type == null ||
                    from.Name.Length > 80 || to.Name.Length > 80 || from.Name.Any(char.IsControl) || to.Name.Any(char.IsControl) ||
                    required != null && !WorldVocabulary.Sample.IsA(to.Class, required) ||
                    WorldConnections.Describe(from.Class, to.Class, new(from.Id, relation, to.Id, role)) == null)
                {
                    continue;
                }
                candidates.Add(new(new(file.Asset, file.Hash, file.Edition, source.Account.Continuity,
                    source.Source, source.Revision, source.Expires, source.Citation, clause,
                    from.Name, from.Class.Type, relation.ToString(), to.Name, to.Class.Type, role,
                    source.Reveal, External: source.External), from.Id, to.Id));
            }
            if (candidates.Count != 1)
            {
                continue;
            }
            var link = candidates[0];
            var rel = Enum.Parse<Relation>(link.Grant.Relation);
            var key = rel == Relation.Sibling && link.To.CompareTo(link.From) < 0
                ? new Connection(link.To, rel, link.From) : new Connection(link.From, rel, link.To, link.Grant.Role);
            if (seen.Add(key))
            {
                result.Add(link);
            }
        }
        return result.Count <= 16 ? result.ToArray() : [];
    }
}
