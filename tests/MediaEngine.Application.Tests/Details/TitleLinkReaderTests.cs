using System.Text.Json;
using MediaEngine.Application.Details.Internals;
using MediaEngine.Contracts.Details;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;

namespace MediaEngine.Application.Tests.Details;

public sealed class TitleLinkReaderTests
{
    [Fact]
    public void ScopeIdentityAndSourceSurviveDuplicateVideoUrls()
    {
        var values = new Dictionary<string, string>
        {
            ["tmdb_id"] = "12",
            ["tvdb_id"] = "75",
            ["tvdb_episode_id"] = "3",
            ["tmdb_show_links_trailer"] = Trailer("12", "tmdb", "https://www.youtube.com/watch?v=AbC"),
            ["tvdb_show_links_trailer"] = Trailer("75", "tvdb", "https://youtu.be/AbC"),
            ["tvdb_episode_links_trailer"] = Trailer("3", "tvdb", "https://video.example/episode"),
        };
        var show = Assert.Single(TitleLinkReader.Read(values, DetailEntityType.TvShow));
        Assert.Equal("TMDB, TheTVDB", show.Source);
        Assert.Equal("en", show.Language);
        Assert.Equal("https://video.example/episode", Assert.Single(TitleLinkReader.Read(values, DetailEntityType.TvEpisode)).Url);
        values["tvdb_episode_id"] = "4";
        Assert.Empty(TitleLinkReader.Read(values, DetailEntityType.TvEpisode));
        Assert.Empty(TitleLinkReader.Read(values, DetailEntityType.Movie));
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///tmp/movie")]
    [InlineData("https://user:password@example.org/")]
    public void RejectsUnusableDestinations(string url)
    {
        var values = new Dictionary<string, string> { ["tmdb_id"] = "1", ["tmdb_movie_links_trailer"] = Trailer("1", "tmdb", url) };
        Assert.Empty(TitleLinkReader.Read(values, DetailEntityType.Movie));
    }

    [Fact]
    public void ServerLanguageSelectsOnlyMatchingTrailers()
    {
        var values = new Dictionary<string, string>
        {
            ["tvdb_id"] = "75",
            ["tvdb_show_links_trailer"] = JsonSerializer.Serialize(new ProviderTitleLinks("75", "tvdb", [
                new("trailer", "https://youtu.be/de", "Trailer", "deu"),
                new("trailer", "https://youtu.be/en", "Trailer", "eng"),
                new("trailer", "https://youtu.be/unknown", "Trailer", null)]), MediaEngineJson.Web),
        };
        Assert.Equal("https://youtu.be/en", Assert.Single(TitleLinkReader.Read(values, DetailEntityType.TvShow, "en-US")).Url);
        Assert.Empty(TitleLinkReader.Read(values, DetailEntityType.TvShow, "fr"));
    }

    private static string Trailer(string id, string source, string url) =>
        JsonSerializer.Serialize(new ProviderTitleLinks(id, source, [new("trailer", url, "Trailer", "en")]), MediaEngineJson.Web);
}
