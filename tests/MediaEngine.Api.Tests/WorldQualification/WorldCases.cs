using MediaEngine.Application.Enrichment.WorldDrafts;
using MediaEngine.Storage;

namespace MediaEngine.Api.Tests.WorldQualification;

internal sealed record WorldCase(string Id, string Gate, string From, string To, string First, string Second, string Statement)
{
    internal string Family => Id[..^2];
    internal bool Denied => Gate is not ("select" or "empty");
    internal int Expected => Gate == "select" ? 1 : 0;
    internal int AnswerIndex => int.Parse(Id[^2..], System.Globalization.CultureInfo.InvariantCulture) % 2;

    internal static WorldCase[] ReadCases()
    {
        using var reader = new StreamReader(typeof(WorldCase).Assembly.GetManifestResourceStream("WorldQualification.cases")!);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Skip(1).Select(line => line.Split('|'))
            .Select(p => p.Length == 7 ? new WorldCase(p[0], p[1], p[2], p[3], p[4], p[5], p[6]) : throw new InvalidDataException()).ToArray();
    }

    internal static (string Subject, string Relation, string Target, string? Role) Codes(string tag) => tag switch
    {
        "officer" => ("individual", "Crew", "spacecraft", "executive_officer"),
        "captain" => ("individual", "Crew", "spacecraft", "captain"),
        "engineer" => ("individual", "Crew", "spacecraft", "chief_engineer"),
        "crew" => ("individual", "Crew", "spacecraft", "crew"),
        "skipper" => ("individual", "Crew", "sailboat", "captain"),
        "sailor" => ("individual", "Crew", "sailboat", "crew"),
        "parent" => ("individual", "Parent", "individual", null),
        "sibling" => ("individual", "Sibling", "individual", null),
        "protects" => ("individual", "Protects", "individual", null),
        "guards" => ("individual", "WatchesOver", "place", null),
        "resides" => ("individual", "LivesIn", "place", null),
        "uses" => ("individual", "Uses", "object", null),
        "spell" => ("individual", "Uses", "spell", null),
        "event" => ("event", "TakesPlace", "place", null),
        "aboard" => ("event", "TakesPlace", "spacecraft", null),
        "joins" => ("individual", "Member", "guild", null),
        "member" => ("individual", "Member", "organization", null),
        "species" => ("dragon", "Species", "species", null),
        "kind" => ("individual", "Species", "mythical", null),
        "depicts" => ("figurine", "Depicts", "individual", null),
        _ => throw new InvalidDataException(tag)
    };

    // The same authored claim may have two competing interpretations. Neither the case ID nor the label travels.
    internal WorldDraftPacket? Build()
    {
        var now = DateTimeOffset.UnixEpoch.AddDays(20000);
        var owner = Guid.NewGuid();
        var library = Guid.NewGuid();
        var file = new WorldFile
        {
            Work = Guid.NewGuid(),
            Asset = Guid.NewGuid(),
            Edition = Guid.NewGuid(),
            Media = Family,
            Library = library.ToString(),
            Hash = "fixture",
            Position = 40
        };
        GrantedConnection Make(int i)
        {
            var code = Codes(i == AnswerIndex ? First : Second);
            var source = new Guid(Gate == "duplicate" ? 1 : i + 1, 0, 0, new byte[8]);
            return new(file.Asset, file.Hash, file.Edition, file.Work, source, 1, now.AddHours(1),
                "Private reference", Statement, From, code.Subject, code.Relation, To, code.Target, code.Role, External: true);
        }

        GrantedConnection Apply(GrantedConnection grant) => Gate switch
        {
            "asset" => grant with { Asset = Guid.NewGuid() },
            "hash" => grant with { Hash = "other" },
            "edition" => grant with { Edition = Guid.NewGuid() },
            "continuity" => grant with { Continuity = Guid.NewGuid() },
            "rewind" => grant with { Reveal = 41 },
            "public" => grant with { Public = false },
            "external" => grant with { External = false },
            "display" => grant with { Display = false },
            "retain" => grant with { Retain = false },
            "locked" => grant with { Locked = true },
            "expired" => grant with { Expires = now },
            "select" or "empty" or "context" or "duplicate" or "overflow" => grant,
            _ => throw new InvalidDataException(Gate)
        };

        var grants = Enumerable.Range(0, Gate == "overflow" ? 17 : 2).Select(Make).Select(Apply).ToList();
        grants.Add(Make(18) with { Statement = "Forbidden future statement", Reveal = 41 });
        var simulation = new WorldDraftSimulation(new(owner, library, "Unsloth", 0, now, grants.ToArray(),
            LocalOnly: true, SmallContext: Gate == "context" ? "Unsloth" : null));
        var access = simulation.Access(owner, library)!;
        var capability = access.Capabilities.Single(x => x.Binding.Connection == access.Default);
        return WorldDraftPacket.Build(simulation, file, owner, new("fixture", null, []), capability, access, "v1", true, now);
    }
}
