using System.Net;
using MediaEngine.Domain;
using MediaEngine.Domain.Enums;
using MediaEngine.Providers.Models;

namespace MediaEngine.Providers.Tests.ProviderRecording;

/// <summary>
/// A show carrying only an IMDb or TMDB ID (from an NFO file or a folder name) is looked up on
/// TheTVDB by that ID first (<c>/search/remoteid/{id}</c>); TheTVDB stays the only TV source, and
/// the name search runs when TheTVDB has no show with that ID. Answers are recorded, no network.
/// </summary>
public sealed class TvdbRemoteIdTests
{
    private const string RemoteSeriesAnswer = """{"data":[{"movie":{"id":77,"name":"Same Number Movie"}},{"series":{"id":389597,"name":"Solo Leveling"}}]}""";

    private static HttpResponseMessage Respond(RecordedRequest request, Func<string, HttpResponseMessage?> remoteAnswer)
    {
        var path = request.Uri.AbsolutePath;
        if (path.EndsWith("/login", StringComparison.Ordinal))
        {
            return RecordingHandler.Json("""{"data":{"token":"bearer-token"}}""");
        }

        if (path.Contains("/search/remoteid/", StringComparison.Ordinal))
        {
            return remoteAnswer(path[(path.LastIndexOf('/') + 1)..]) ?? RecordingHandler.Json("""{"data":[]}""");
        }

        if (path.EndsWith("/search", StringComparison.Ordinal))
        {
            return RecordingHandler.Json("""{"data":[{"tvdb_id":"389597","name":"Solo Leveling"}]}""");
        }

        if (path.Contains("/translations/eng", StringComparison.Ordinal))
        {
            return RecordingHandler.Json("""{"data":{"name":"Solo Leveling","overview":"English show overview"}}""");
        }

        if (path.EndsWith("/series/389597/extended", StringComparison.Ordinal))
        {
            return RecordingHandler.Json("""{"data":{"id":389597,"firstAired":"2024-01-07","year":"2024"}}""");
        }

        if (path.Contains("/episodes/default/eng", StringComparison.Ordinal))
        {
            return RecordingHandler.Json("""{"data":{"episodes":[{"id":111,"seasonNumber":1,"number":1,"aired":"2024-01-07"}]},"links":{"next":null}}""");
        }

        if (path.EndsWith("/episodes/111/translations/eng", StringComparison.Ordinal))
        {
            return RecordingHandler.Json("""{"data":{"name":"I'm Used to It","overview":"English episode overview"}}""");
        }

        return RecordingHandler.Status(HttpStatusCode.NotFound);
    }

    private static ProviderLookupRequest Request(Dictionary<string, string> hints) => new()
    {
        EntityId = Guid.Parse("66666666-6666-6666-6666-666666666666"),
        EntityType = EntityType.MediaAsset,
        MediaType = MediaType.TV,
        ShowName = "Solo Leveling",
        SeasonNumber = "1",
        EpisodeNumber = "1",
        Hints = hints,
    };

    private static async Task<(RecordingHandler Handler, IReadOnlyList<ProviderClaim> Claims)> FetchAsync(
        Dictionary<string, string> hints, Func<string, HttpResponseMessage?>? remoteAnswer = null)
    {
        var handler = new RecordingHandler(request => Respond(request, remoteAnswer ?? (_ => null)));
        using var rig = new ShippedProviderHarness.TvdbRig(handler);
        var claims = await rig.Provider.FetchAsync(Request(hints));
        return (handler, claims);
    }

    private static string? Claim(IReadOnlyList<ProviderClaim> claims, string key) =>
        claims.FirstOrDefault(claim => claim.Key == key)?.Value;

    [Fact]
    public async Task Fetch_WithOnlyAnImdbId_ResolvesTheShowFromItsTheTvdbEntryWithoutANameSearch()
    {
        var (handler, claims) = await FetchAsync(
            new Dictionary<string, string> { [BridgeIdKeys.ImdbId] = "tt21209876" },
            id => id == "tt21209876" ? RecordingHandler.Json(RemoteSeriesAnswer) : null);

        Assert.Contains(handler.Lines, line => line.StartsWith("GET https://api4.thetvdb.com/v4/search/remoteid/tt21209876", StringComparison.Ordinal));
        Assert.DoesNotContain(handler.Lines, line => line.Contains("/v4/search?", StringComparison.Ordinal));
        Assert.Equal("389597", Claim(claims, "tvdb_id"));
        Assert.Equal("111", Claim(claims, "tvdb_episode_id"));
    }

    [Fact]
    public async Task Fetch_WithOnlyATmdbId_ResolvesTheShowFromItsTheTvdbEntryAndIgnoresNonSeriesResults()
    {
        var (handler, claims) = await FetchAsync(
            new Dictionary<string, string> { [BridgeIdKeys.TmdbId] = "127532" },
            id => id == "127532" ? RecordingHandler.Json(RemoteSeriesAnswer) : null);

        Assert.Contains(handler.Lines, line => line.StartsWith("GET https://api4.thetvdb.com/v4/search/remoteid/127532", StringComparison.Ordinal));
        Assert.DoesNotContain(handler.Lines, line => line.Contains("/series/77/", StringComparison.Ordinal));
        Assert.DoesNotContain(handler.Lines, line => line.Contains("/v4/search?", StringComparison.Ordinal));
        Assert.Equal("389597", Claim(claims, "tvdb_id"));
    }

    [Fact]
    public async Task Fetch_WithATmdbIdTheTvdbDoesNotLinkToAShow_FallsBackToTheNameSearch()
    {
        var (handler, claims) = await FetchAsync(
            new Dictionary<string, string> { [BridgeIdKeys.TmdbId] = "999999" },
            _ => RecordingHandler.Json("""{"data":[{"movie":{"id":5,"name":"A Film"}}]}"""));

        var requested = handler.Lines.ToList();
        Assert.Contains(requested, line => line.StartsWith("GET https://api4.thetvdb.com/v4/search/remoteid/999999", StringComparison.Ordinal));
        Assert.Contains(requested, line => line.StartsWith("GET https://api4.thetvdb.com/v4/search?query=Solo%20Leveling", StringComparison.Ordinal));
        Assert.True(
            requested.FindIndex(line => line.Contains("/search/remoteid/", StringComparison.Ordinal))
            < requested.FindIndex(line => line.Contains("/v4/search?", StringComparison.Ordinal)));
        Assert.Equal("389597", Claim(claims, "tvdb_id"));
    }

    [Fact]
    public async Task Fetch_WhenTheRemoteIdLookupFails_FallsBackToTheNameSearch()
    {
        var (handler, claims) = await FetchAsync(
            new Dictionary<string, string> { [BridgeIdKeys.ImdbId] = "tt0000001" },
            _ => RecordingHandler.Status(HttpStatusCode.NotFound));

        Assert.Contains(handler.Lines, line => line.Contains("/v4/search?query=Solo%20Leveling", StringComparison.Ordinal));
        Assert.Equal("389597", Claim(claims, "tvdb_id"));
    }

    [Fact]
    public async Task Fetch_WithAnImdbIdThatLinksNoShowButATmdbIdThatDoes_UsesTheTmdbIdLookup()
    {
        var (handler, claims) = await FetchAsync(
            new Dictionary<string, string> { [BridgeIdKeys.ImdbId] = "tt0000002", [BridgeIdKeys.TmdbId] = "127532" },
            id => id == "127532" ? RecordingHandler.Json(RemoteSeriesAnswer) : null);

        Assert.Contains(handler.Lines, line => line.Contains("/search/remoteid/tt0000002", StringComparison.Ordinal));
        Assert.Contains(handler.Lines, line => line.Contains("/search/remoteid/127532", StringComparison.Ordinal));
        Assert.DoesNotContain(handler.Lines, line => line.Contains("/v4/search?", StringComparison.Ordinal));
        Assert.Equal("389597", Claim(claims, "tvdb_id"));
    }

    [Fact]
    public async Task Fetch_WithATvdbIdAndOtherIds_UsesTheTvdbIdAndAsksNoRemoteIdLookup()
    {
        var (handler, claims) = await FetchAsync(new Dictionary<string, string>
        {
            [BridgeIdKeys.TvdbId] = "389597",
            [BridgeIdKeys.ImdbId] = "tt21209876",
            [BridgeIdKeys.TmdbId] = "127532",
        });

        Assert.DoesNotContain(handler.Lines, line => line.Contains("/search/remoteid/", StringComparison.Ordinal));
        Assert.DoesNotContain(handler.Lines, line => line.Contains("/v4/search?", StringComparison.Ordinal));
        Assert.Equal("389597", Claim(claims, "tvdb_id"));
    }

    [Fact]
    public async Task Fetch_WithNoOtherIds_SearchesByNameWithoutARemoteIdLookup()
    {
        var (handler, claims) = await FetchAsync(new Dictionary<string, string>());

        Assert.DoesNotContain(handler.Lines, line => line.Contains("/search/remoteid/", StringComparison.Ordinal));
        Assert.Contains(handler.Lines, line => line.Contains("/v4/search?query=Solo%20Leveling", StringComparison.Ordinal));
        Assert.Equal("389597", Claim(claims, "tvdb_id"));
    }
}
