using System.Net;
using MediaEngine.Domain;
using MediaEngine.Domain.Enums;
using MediaEngine.Providers.Models;

namespace MediaEngine.Providers.Tests.ProviderRecording;

public sealed class SeasonEpisodeCatalogueTests
{
    private static ProviderLookupRequest Episode(Dictionary<string, string>? hints = null) => new()
    {
        EntityId = Guid.NewGuid(),
        EntityType = EntityType.MediaAsset,
        MediaType = MediaType.TV,
        ShowName = "Fixture",
        Title = "Second",
        SeasonNumber = "1",
        EpisodeNumber = "2",
        Language = "fr",
        Country = "CA",
        Hints = hints,
    };

    private const string Search = """{"results":[{"id":91,"name":"Fixture"}]}""";
    private const string Show = """{"id":91,"name":"Fixture","overview":"Season overview","first_air_date":"2022-04-01","poster_path":"/a.jpg"}""";
    private const string Season = """{"season_number":1,"episodes":[{"id":900,"show_id":91,"season_number":1,"episode_number":1,"name":"First"},{"id":901,"show_id":91,"season_number":1,"episode_number":2,"name":"Second","overview":"Episode overview"}]}""";

    [Fact]
    public async Task ResolvesTheExactEpisodeAndKeepsTheShowIdentityAndDescriptionDistinct()
    {
        var handler = new RecordingHandler(request =>
        {
            Assert.Contains("language=fr-CA", request.Url);
            return RecordingHandler.Json(request.Url.Contains("/search/tv?") ? Search :
                request.Url.Contains("/tv/91/season/1?") ? Season : Show);
        });
        var claims = await ShippedProviderHarness.Tmdb(handler).FetchAsync(Episode());
        Assert.Contains(claims, c => c.Key == BridgeIdKeys.TmdbId && c.Value == "91");
        Assert.Contains(claims, c => c.Key == BridgeIdKeys.TmdbEpisodeId && c.Value == "901");
        Assert.Contains(claims, c => c.Key == "show_description" && c.Value == "Season overview");
        Assert.Contains(claims, c => c.Key == "episode_description" && c.Value == "Episode overview");
        Assert.Equal("Second", Assert.Single(claims, c => c.Key == "title").Value);
        Assert.Equal(3, handler.Lines.Count);
    }

    [Theory]
    [InlineData("wrong-id")]
    [InlineData("duplicate")]
    [InlineData("wrong-show")]
    [InlineData("wrong-season")]
    [InlineData("empty")]
    public async Task NeverTurnsAnUnverifiedEpisodeIntoAShowOnlyMatch(string problem)
    {
        var season = problem switch
        {
            "empty" => """{"season_number":1,"episodes":[]}""",
            "duplicate" => Season.Replace("\"episode_number\":1", "\"episode_number\":2"),
            "wrong-show" => Season.Replace("\"show_id\":91", "\"show_id\":9"),
            "wrong-season" => Season.Replace("\"season_number\":1", "\"season_number\":2"),
            _ => Season,
        };
        var handler = new RecordingHandler(request => RecordingHandler.Json(
            request.Url.Contains("/season/") ? season : Show));
        var hints = new Dictionary<string, string> { [BridgeIdKeys.TmdbId] = "91" };
        if (problem == "wrong-id")
        {
            hints[BridgeIdKeys.TmdbEpisodeId] = "900";
        }

        Assert.Empty(await ShippedProviderHarness.Tmdb(handler).FetchAsync(Episode(hints)));
        Assert.Equal(2, handler.Lines.Count);
    }

    [Fact]
    public async Task GroupMustBelongToTheShowAndUsesItsOwnOrder()
    {
        var handler = new RecordingHandler(request => RecordingHandler.Json(
            request.Url.Contains("/episode_groups?") ? """{"results":[{"id":"abc"}]}""" :
            request.Url.Contains("/episode_group/abc?") ? """{"id":"abc","groups":[{"order":1,"episodes":[{"order":1,"id":955,"show_id":91,"season_number":2,"episode_number":8,"name":"Second"}]}]}""" : Show));
        var adapter = ShippedProviderHarness.Tmdb(handler);
        var hints = new Dictionary<string, string> { [BridgeIdKeys.TmdbId] = "91", ["episode_group_id"] = "xyz" };
        Assert.Empty(await adapter.FetchAsync(Episode(hints)));
        hints["episode_group_id"] = "abc";
        var claims = await adapter.FetchAsync(Episode(hints));
        Assert.Contains(claims, c => c.Key == "episode_group_id" && c.Value == "abc");
        Assert.Contains(claims, c => c.Key == BridgeIdKeys.TmdbEpisodeId && c.Value == "955");
        Assert.Contains(claims, c => c.Key == "season_number" && c.Value == "1");
        Assert.Contains(claims, c => c.Key == "episode_number" && c.Value == "2");
    }

    [Theory]
    [InlineData(429)]
    [InlineData(420)]
    [InlineData(503)]
    public async Task AProviderPauseAppliesToFollowingEpisodesWithoutAnotherRequest(int code)
    {
        var sent = 0;
        var handler = new RecordingHandler(_ =>
        {
            Interlocked.Increment(ref sent);
            var response = new HttpResponseMessage((HttpStatusCode)code);
            response.Headers.RetryAfter = new(TimeSpan.FromMinutes(4));
            return response;
        });
        var adapter = ShippedProviderHarness.Tmdb(handler);
        for (var i = 0; i < 2; i++)
        {
            var failure = await Assert.ThrowsAsync<MediaEngine.Domain.Jobs.RateLimitedDependencyException>(
                () => adapter.FetchAsync(Episode()));
            Assert.InRange(failure.RetryAfter!.Value.TotalSeconds, 230, 240);
        }
        Assert.Equal(1, sent);
    }

    [Fact]
    public async Task ProviderFailureIsNotAnEpisodeMiss()
    {
        var handler = new RecordingHandler(_ => RecordingHandler.Status(HttpStatusCode.ServiceUnavailable));
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => ShippedProviderHarness.Tmdb(handler).FetchAsync(Episode()));
    }

    [Fact]
    public async Task DoesNotSwitchAnExistingShowOrderOrGuessBetweenNamesakes()
    {
        var handler = new RecordingHandler(_ => RecordingHandler.Json("""{"results":[{"id":91,"name":"Fixture"},{"id":92,"name":"Fixture"}]}"""));
        var adapter = ShippedProviderHarness.Tmdb(handler);
        Assert.Empty(await adapter.FetchAsync(Episode(new() { ["tvdb_season_type"] = "dvd" })));
        Assert.Empty(handler.Lines);
        Assert.Empty(await adapter.FetchAsync(Episode()));
        Assert.Single(handler.Lines);
    }
}
