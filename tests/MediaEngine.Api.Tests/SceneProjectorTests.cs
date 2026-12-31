using MediaEngine.Application.Enrichment.WorldDrafts;
using MediaEngine.Storage;

namespace MediaEngine.Api.Tests;

public sealed class SceneProjectorTests
{
    private static readonly LensCastRow[] Cast =
    [
        new("Q1", "Teddy", "Actor", null),
        new("Q2", "Don", null, null),
        new("Q3", "Lou Burton", null, null),
    ];

    [Theory]
    [InlineData("TEDDY: Wait, Don.", "Teddy")]
    [InlineData("[Teddy] Wait, Don.", "Teddy")]
    [InlineData("(Teddy) Wait, Don.", "Teddy")]
    [InlineData("Wait, Don.", null)]
    [InlineData("[Teddy] Wait, Don. - Later.", null)]
    public void SpeakerNeedsAnEarlierIntroductionAndAnExplicitSingleSpeakerLabel(string line, string? expected)
    {
        LensCueRow[] cues = [new(0, 1000, "Hi Teddy."), new(1200, 2000, line)];
        var card = SceneProjector.Project(cues, Cast, [], 2)!;
        Assert.Equal("Don", card.Name);
        Assert.Equal(expected, card.Speaker);
        Assert.Null(SceneProjector.Project(cues[1..], Cast, [], 2)!.Speaker);
        Assert.Equal("Teddy", SceneProjector.Project(cues, Cast, [], 1.999)!.Name);
    }

    [Fact]
    public void NeverInferNamesFromContractionsOrConflictingSurnames()
    {
        Assert.Null(SceneProjector.Project([new(0, 1000, "Don't forget Lou Reed.")], Cast, [], 1));
        Assert.Null(SceneProjector.Project([new(0, 1000, "Hi Lou.")], [.. Cast, new("Q4", "Lou Smith", null, null)], [], 1));
    }

    [Fact]
    public void RequireAnUnambiguousGraphEdgeAndCompletedRelationshipEvidence()
    {
        LensCastRow[] cast = [new("Q1", "Enzo Ferrari", "Actor", null)];
        LensRelationRow[] edges = [new("Q1", "child", "Q2", "Alfredo Ferrari"), new("Q1", "sibling", "Q3", "Alfredo Ferrari Jr.")];
        LensCueRow[] cues = [new(0, 1000, "Hi Enzo."), new(1500, 2000, "Alfredo, Enzo's older brother.")];
        Assert.Empty(SceneProjector.Project(cues, cast, edges, 1.999)!.Connections);
        var relation = Assert.Single(SceneProjector.Project(cues, cast, edges, 2)!.Connections);
        Assert.Equal("Alfredo · older brother", relation.Name);
        Assert.Equal("Family", relation.Kind);
        Assert.Empty(SceneProjector.Project(cues, cast, edges[..1], 2)!.Connections);
        Assert.Empty(SceneProjector.Project(cues, cast, [.. edges, new("Q1", "sibling", "Q4", "Alfredo Smith")], 2)!.Connections);
        Assert.Empty(SceneProjector.Project(cues, cast, edges, 1)!.Connections);
    }
}
