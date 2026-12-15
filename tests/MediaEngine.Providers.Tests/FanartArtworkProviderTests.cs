using System.Text.Json.Nodes;
using MediaEngine.Domain;
using MediaEngine.Domain.Enums;
using MediaEngine.Providers.Services;

namespace MediaEngine.Providers.Tests;

public class FanartArtworkProviderTests
{
    [Fact]
    public void LookupUsesTheCorrectKindAndNeverSearchesByName()
    {
        var facts = new Dictionary<string, string> { [BridgeIdKeys.TmdbId] = "65", [BridgeIdKeys.TvdbId] = "12" };
        Assert.Equal("/movies/65", FanartArtworkProvider.LookupPath(MediaType.Movies, facts));
        Assert.Equal("/tv/12", FanartArtworkProvider.LookupPath(MediaType.TV, facts));
        Assert.Null(FanartArtworkProvider.LookupPath(MediaType.Music, facts));
        Assert.Null(FanartArtworkProvider.LookupPath(MediaType.Books, facts));
    }

    [Fact]
    public void OnlyAcceptsArtworkFromApprovedHttpsHostsWithoutCredentials()
    {
        var body = JsonNode.Parse("""
            {"moviebackground":[{"url":"https://assets.fanart.tv.fake.org/a.jpg"},
             {"url":"https://user@assets.fanart.tv/a.jpg"},{"url":"https://assets.fanart.tv/a.jpg?token=xyz"},
             {"url":"https://assets.fanart.tv/b.jpg"}],"movielogo":[{"url":"http://assets.fanart.tv/a.jpg"}]}
            """)!.AsObject();
        Assert.Equal("https://assets.fanart.tv/b.jpg", Assert.Single(FanartArtworkProvider.SelectImages(body, MediaType.Movies)).Value);
    }
}
