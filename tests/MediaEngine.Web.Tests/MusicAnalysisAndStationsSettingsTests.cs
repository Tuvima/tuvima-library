using Bunit;
using MediaEngine.Contracts.Music;
using MediaEngine.Web.Components.Settings;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

/// <summary>The music analysis card and the internet radio station list in Settings > Playback (spec music-similar-songs-and-radio D3, D8).</summary>
public sealed class MusicAnalysisAndStationsSettingsTests : AsyncBunitContext
{
    private MusicAnalysisProgressDto? _progress = new() { TotalSongs = 12800, Analysed = 4210 };
    private int _rebuilds;
    private bool _rebuildWorks = true;
    private List<InternetRadioStationDto> _favourites = [];
    private InternetRadioStationsResponse? _search = new() { Stations = [Station("s-1", "Jazz FM")] };
    private readonly List<string> _searched = [];

    public MusicAnalysisAndStationsSettingsTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetMusicAnalysisProgressAsync), _ => Task.FromResult(_progress));
            stub.SetHandler(nameof(IEngineApiClient.RebuildMusicAnalysisAsync), _ =>
            {
                _rebuilds++;
                return Task.FromResult(_rebuildWorks);
            });
            stub.SetHandler(nameof(IEngineApiClient.GetInternetRadioFavouritesAsync), _ =>
                Task.FromResult<InternetRadioStationsResponse?>(new InternetRadioStationsResponse { Stations = _favourites }));
            stub.SetHandler(nameof(IEngineApiClient.SearchInternetRadioStationsAsync), args =>
            {
                _searched.Add((string)args![0]!);
                return Task.FromResult(_search);
            });
            stub.SetHandler(nameof(IEngineApiClient.AddInternetRadioFavouriteAsync), args =>
            {
                _favourites = [(InternetRadioStationDto)args![0]!, .. _favourites];
                return Task.FromResult(true);
            });
            stub.SetHandler(nameof(IEngineApiClient.RemoveInternetRadioFavouriteAsync), args =>
            {
                _favourites = [.. _favourites.Where(station => station.StationId != (string)args![0]!)];
                return Task.FromResult(true);
            });
        }));
    }

    [Fact]
    public void TheAnalysisCard_SaysHowFarTheAnalysisHasGot_AndThatOnlyTagsAreUsedWithoutASoundAnalyser()
    {
        var cut = Render<MusicAnalysisSettingsCard>();

        cut.WaitForAssertion(() => Assert.Equal("Analysing your music: 4,210 of 12,800", cut.Find("[data-music-analysis-progress]").TextContent.Trim()));
        Assert.NotNull(cut.Find("[data-music-analysis-tags-only]"));
    }

    [Fact]
    public void WhenEverySongIsAnalysed_TheCardSaysSo()
    {
        _progress = new MusicAnalysisProgressDto { TotalSongs = 12, Analysed = 12, IsComplete = true, SoundAnalysisAvailable = true };

        var cut = Render<MusicAnalysisSettingsCard>();

        cut.WaitForAssertion(() => Assert.Equal("All 12 songs are analysed.", cut.Find("[data-music-analysis-progress]").TextContent.Trim()));
        Assert.Empty(cut.FindAll("[data-music-analysis-tags-only]"));
    }

    [Fact]
    public async Task Rebuild_AsksTheEngineToStartOver_AndSaysSo()
    {
        var cut = Render<MusicAnalysisSettingsCard>();
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-music-analysis-rebuild]")));

        await cut.Find("[data-music-analysis-rebuild]").ClickAsync();

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-music-analysis-rebuilt]")));
        Assert.Equal(1, _rebuilds);
    }

    [Fact]
    public async Task WhenTheEngineRefusesTheRebuild_TheCardSaysSoInsteadOfStayingSilent()
    {
        _rebuildWorks = false;
        var cut = Render<MusicAnalysisSettingsCard>();
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-music-analysis-rebuild]")));

        await cut.Find("[data-music-analysis-rebuild]").ClickAsync();

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-music-analysis-failure]")));
    }

    [Fact]
    public void WhenTheAnalysisCannotBeRead_TheCardSaysSo()
    {
        _progress = null;

        var cut = Render<MusicAnalysisSettingsCard>();

        cut.WaitForAssertion(() => Assert.Contains("could not be read", cut.Markup));
    }

    [Fact]
    public async Task SearchingStations_ListsThem_AndAFavouriteCanBeAddedAndRemoved()
    {
        var cut = Render<InternetRadioStationsPanel>();
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-internet-radio-no-favourites]")));

        cut.Find("[data-internet-radio-search]").Input("jazz");
        await cut.Find("[data-internet-radio-search-button]").ClickAsync();
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-internet-radio-results]")));
        Assert.Equal(["jazz"], _searched);

        await cut.Find("[data-internet-radio-results] [data-internet-radio-favourite='s-1']").ClickAsync();
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-internet-radio-favourites] [data-internet-radio-station='s-1']")));
        Assert.Empty(cut.FindAll("[data-internet-radio-no-favourites]"));

        await cut.Find("[data-internet-radio-favourites] [data-internet-radio-unfavourite='s-1']").ClickAsync();
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-internet-radio-no-favourites]")));
    }

    [Fact]
    public void AStationOpensItsStreamInANewTab_WithoutPassingOnWhereThePersonCameFrom()
    {
        _favourites = [Station("s-9", "Late Night")];

        var cut = Render<InternetRadioStationsPanel>();

        var link = cut.WaitForElement("[data-internet-radio-open='s-9']");
        Assert.Equal("https://stream.example/s-9", link.GetAttribute("href"));
        Assert.Equal("_blank", link.GetAttribute("target"));
        Assert.Equal("noopener noreferrer", link.GetAttribute("rel"));
    }

    [Fact]
    public async Task WhenTheDirectoryCannotBeReached_ThePanelSaysSo()
    {
        _search = null;
        var cut = Render<InternetRadioStationsPanel>();
        cut.Find("[data-internet-radio-search]").Input("jazz");

        await cut.Find("[data-internet-radio-search-button]").ClickAsync();

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-internet-radio-panel-failure]")));
    }

    private static InternetRadioStationDto Station(string id, string name) => new()
    {
        StationId = id,
        Name = name,
        StreamUrl = $"https://stream.example/{id}",
        Country = "Sweden",
        BitrateKbps = 128,
    };
}
