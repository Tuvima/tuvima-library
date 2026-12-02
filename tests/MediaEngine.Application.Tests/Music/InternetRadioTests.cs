using System.Net;
using System.Text;
using MediaEngine.Application.Music;
using MediaEngine.Domain.Models;
using MediaEngine.Storage.Music;

namespace MediaEngine.Application.Tests.Music;

/// <summary>The optional internet radio (spec music-similar-songs-and-radio D8): off until an administrator turns it on, and only then does anything contact the outside.</summary>
public sealed class InternetRadioTests
{
    private const string Directory = """
        [
          {"stationuuid":"s-1","name":" Jazz FM ","url":"http://old.example/jazz","url_resolved":"https://stream.example/jazz","homepage":"https://jazz.example","favicon":"https://jazz.example/i.png","country":"UK","tags":"jazz,smooth","codec":"MP3","bitrate":128},
          {"stationuuid":"s-2","name":"Rock Radio","url":"ftp://nope.example/rock","url_resolved":"","homepage":"","favicon":"","country":"","tags":"","codec":"","bitrate":0},
          {"stationuuid":"","name":"No id","url_resolved":"https://x.example/s"},
          {"stationuuid":"s-3","name":"Folk","url":"https://stream.example/folk","favicon":"javascript:alert(1)","bitrate":-4}
        ]
        """;

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request));
        }
    }

    private sealed class Factory(Handler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class SpyDirectory : IInternetRadioDirectory
    {
        public int Searches { get; private set; }

        public bool Fail { get; set; }

        public Task<IReadOnlyList<InternetRadioStation>> SearchAsync(InternetRadioQuery query, CancellationToken ct)
        {
            Searches++;
            return Fail
                ? throw new InternetRadioUnavailableException("down")
                : Task.FromResult<IReadOnlyList<InternetRadioStation>>([new InternetRadioStation("s-1", "Jazz FM", "https://stream.example/jazz", null, null, "UK", "jazz", "MP3", 128)]);
        }
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static RadioBrowserDirectory DirectoryOver(Handler handler, MusicWorld world) => new(new Factory(handler), world.Configuration);

    [Fact]
    public async Task TheDirectory_KeepsOnlyStationsThePlayerCanOpen_WithCleanAddresses()
    {
        using var world = new MusicWorld();
        var handler = new Handler(_ => Json(Directory));

        var stations = await DirectoryOver(handler, world).SearchAsync(new InternetRadioQuery("jazz", null, null, null), default);

        Assert.Equal(["s-1", "s-3"], stations.Select(station => station.StationUuid).ToArray());
        var jazz = stations[0];
        Assert.Equal("Jazz FM", jazz.Name);
        Assert.Equal("https://stream.example/jazz", jazz.StreamUrl);
        Assert.Equal(128, jazz.BitrateKbps);
        var folk = stations[1];
        Assert.Equal("https://stream.example/folk", folk.StreamUrl);
        Assert.Null(folk.FaviconUrl);
        Assert.Null(folk.BitrateKbps);
    }

    [Fact]
    public async Task ASearch_SendsOnlyWhatThePersonTyped_AndNothingAboutTheLibraryOrTheListener()
    {
        using var world = new MusicWorld();
        var handler = new Handler(_ => Json("[]"));

        await DirectoryOver(handler, world).SearchAsync(new InternetRadioQuery("jazz & blues", "smooth", "UK", 10), default);

        var url = Assert.Single(handler.Requests);
        Assert.Equal("de1.api.radio-browser.info", url.Host);
        Assert.Equal("/json/stations/search", url.AbsolutePath);
        Assert.Equal("limit=10&hidebroken=true&order=clickcount&reverse=true&name=jazz%20%26%20blues&tag=smooth&country=UK", url.Query.TrimStart('?'));
    }

    [Fact]
    public async Task TheNextMirror_IsTried_WhenOneIsDown_AndWhenAllAreDownTheSearchSaysSo()
    {
        using var world = new MusicWorld();
        var calls = 0;
        var handler = new Handler(_ => ++calls == 1 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : Json(Directory));
        Assert.Equal(2, (await DirectoryOver(handler, world).SearchAsync(new InternetRadioQuery(null, null, null, null), default)).Count);
        Assert.Equal(["de1.api.radio-browser.info", "nl1.api.radio-browser.info"], handler.Requests.Select(url => url.Host).ToArray());

        var allDown = new Handler(_ => new HttpResponseMessage(HttpStatusCode.BadGateway));
        await Assert.ThrowsAsync<InternetRadioUnavailableException>(
            () => DirectoryOver(allDown, world).SearchAsync(new InternetRadioQuery(null, null, null, null), default));
        Assert.Equal(3, allDown.Requests.Count);
    }

    [Fact]
    public async Task InternetRadio_IsOffByDefault_AndWhileOffNothingIsContacted_AndFavouritesCannotBeUsed()
    {
        using var world = new MusicWorld();
        var directory = new SpyDirectory();
        var service = new InternetRadioService(new InternetRadioRepository(world.Database), directory, world.Clock);
        var person = world.AddProfile();

        Assert.False(await service.IsEnabledAsync(default));
        Assert.Equal(InternetRadioOutcome.Disabled, (await service.SearchAsync(new InternetRadioQuery("jazz", null, null, null), default)).Outcome);
        Assert.Equal(InternetRadioOutcome.Disabled, (await service.ListFavouritesAsync(person, default)).Outcome);
        Assert.Equal(InternetRadioOutcome.Disabled, await service.AddFavouriteAsync(person, new InternetRadioStation("s-1", "Jazz FM", "https://s.example/j", null, null, null, null, null, null), default));
        Assert.Equal(0, directory.Searches);
    }

    [Fact]
    public async Task OnceAnAdministratorTurnsItOn_StationsCanBeSearched_AndItCanBeTurnedOffAgain()
    {
        using var world = new MusicWorld();
        var directory = new SpyDirectory();
        var service = new InternetRadioService(new InternetRadioRepository(world.Database), directory, world.Clock);

        await service.SetEnabledAsync(true, default);
        var found = await service.SearchAsync(new InternetRadioQuery("jazz", null, null, null), default);

        Assert.Equal(InternetRadioOutcome.Ok, found.Outcome);
        Assert.Equal("Jazz FM", Assert.Single(found.Stations).Name);

        await service.SetEnabledAsync(false, default);
        Assert.Equal(InternetRadioOutcome.Disabled, (await service.SearchAsync(new InternetRadioQuery("jazz", null, null, null), default)).Outcome);
        Assert.Equal(1, directory.Searches);
    }

    [Fact]
    public async Task ADirectoryThatCannotBeReached_IsReportedAsUnavailable_NotAsAnError()
    {
        using var world = new MusicWorld();
        var service = new InternetRadioService(new InternetRadioRepository(world.Database), new SpyDirectory { Fail = true }, world.Clock);
        await service.SetEnabledAsync(true, default);

        var result = await service.SearchAsync(new InternetRadioQuery(null, null, null, null), default);

        Assert.Equal(InternetRadioOutcome.Unavailable, result.Outcome);
        Assert.Empty(result.Stations);
    }

    [Fact]
    public async Task Favourites_BelongToOnePerson_AreKeptAsTheDirectoryDescribedThem_AndCanBeRemoved()
    {
        using var world = new MusicWorld();
        var service = new InternetRadioService(new InternetRadioRepository(world.Database), new SpyDirectory(), world.Clock);
        var mary = world.AddProfile("Mary");
        var tom = world.AddProfile("Tom");
        await service.SetEnabledAsync(true, default);

        Assert.Equal(InternetRadioOutcome.Ok, await service.AddFavouriteAsync(mary, new InternetRadioStation("s-1", " Jazz FM ", "https://s.example/j", "https://h.example", null, "UK", "jazz", "MP3", 128), default));
        Assert.Equal(InternetRadioOutcome.Ok, await service.AddFavouriteAsync(mary, new InternetRadioStation("s-1", "Jazz FM renamed", "https://s.example/j2", null, null, null, null, null, null), default));

        var favourite = Assert.Single((await service.ListFavouritesAsync(mary, default)).Stations);
        Assert.Equal("Jazz FM renamed", favourite.Name);
        Assert.Equal("https://s.example/j2", favourite.StreamUrl);
        Assert.Empty((await service.ListFavouritesAsync(tom, default)).Stations);

        Assert.False(await service.RemoveFavouriteAsync(tom, "s-1", default));
        Assert.True(await service.RemoveFavouriteAsync(mary, "s-1", default));
        Assert.Empty((await service.ListFavouritesAsync(mary, default)).Stations);
    }

    [Theory]
    [InlineData("", "Name", "https://s.example/x")]
    [InlineData("id", " ", "https://s.example/x")]
    [InlineData("id", "Name", "ftp://s.example/x")]
    [InlineData("id", "Name", "file:///etc/passwd")]
    [InlineData("id", "Name", "not a url")]
    public async Task AFavouriteWithoutAnIdANameOrAWebStreamAddress_IsRefused(string id, string name, string stream)
    {
        using var world = new MusicWorld();
        var service = new InternetRadioService(new InternetRadioRepository(world.Database), new SpyDirectory(), world.Clock);
        var person = world.AddProfile();
        await service.SetEnabledAsync(true, default);

        Assert.Equal(InternetRadioOutcome.Invalid, await service.AddFavouriteAsync(person, new InternetRadioStation(id, name, stream, null, null, null, null, null, null), default));
        Assert.Empty((await service.ListFavouritesAsync(person, default)).Stations);
    }

    [Fact]
    public async Task TheFavouritesListCanAlwaysBeCleared_EvenWhileInternetRadioIsOff()
    {
        using var world = new MusicWorld();
        var repository = new InternetRadioRepository(world.Database);
        var service = new InternetRadioService(repository, new SpyDirectory(), world.Clock);
        var person = world.AddProfile();
        await service.SetEnabledAsync(true, default);
        await service.AddFavouriteAsync(person, new InternetRadioStation("s-1", "Jazz FM", "https://s.example/j", null, null, null, null, null, null), default);
        await service.SetEnabledAsync(false, default);

        Assert.True(await service.RemoveFavouriteAsync(person, "s-1", default));
    }

    [Fact]
    public async Task LongStationText_IsCutToASensibleLength()
    {
        using var world = new MusicWorld();
        var service = new InternetRadioService(new InternetRadioRepository(world.Database), new SpyDirectory(), world.Clock);
        var person = world.AddProfile();
        await service.SetEnabledAsync(true, default);

        await service.AddFavouriteAsync(person, new InternetRadioStation("s-1", new string('n', 900), "https://s.example/j", null, null, null, null, null, 999999), default);

        var stored = Assert.Single((await service.ListFavouritesAsync(person, default)).Stations);
        Assert.Equal(InternetRadioService.MaxFieldLength, stored.Name.Length);
        Assert.Null(stored.BitrateKbps);
    }
}
