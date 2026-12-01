using Bunit;
using MediaEngine.Contracts.Playback;
using MediaEngine.Web.Components.Settings.PlayingNow;
using MediaEngine.Web.Components.Shared;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

/// <summary>Settings, General, Playing now: the Stop question names the film, and says "this conversion" when the row has no name.</summary>
public sealed class PlayingNowStopTitleTests : AsyncBunitContext
{
    private static PlayingNowRowDto Watched(string title, string? subtitle = null) => new()
    {
        Id = Guid.NewGuid().ToString("D"),
        Kind = PlayingNowKinds.PlaybackEncode,
        Title = title,
        Subtitle = subtitle,
        Step = PlayingNowSteps.EncodingPicture,
        IsWatched = true,
        CanStop = true,
        PersonName = "Dana",
        DeviceName = "Living room TV",
    };

    private IRenderedComponent<AppDialogHost> Arrange(PlayingNowRowDto row)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddNativeUiServices();
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
            stub.SetHandler(nameof(IEngineApiClient.GetPlayingNowAsync), _ => Task.FromResult<PlayingNowDto?>(new PlayingNowDto { Rows = [row], MaxActiveEncodes = 2 }))));
        Services.AddSingleton<PlayingNowState>();
        return Render<AppDialogHost>();
    }

    [Theory]
    [InlineData("Dune: Part One", null, "Stop Dune: Part One?")]
    [InlineData("Severance", "Severance \u00b7 S2E4", "Stop Severance \u00b7 S2E4?")]
    [InlineData("", null, "Stop this conversion?")]
    [InlineData("  ", "", "Stop this conversion?")]
    public async Task StoppingSomethingBeingWatched_AsksWithTheRowsNameOrSaysThisConversion(string title, string? subtitle, string expected)
    {
        var dialogs = Arrange(Watched(title, subtitle));
        var cut = Render<PlayingNowPage>();
        cut.WaitForElement("[data-testid='playing-now-stop']");

        await cut.ClickAsync("[data-testid='playing-now-stop']");

        dialogs.WaitForAssertion(() => Assert.Contains(expected, dialogs.Markup));
        Assert.DoesNotContain("Stop ?", dialogs.Markup);
    }

    [Fact]
    public void TheRowsName_IsTheEpisodeLineThenTheTitle_AndNullWhenBothAreBlank()
    {
        Assert.Equal("Severance \u00b7 S2E4", PlayingNowText.NameOf(Watched("Severance", "Severance \u00b7 S2E4")));
        Assert.Equal("Dune", PlayingNowText.NameOf(Watched("Dune")));
        Assert.Null(PlayingNowText.NameOf(Watched(" ", " ")));
    }
}
