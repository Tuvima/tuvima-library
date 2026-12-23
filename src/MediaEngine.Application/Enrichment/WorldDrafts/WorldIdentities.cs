using System.Collections.Frozen;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

// Scope is supplied by the caller. Editions share an account only after work identity is verified.
internal readonly record struct StoryAccount(Guid Owner, Guid Library, Guid Work, Guid Continuity)
{
    public static StoryAccount From(WorldScope s) => new(s.Profile, s.Library, s.Work, s.Continuity);
    public bool Valid => Owner != Guid.Empty && Library != Guid.Empty && Work != Guid.Empty && Continuity != Guid.Empty;
}
internal sealed record AuthorityKey(string Namespace, string Key);
internal sealed record GuideEntry(Guid Id, StoryAccount Account, EntryClass Class, string Name,
    AuthorityKey? Authority = null, string? ReviewedRoleId = null, string? Alias = null);
internal enum MatchKind { Separate, Candidate, Verified, Conflict }
internal sealed record IdentityMatch(MatchKind Kind, Guid[] Choices);

/// <summary>Immutable identity projection. Originals retain facts, placements and artwork under their original IDs.
/// Removing a redirect therefore restores those references without guessing which source they came from.</summary>
internal sealed class WorldIdentities
{
    public StoryAccount Account { get; }
    public long Revision { get; }
    public FrozenDictionary<Guid, GuideEntry> Entries { get; }
    public FrozenDictionary<Guid, Guid> Redirects { get; }

    public WorldIdentities(StoryAccount account, IEnumerable<GuideEntry> entries,
        IReadOnlyDictionary<Guid, Guid>? redirects = null, long revision = 0)
    {
        if (!account.Valid || revision < 0)
        {
            throw new ArgumentException("Invalid scope.");
        }

        Account = account;
        Revision = revision;
        Entries = entries.ToDictionary(x => x.Id).ToFrozenDictionary();
        Redirects = (redirects ?? new Dictionary<Guid, Guid>()).ToFrozenDictionary();
        if (Entries.Values.Any(x => !Valid(x)) || Redirects.Any(x => !Entries.ContainsKey(x.Key) || !Entries.ContainsKey(x.Value)))
        {
            throw new ArgumentException("Invalid identity snapshot.");
        }

        foreach (var group in Entries.Values.GroupBy(x => Resolve(x.Id)))
        {
            var target = Entries[group.Key];
            if (group.Any(x => !Compatible(x, target)) ||
                group.Select(x => x.Authority).OfType<AuthorityKey>().Distinct().Skip(1).Any() ||
                group.Select(x => x.Class.Type).OfType<string>().Distinct().Skip(1).Any())
            {
                throw new ArgumentException("Conflicting identity cluster.");
            }
        }
        if (Entries.Values.Where(x => x.Authority != null).GroupBy(x => x.Authority).Any(g => g.Select(x => Resolve(x.Id)).Distinct().Skip(1).Any()))
        {
            throw new ArgumentException("Authority collision.");
        }
    }

    private bool Valid(GuideEntry x) => x.Account == Account && x.Id != Guid.Empty && !string.IsNullOrWhiteSpace(x.Name) &&
        WorldVocabulary.Sample.Write(x.Class) != null && (x.Authority == null ||
        !string.IsNullOrWhiteSpace(x.Authority.Namespace) && !string.IsNullOrWhiteSpace(x.Authority.Key)) &&
        (x.ReviewedRoleId == null || !string.IsNullOrWhiteSpace(x.ReviewedRoleId));

    private static bool Compatible(GuideEntry a, GuideEntry b) => a.Class.Group == b.Class.Group &&
        (a.Class.Type == null || b.Class.Type == null || a.Class.Type == b.Class.Type) &&
        (a.Authority == null || b.Authority == null || a.Authority == b.Authority);

    public Guid Resolve(Guid id)
    {
        if (!Entries.ContainsKey(id))
        {
            throw new ArgumentException("Unknown entry.");
        }

        var remaining = Redirects.Count;
        while (Redirects.TryGetValue(id, out var into))
        {
            if (remaining-- == 0)
            {
                throw new ArgumentException("Redirect cycle.");
            }

            id = into;
        }
        return id;
    }

    public IdentityMatch Match(GuideEntry candidate)
    {
        if (candidate.Account != Account)
        {
            return new(MatchKind.Separate, []);
        }

        if (!Valid(candidate))
        {
            return new(MatchKind.Conflict, []);
        }

        var matches = Entries.Values.Where(x => x.Id == candidate.Id ||
            candidate.Authority != null && candidate.Authority == x.Authority ||
            candidate.ReviewedRoleId != null && candidate.ReviewedRoleId == x.ReviewedRoleId)
            .Select(x => Resolve(x.Id)).Distinct().Order().ToArray();
        if (matches.Length != 0)
        {
            if (matches.Length > 1 || Entries.Values.Any(x => Resolve(x.Id) == matches[0] && !Compatible(x, candidate)))
            {
                return new(MatchKind.Conflict, matches);
            }

            return new(MatchKind.Verified, matches);
        }
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { candidate.Name.Trim().Normalize() };
        if (!string.IsNullOrWhiteSpace(candidate.Alias))
        {
            names.Add(candidate.Alias.Trim().Normalize());
        }

        var options = Entries.Values.Where(x => x.Class.Group == candidate.Class.Group &&
            (names.Contains(x.Name.Trim().Normalize()) || x.Alias != null && names.Contains(x.Alias.Trim().Normalize())))
            .Select(x => Resolve(x.Id)).Distinct().Order().ToArray();
        return new(options.Length > 0 ? MatchKind.Candidate : MatchKind.Separate, options);
    }

    // Proposed snapshots only. The editor must compare the expected revision and validate
    // every affected relation before committing the result in a future transaction.
    public WorldIdentities? Attach(Guid id, AuthorityKey key, long expected)
    {
        if (expected != Revision || !Entries.ContainsKey(id) || Redirects.ContainsKey(id) || Entries[id].Authority != null ||
            Entries.Values.Any(x => x.Authority == key || Resolve(x.Id) == id && x.Authority != null))
        {
            return null;
        }

        var changed = Entries[id] with { Authority = key };
        if (!Valid(changed))
        {
            return null;
        }

        return new(Account, Entries.Values.Select(x => x.Id == id ? changed : x), Redirects, Revision + 1);
    }

    public WorldIdentities? Merge(Guid from, Guid into, long expected)
    {
        if (expected != Revision || from == into || !Entries.ContainsKey(from) || !Entries.ContainsKey(into) ||
            Redirects.ContainsKey(from) || Redirects.ContainsKey(into))
        {
            return null;
        }

        var links = Redirects.ToDictionary();
        links.Add(from, into);
        try { return new(Account, Entries.Values, links, Revision + 1); }
        catch (ArgumentException) { return null; }
    }

    public WorldIdentities? Split(Guid from, long expected)
    {
        if (expected != Revision || !Redirects.ContainsKey(from))
        {
            return null;
        }

        var links = Redirects.ToDictionary();
        links.Remove(from);
        try { return new(Account, Entries.Values, links, Revision + 1); }
        catch (ArgumentException) { return null; }
    }
}
