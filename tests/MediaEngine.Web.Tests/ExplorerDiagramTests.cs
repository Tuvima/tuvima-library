using MediaEngine.Contracts.Universe;
using MediaEngine.Web.Components.Universe;

namespace MediaEngine.Web.Tests;

public sealed class ExplorerDiagramTests
{
    [Fact]
    public void CrewMergesReciprocalStatementsAndExcludesHiddenPeople()
    {
        var ship = Tile("Vessel");
        var pilot = Tile("Pilot");
        var captain = Tile("Captain", true);
        var data = new UniverseContentsDto
        {
            Sections = [Section("characters", pilot, captain), Section("objects", ship)],
            Links =
            [
                new(ship.Id, pilot.Id, "crew"),
                new(pilot.Id, ship.Id, "crew_of"),
                new(ship.Id, captain.Id, "crew"),
                new(ship.Id, Guid.NewGuid(), "crew"),
            ],
        };
        var chart = Assert.Single(ExplorerDiagram.Crews(data));
        Assert.Equal(ship, chart.Center);
        var member = Assert.Single(chart.Nodes);
        Assert.True(member.Reciprocal);
        Assert.Equal(pilot, member.Tile);
    }

    [Fact]
    public void SolarDiagramNeedsOrbitalEvidenceAndExcludesUnrelatedNames()
    {
        var sun = Tile("Sol");
        var earth = Tile("Earth");
        var mars = Tile("Mars");
        var places = Section("places", sun, earth, mars, Tile("Jupiter"));
        Assert.Null(ExplorerDiagram.Solar(new UniverseContentsDto { Sections = [places] }));
        var solar = ExplorerDiagram.Solar(new UniverseContentsDto
        {
            Sections = [places],
            Links = [new(earth.Id, sun.Id, "orbits"), new(mars.Id, sun.Id, "orbits")],
        });
        Assert.NotNull(solar);
        Assert.Equal(2, solar.Nodes.Count);
    }

    private static UniverseContentsSectionDto Section(string key, params UniverseContentsTileDto[] tiles) =>
        new() { Key = key, Tiles = tiles };

    private static UniverseContentsTileDto Tile(string name, bool hidden = false) =>
        new() { Id = Guid.NewGuid(), Label = name, NoPlotDetails = hidden };
}
