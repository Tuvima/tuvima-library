using System.Collections.Frozen;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

internal enum Relation { Protects, WatchesOver, LivesIn, Species, Depicts, Crew, Member, TakesPlace, Sibling, Parent, Uses, Partner, Participates }
internal sealed record Connection(Guid From, Relation Relation, Guid To, string? Role = null, string? Period = null);
internal sealed record Citation(Guid Source, long Revision, string Reference, DateTimeOffset Expires, bool Permitted = true);
internal sealed record Assertion(StoryAccount Account, Connection Fact, Citation[] Sources, bool Reviewed = false,
    Guid? Edition = null, long? Reveal = null, bool SafeIntroduction = false);
internal sealed record ReaderView(StoryAccount Account, Guid Edition, long? Position, DateTimeOffset Now,
    FrozenSet<Guid> AllowedEntries);
internal sealed record VisibleLink(Guid To, string Label, Connection Fact, IReadOnlyList<Citation> Sources);
internal sealed record WorldPath(IReadOnlyList<VisibleLink> Steps, bool Found, bool Limited = false);

/// <summary>One short-lived projection per access decision. Never compute an unrestricted route and redact afterward.</summary>
internal sealed class WorldConnections
{
    private readonly Dictionary<Guid, List<VisibleLink>> _links = new();
    private readonly HashSet<Connection> _visible = [];
    private readonly WorldIdentities _ids;
    public ReaderView Reader { get; }

    public WorldConnections(WorldIdentities ids, ReaderView reader, IEnumerable<Assertion> claims)
    {
        Reader = reader;
        _ids = ids;
        if (ids.Account != reader.Account || reader.Edition == Guid.Empty)
        {
            return;
        }

        foreach (var id in reader.AllowedEntries)
        {
            if (ids.Entries.ContainsKey(id) && ids.Resolve(id) == id)
            {
                _links.Add(id, []);
            }
        }

        // Never borrow the placement of another edition, even when the work matches.
        var authorized = claims.Where(x => x.Account == reader.Account && x.Reviewed &&
            (x.Edition == null || x.Edition == reader.Edition) &&
            (x.Reveal == null ? x.SafeIntroduction : x.Edition == reader.Edition && x.Reveal >= 0 && reader.Position >= x.Reveal));
        var facts = new Dictionary<Connection, HashSet<Citation>>();
        foreach (var claim in authorized)
        {
            var key = Canonical(claim.Fact);
            if (key == null || Describe(key) == null)
            {
                continue;
            }

            if (!facts.TryGetValue(key, out var sources))
            {
                facts[key] = sources = [];
            }

            foreach (var source in claim.Sources)
            {
                if (source.Permitted && source.Expires > reader.Now && source.Source != Guid.Empty &&
                   source.Revision > 0 && !string.IsNullOrWhiteSpace(source.Reference))
                {
                    sources.Add(source);
                }
            }
        }
        foreach (var (fact, sources) in facts)
        {
            if (sources.Count == 0)
            {
                continue;
            }

            var evidence = Array.AsReadOnly(sources.OrderBy(c => c.Source).ThenBy(c => c.Revision).ThenBy(c => c.Reference, StringComparer.Ordinal).ToArray());
            var (forward, inverse) = Describe(fact)!.Value;
            _links[fact.From].Add(new(fact.To, forward, fact, evidence));
            _links[fact.To].Add(new(fact.From, inverse, fact, evidence));
            _visible.Add(fact);
        }
        foreach (var id in _links.Keys.ToArray())
        {
            _links[id] = _links[id].OrderBy(link => link.To).ThenBy(link => link.Fact.Relation)
                .ThenBy(link => link.Fact.From).ThenBy(link => link.Fact.Role, StringComparer.Ordinal)
                .ThenBy(link => link.Fact.Period, StringComparer.Ordinal).ToList();
        }
    }

    public bool Contains(Guid id) => _links.ContainsKey(id);
    public bool Supports(Connection fact) => Canonical(fact) is { } key && _visible.Contains(key);
    public IReadOnlyList<VisibleLink> Links(Guid id, bool family = false) =>
        _links.TryGetValue(id, out var list) ? list.Where(x => !family || x.Fact.Relation is Relation.Sibling or Relation.Parent or Relation.Partner).ToArray() : [];

    private Connection? Canonical(Connection fact)
    {
        if (!Reader.AllowedEntries.Contains(fact.From) || !Reader.AllowedEntries.Contains(fact.To) ||
            !_ids.Entries.ContainsKey(fact.From) || !_ids.Entries.ContainsKey(fact.To))
        {
            return null;
        }

        var a = _ids.Resolve(fact.From);
        var b = _ids.Resolve(fact.To);
        if (a == b || !Contains(a) || !Contains(b))
        {
            return null;
        }

        if (fact.Relation is Relation.Sibling or Relation.Partner && a.CompareTo(b) > 0)
        {
            (a, b) = (b, a);
        }

        return fact with { From = a, To = b, Role = fact.Role == "XO" ? "executive_officer" : fact.Role };
    }

    private (string, string)? Describe(Connection fact)
    {
        var a = _ids.Entries[fact.From].Class;
        var b = _ids.Entries[fact.To].Class;
        return Describe(a, b, fact);
    }

    internal static (string, string)? Describe(EntryClass a, EntryClass b, Connection fact)
    {
        if (fact.Relation != Relation.Crew && fact.Role != null)
        {
            return null;
        }

        return (a.Group, fact.Relation, b.Group) switch
        {
            ("characters", Relation.Protects, "characters") => ("Protects", "Protected by"),
            ("characters", Relation.WatchesOver, "places") => ("Watches over", "Watched over by"),
            ("characters", Relation.LivesIn, "places") => ("Lives in", "Home to"),
            ("characters", Relation.Species, "species") => ("Belongs to", "Known individual"),
            ("objects", Relation.Depicts, "characters" or "species") => ("Depicts", "Depicted in"),
            ("characters", Relation.Uses, "concepts" or "objects") => ("Uses", "Used by"),
            ("characters", Relation.Member, "factions") => ("Member of", "Member"),
            ("characters", Relation.Participates, "events") => ("Participates in", "Participant"),
            ("events", Relation.TakesPlace, "places" or "objects") => ("Takes place at", "Event"),
            ("characters", Relation.Partner, "characters") => ("Partner", "Partner"),
            ("characters", Relation.Parent, "characters") => ("Parent of", "Child of"),
            ("characters", Relation.Sibling, "characters") => ("Sibling", "Sibling"),
            ("characters", Relation.Crew, _) when WorldVocabulary.Sample.CanHaveCrew(b) && fact.Role == "crew"
                => ("Crew member of", "Crew"),
            ("characters", Relation.Crew, _) when WorldVocabulary.Sample.CanHaveCrew(b) &&
                fact.Role is "executive_officer" or "chief_engineer" or "crew" or "captain" or "pilot" or "engineer" or "medic"
                => (fact.Role.Replace('_', ' ') + " aboard", "Crew · " + fact.Role.Replace('_', ' ')),
            _ => null
        };
    }

    public WorldPath Find(Guid from, Guid to, int depth = 6, int nodes = 256, int fanOut = 32, Relation? only = null)
    {
        if (!Contains(from) || !Contains(to))
        {
            return new([], false);
        }

        if (depth is < 0 or > 12 || nodes is < 1 or > 4096 || fanOut is < 1 or > 256)
        {
            return new([], false, true);
        }

        var queue = new Queue<(Guid Id, int Level)>();
        var seen = new HashSet<Guid> { from };
        var previous = new Dictionary<Guid, (Guid Id, VisibleLink Edge)>();
        queue.Enqueue((from, 0));
        var limited = false;
        while (queue.TryDequeue(out var current))
        {
            if (current.Id == to)
            {
                var steps = new List<VisibleLink>();
                for (var id = to; id != from; id = previous[id].Id)
                {
                    steps.Add(previous[id].Edge);
                }

                steps.Reverse();
                return new(steps, true, limited);
            }
            var count = 0;
            foreach (var edge in _links[current.Id])
            {
                if (only != null && edge.Fact.Relation != only || seen.Contains(edge.To))
                {
                    continue;
                }

                if (current.Level >= depth || seen.Count >= nodes || ++count > fanOut)
                {
                    limited = true;
                    break;
                }
                seen.Add(edge.To);
                previous.Add(edge.To, (current.Id, edge));
                queue.Enqueue((edge.To, current.Level + 1));
            }
        }
        return new([], false, limited);
    }
}
