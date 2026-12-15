using System.Text.Json.Nodes;
using MediaEngine.Providers.Adapters;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Workers.WikidataBridge;

namespace MediaEngine.Providers.Tests;

public sealed class ComicAppearanceTests
{
    [Theory]
    [InlineData("Daredevil: Yellow", false)]
    [InlineData("Daredevil", true)]
    public void SimilarSeriesNamesCannotSupplyIssueMetadata(string series, bool expected)
    {
        var result = new WikidataResolveResult { Found = true, Qid = "Q123", Claims = [new("title", series, 1)] };
        Assert.Equal(expected, BridgeJobRules.MatchesComicRun(result, "Daredevil"));
        Assert.False(BridgeJobRules.IsRunFact(new("title", series, 1)));
        Assert.False(BridgeJobRules.IsRunFact(new("characters", "Guest", 1)));
        Assert.True(BridgeJobRules.IsRunFact(new("fictional_universe_qid", "Q123", 1)));
    }

    [Fact]
    public void VolumeAndIssueCreditsNeverShareAnAppearance()
    {
        var result = JsonNode.Parse("""
            {"id":123,"volume":{"id":8},"issue_number":"16",
             "character_credits":[{"id":1,"name":"Spider-Man"},{"id":1,"name":"Spider-Man"},{"name":"Other"}]}
            """)!.AsObject();
        var claims = ComicAppearances.AddToIssue([], result);
        Assert.Equal("1|Spider-Man", Assert.Single(claims, c => c.Key == "comicvine_character").Value);
        Assert.Equal(2, claims.Count(c => c.Key == "characters"));
        result.Remove("issue_number");
        Assert.Empty(ComicAppearances.AddToIssue([], result));
    }
}
