using System.Text.Json.Nodes;
using MediaEngine.Application.ItemCanonical;
using MediaEngine.Application.Metadata;

namespace MediaEngine.Application.Tests;

public sealed class TvdbSeasonOrderTests
{
    [Fact]
    public void DefaultOrderExcludesDvdSeasonWithTheSameNumber()
    {
        var series = JsonNode.Parse("""{"defaultSeasonType":1}""");
        var aired = JsonNode.Parse("""{"id":1871836,"number":1,"type":{"id":1}}""");
        var dvd = JsonNode.Parse("""{"id":2203923,"number":1,"type":{"id":2}}""");
        var unknown = JsonNode.Parse("""{"id":999,"number":1}""");

        Assert.True(TvdbShowOrderRules.IsDefaultTvdbSeason(aired, series));
        Assert.False(TvdbShowOrderRules.IsDefaultTvdbSeason(dvd, series));
        Assert.False(TvdbShowOrderRules.IsDefaultTvdbSeason(unknown, series));
    }

    [Fact]
    public void AvailableOrdersAndSeasonMembershipFollowTheSeriesManifest()
    {
        var series = JsonNode.Parse("""{"defaultSeasonType":1,"seasons":[{"id":101,"number":1,"type":{"id":1,"name":"official"}},{"id":201,"number":1,"type":{"id":2,"name":"dvd"}},{"id":301,"number":1,"type":{"id":3,"name":"absolute"}}]}""");
        var official = series!["seasons"]![0];
        var dvd = series["seasons"]![1];
        var absolute = series["seasons"]![2];

        Assert.Equal(["default", "official", "dvd", "absolute"], TvdbShowOrderRules.GetAvailableTvdbSeasonTypes(series));
        Assert.True(TvdbShowOrderRules.IsTvdbSeasonInOrder(official, series, "official"));
        Assert.False(TvdbShowOrderRules.IsTvdbSeasonInOrder(dvd, series, "official"));
        Assert.True(TvdbShowOrderRules.IsTvdbSeasonInOrder(dvd, series, "dvd"));
        Assert.True(TvdbShowOrderRules.IsTvdbSeasonInOrder(absolute, series, "absolute"));
    }

    [Fact]
    public void EpisodeMustBelongToTheConfirmedSeason()
    {
        var seasonOne = JsonNode.Parse("""{"id":101,"number":1,"type":{"id":1}}""");
        var firstEpisode = JsonNode.Parse("""{"id":1001,"seasonId":101,"seasonNumber":1,"number":1}""");
        var secondSeasonEpisode = JsonNode.Parse("""{"id":2001,"seasonNumber":2,"number":1}""");
        var conflictingSeasonId = JsonNode.Parse("""{"id":1002,"seasonId":999,"seasonNumber":1,"number":2}""");

        Assert.True(TvdbShowOrderRules.IsTvdbEpisodeInSeason(firstEpisode, seasonOne));
        Assert.False(TvdbShowOrderRules.IsTvdbEpisodeInSeason(secondSeasonEpisode, seasonOne));
        Assert.False(TvdbShowOrderRules.IsTvdbEpisodeInSeason(conflictingSeasonId, seasonOne));
    }

    [Fact]
    public void CrossShowEpisodeMoveRequiresExactRemoteParentAndDefaultOrder()
    {
        var show = JsonNode.Parse("""{"id":10,"defaultSeasonType":1,"seasons":[{"id":101,"number":1,"type":{"id":1}},{"id":201,"number":1,"type":{"id":2}}]}""");
        var episode = JsonNode.Parse("""{"id":1001,"seriesId":10,"seasonNumber":1,"number":2}""");
        var ordered = JsonNode.Parse("""{"id":1001,"seasonId":101,"seasonNumber":1,"number":2}""")!;

        Assert.Null(RetailMatchVerification.ValidateTvdbEpisodeMoveEvidence("10", "1001", 1, 2,
            show, episode, [ordered]));
        Assert.NotNull(RetailMatchVerification.ValidateTvdbEpisodeMoveEvidence("11", "1001", 1, 2,
            show, episode, [ordered]));
        Assert.NotNull(RetailMatchVerification.ValidateTvdbEpisodeMoveEvidence("10", "1001", 2, 2,
            show, episode, [ordered]));
        Assert.NotNull(RetailMatchVerification.ValidateTvdbEpisodeMoveEvidence("10", "1001", 1, 3,
            show, episode, [ordered]));
        Assert.NotNull(RetailMatchVerification.ValidateTvdbEpisodeMoveEvidence("10", "1001", 1, 2,
            show, episode, [JsonNode.Parse("""{"id":1001,"seasonId":201,"seasonNumber":1,"number":2}""")!]));
    }

    [Fact]
    public void OwnedSeasonTwoSelectsDefaultSeasonTwoRatherThanSpecialsOrAnotherOrder()
    {
        var series = JsonNode.Parse("""{"defaultSeasonType":1,"seasons":[{"id":100,"number":0,"type":{"id":1}},{"id":201,"number":2,"type":{"id":2}},{"id":102,"number":2,"type":{"id":1}}]}""");

        Assert.Equal("102", TvdbShowOrderRules.FindDefaultTvdbSeason(series, 2)?["id"]?.ToString());
        Assert.Null(TvdbShowOrderRules.FindDefaultTvdbSeason(series, 3));
    }

    [Fact]
    public void ShowOrderTakesPrecedenceOverLegacySeasonOrder()
    {
        var series = JsonNode.Parse("""{"seasons":[{"id":101,"number":1,"type":{"id":1,"name":"official"}},{"id":201,"number":1,"type":{"id":2,"name":"dvd"}}]}""");
        var legacySeason = new Dictionary<string, string> { ["tvdb_season_type"] = "dvd" };
        var show = new Dictionary<string, string> { ["tvdb_season_type"] = "official" };

        Assert.Equal("official", TvdbShowOrderRules.ResolveTvdbSeasonType(null, legacySeason, show, series));
    }

    [Fact]
    public void UnknownNamedOrderIsNotAdvertisedOrAccepted()
    {
        var series = JsonNode.Parse("""{"seasons":[{"id":401,"number":1,"type":{"id":99,"name":"unknown"}}]}""");

        Assert.Equal(["default"], TvdbShowOrderRules.GetAvailableTvdbSeasonTypes(series));
        Assert.Null(TvdbShowOrderRules.ResolveTvdbSeasonType(
            "unknown", new Dictionary<string, string>(), new Dictionary<string, string>(), series));
    }

    [Theory]
    [InlineData("alternate")]
    [InlineData("regional")]
    [InlineData("altdvd")]
    [InlineData("alttwo")]
    public void AlternateOrdersRequireAnAdvertisedSelectorAndRespectSeasonMembership(string selector)
    {
        var season = new JsonObject
        {
            ["number"] = 1,
            ["type"] = new JsonObject { ["name"] = "Localized order", ["type"] = selector },
        };
        var show = new JsonObject { ["seasons"] = new JsonArray(season) };
        var empty = new Dictionary<string, string>();
        Assert.Equal(selector, TvdbShowOrderRules.ResolveTvdbSeasonType(selector, empty, empty, show));
        Assert.True(TvdbShowOrderRules.IsTvdbSeasonInOrder(season, show, selector));
        Assert.False(TvdbShowOrderRules.IsTvdbSeasonInOrder(season, show, "official"));
        Assert.Null(TvdbShowOrderRules.ResolveTvdbSeasonType(selector, empty, empty, new JsonObject()));
    }
}
