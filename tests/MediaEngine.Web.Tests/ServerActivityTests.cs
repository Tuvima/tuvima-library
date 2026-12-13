using Bunit;
using MediaEngine.Contracts.Playback;
using MediaEngine.Web.Components.Settings.PlayingNow;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

public sealed class ServerActivityTests : AsyncBunitContext
{
    private static DeliveryReportDto Example() => new()
    {
        KeepDays = 30,
        TimeZone = "America/Chicago",
        Days = [new(new(2026, 12, 12), 2, 1200, 2)],
        Sessions =
        [
            new() { Profile = "Dana", ProfileId = Guid.NewGuid(), Title = "One", ViewerSeconds = 600,
                Method = PlayingNowSteps.EncodingPicture, StartedInRange = true },
            new() { Profile = "Alex", ProfileId = Guid.NewGuid(), Title = "Two", ViewerSeconds = 600,
                Method = "unknown", StartedInRange = true },
            new() { Profile = "Alex", ProfileId = Guid.NewGuid(), Title = "Three", Outcome = "error", Method = "unknown" },
        ],
    };

    public ServerActivityTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddNativeUiServices();
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
            stub.SetHandler(nameof(IEngineApiClient.GetDeliveryReportAsync), _ => Task.FromResult<DeliveryReportDto?>(Example()))));
    }

    [Fact]
    public void Usage_DistinguishesAttemptsAndOpensADayOrMethod()
    {
        var cut = Render<DeliveryReport>(p => p.Add(c => c.Usage, true));
        cut.WaitForAssertion(() => Assert.Contains("20 min 0 sec", cut.Markup));
        Assert.Contains("Attempts without confirmed playback · 1", cut.Markup);
        Assert.Contains("America/Chicago", cut.Markup);
        var links = cut.FindAll("a").Select(a => a.GetAttribute("href")).ToList();
        Assert.Contains(links, s => s?.Contains("period=1&end=2026-12-12", StringComparison.Ordinal) == true);
        Assert.Contains(links, s => s?.Contains("method=encoding_picture", StringComparison.Ordinal) == true);
    }

    [Theory]
    [InlineData("history", false)]
    [InlineData("usage", true)]
    public void ChangingPeriod_KeepsTheSameReportAndClearsTheDeliveryFilter(string tab, bool usage)
    {
        var nav = Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>();
        var path = $"/settings/activity/{tab}";
        nav.NavigateTo($"{path}?kind=listen&period=7&method=encoding_picture");
        var cut = Render<DeliveryReport>(p => p.Add(c => c.Usage, usage));

        cut.WaitForElement(".controls select option[value='30']").ParentElement!.Change("1");
        cut.WaitForAssertion(() =>
        {
            var address = new Uri(nav.Uri);
            Assert.Equal(path, address.AbsolutePath);
            Assert.Contains("kind=listen", address.Query);
            Assert.Contains("period=1", address.Query);
            Assert.DoesNotContain("method=", address.Query);
        });
    }

    [Fact]
    public void History_SearchesTheUnderlyingSessions()
    {
        var cut = Render<DeliveryReport>();
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll("details").Count));
        cut.Find("input[type=search]").Input("Dana");
        cut.WaitForAssertion(() => Assert.Contains("One", Assert.Single(cut.FindAll("details")).TextContent));
        Assert.DoesNotContain("Alex", cut.Markup);
    }

    [Fact]
    public async Task Denial_ForgetsTheLastKnownViewerButAnOutageMarksItStale()
    {
        var attempts = 0;
        var api = EngineApiClientStub.Create(stub => stub.SetHandler(nameof(IEngineApiClient.GetPlayingNowAsync), _ =>
            ++attempts switch
            {
                1 => Task.FromResult<PlayingNowDto?>(new PlayingNowDto { Rows = [new() { Title = "One" }] }),
                2 => Task.FromResult<PlayingNowDto?>(null),
                _ => Task.FromException<PlayingNowDto?>(new HttpRequestException("Denied", null, System.Net.HttpStatusCode.Forbidden)),
            }));
        using var state = new PlayingNowState(api);
        await state.RefreshAsync();
        await state.RefreshAsync();
        Assert.True(state.IsUnreachable);
        Assert.Equal("One", Assert.Single(state.Current!.Rows).Title);
        await state.RefreshAsync();
        Assert.Null(state.Current);
        Assert.Null(state.LastUpdated);
    }
}
