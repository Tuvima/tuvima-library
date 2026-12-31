using MediaEngine.Contracts.Universe;

namespace MediaEngine.Web.Components.Universe;

public sealed record ExplorerDiagram(UniverseContentsTileDto Center, IReadOnlyList<ExplorerDiagram.Node> Nodes)
{
    public sealed record Node(UniverseContentsTileDto Tile, bool Reciprocal = false);

    public static IReadOnlyList<ExplorerDiagram> Crews(UniverseContentsDto? contents)
    {
        if (contents is null || contents.Links.Count == 0)
        {
            return [];
        }

        var people = Visible(contents, "characters");
        var vessels = Visible(contents, "objects");
        var pairs = contents.Links.Where(l => l.Kind is "crew" or "crew_of")
            .Select(l => l.Kind == "crew" ? (Ship: l.From, Person: l.To, l.Kind) : (Ship: l.To, Person: l.From, l.Kind))
            .Where(l => vessels.ContainsKey(l.Ship) && people.ContainsKey(l.Person));
        return pairs.GroupBy(l => l.Ship)
            .Select(group => new ExplorerDiagram(vessels[group.Key], group.GroupBy(l => l.Person)
                .Select(p => new Node(people[p.Key], p.Select(l => l.Kind).Distinct().Count() == 2))
                .OrderByDescending(n => n.Reciprocal).ThenBy(n => n.Tile.Label, StringComparer.OrdinalIgnoreCase).ToList()))
            .OrderByDescending(g => g.Nodes.Count).ThenBy(g => g.Center.Label, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static Dictionary<Guid, UniverseContentsTileDto> Visible(UniverseContentsDto contents, string key) =>
        contents.Sections.Where(s => s.Key == key).SelectMany(s => s.Tiles).Where(t => !t.NoPlotDetails)
            .ToDictionary(t => t.Id);

    // The Solar System layout is a schematic. A name alone never establishes membership or an orbit.
    public static ExplorerDiagram? Solar(UniverseContentsDto contents)
    {
        var places = Visible(contents, "places");
        var stars = places.Values.Where(p => p.Label is "Sol" or "Sun");
        foreach (var star in stars)
        {
            var system = contents.Links.FirstOrDefault(l => l.From == star.Id && l.Kind is "located_in" or "part_of");
            var planets = contents.Links.Where(l => l.Kind == "orbits" && l.To == star.Id).Select(l => l.From).ToHashSet();
            var members = contents.Links.Where(l => l.To == system?.To && l.Kind is "located_in" or "part_of")
                .Select(l => l.From).ToHashSet();
            var nodes = places.Values.Where(p => members.Contains(p.Id) || planets.Contains(p.Id))
                .Where(p => p.Label is "Mercury" or "Venus" or "Earth" or "Mars" or "Asteroid Belt"
                    or "Jupiter" or "Saturn" or "Uranus" or "Neptune" or "Kuiper belt")
                .DistinctBy(p => p.Label).Select(p => new Node(p)).ToList();
            if (nodes.Count(n => planets.Contains(n.Tile.Id)) >= 2)
            {
                return new ExplorerDiagram(star, nodes);
            }
        }

        return null;
    }
}
