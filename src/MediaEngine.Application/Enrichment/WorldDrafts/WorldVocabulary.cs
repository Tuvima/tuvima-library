using System.Collections.Frozen;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

internal sealed record EntryType(string Code, string Group, string English, string French,
    string? Parent = null, string? Successor = null, bool Crewed = false);

internal sealed record EntryClass(string Group, string? Type = null, string? LegacyLabel = null);
internal sealed record TypeEnvelope(int Version, string Group, string? Type, string? LegacyLabel = null);

/// <summary>Local candidate vocabulary. Wire v1 remains the much smaller provider contract.</summary>
internal sealed class WorldVocabulary
{
    public const int Version = 2;
    private static readonly FrozenSet<string> Groups = new[]
        { "characters", "factions", "places", "events", "objects", "species", "concepts" }.ToFrozenSet();

    public static WorldVocabulary Sample { get; } = new([
        new("individual","characters","Individual","Individu"),
        new("dragon","characters","Dragon","Dragon","individual"),
        new("organization","factions","Organization","Organisation"),
        new("guild","factions","Guild","Guilde","organization"),
        new("place","places","Place","Lieu"),
        new("event","events","Event","Événement"),
        new("object","objects","Object","Objet"),
        new("species","species","Species","Espèce"),
        new("idea","concepts","Idea","Idée"),
        new("valley","places","Valley","Vallée"),
        new("voyage","events","Voyage","Voyage"),
        new("vehicle","objects","Vehicle","Véhicule"),
        new("vessel","objects","Vessel","Vaisseau","vehicle"),
        new("watercraft","objects","Watercraft","Embarcation","vessel"),
        new("submarine","objects","Submarine","Sous-marin","watercraft",Crewed:true),
        new("airship","objects","Airship","Dirigeable","vessel",Crewed:true),
        new("sailboat","objects","Sailboat","Voilier","watercraft",Crewed:true),
        new("spacecraft","objects","Spacecraft","Vaisseau spatial","vessel",Crewed:true),
        new("starship","objects","Starship","Vaisseau",Successor:"spacecraft"),
        new("container","objects","Container","Contenant"),
        new("figurine","objects","Figurine","Figurine"),
        new("mythical","species","Mythical creature","Créature mythique"),
        new("spell","concepts","Spell","Sort")
    ]);

    public IEnumerable<EntryClass> Current => _types.Values.Where(t => t.Successor == null)
        .OrderBy(t => t.Code).Select(t => new EntryClass(t.Group, t.Code));

    private readonly FrozenDictionary<string, EntryType> _types;
    public WorldVocabulary(IEnumerable<EntryType> definitions)
    {
        _types = definitions.ToDictionary(x => x.Code, StringComparer.Ordinal).ToFrozenDictionary();
        foreach (var type in _types.Values)
        {
            if (!Groups.Contains(type.Group) || string.IsNullOrWhiteSpace(type.Code) ||
                string.IsNullOrWhiteSpace(type.English) || string.IsNullOrWhiteSpace(type.French) ||
                type.Parent != null && type.Successor != null || type.Crewed && type.Group is not ("characters" or "objects"))
            {
                throw new ArgumentException("Invalid entry type.");
            }

            var seen = new HashSet<string> { type.Code };
            var current = type;
            while ((current.Successor ?? current.Parent) is string next)
            {
                if (!seen.Add(next) || !_types.TryGetValue(next, out var target) || target.Group != type.Group ||
                    current.Parent != null && target.Successor != null)
                {
                    throw new ArgumentException("Invalid vocabulary link.");
                }

                current = target;
            }
        }
    }

    public static EntryClass? FromV1(string kind) => kind switch
    {
        "ship" => new("objects", LegacyLabel: "ship"),
        "object" => new("objects"),
        "character" => new("characters"),
        "organization" => new("factions", "organization"),
        "place" => new("places"),
        _ => null
    };

    public EntryClass? Read(TypeEnvelope value)
    {
        if (value.Version != Version || !Groups.Contains(value.Group) ||
            value.LegacyLabel != null && (value.LegacyLabel != "ship" || value.Group != "objects" || value.Type != null))
        {
            return null;
        }

        if (value.Type == null)
        {
            return new(value.Group, LegacyLabel: value.LegacyLabel);
        }

        if (!_types.TryGetValue(value.Type, out var type) || type.Group != value.Group)
        {
            return null;
        }

        while (type.Successor is string code)
        {
            type = _types[code];
        }

        return new(type.Group, type.Code);
    }

    public TypeEnvelope? Write(EntryClass value)
    {
        var result = new TypeEnvelope(Version, value.Group, value.Type, value.LegacyLabel);
        return Read(result) == value ? result : null;
    }

    public string? Label(string code, string language) => _types.TryGetValue(code, out var type)
        ? language.Split('-')[0] == "fr" ? type.French : type.English : null;

    public IEnumerable<string> Ancestors(EntryClass value)
    {
        if (Write(value) == null)
        {
            yield break;
        }

        for (var key = value.Type; key != null; key = _types[key].Parent)
        {
            yield return key;
        }
    }

    // Keep the reviewed leaf. A parent is a compatibility constraint, not a competing label.
    public bool IsA(EntryClass value, string required) => Ancestors(value).Contains(required, StringComparer.Ordinal);

    public bool CanHaveCrew(EntryClass value) => Ancestors(value).Any(code => _types[code].Crewed);
}
