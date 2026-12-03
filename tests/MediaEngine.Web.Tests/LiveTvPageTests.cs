using Bunit;
using Bunit.TestDoubles;
using MediaEngine.Contracts.LiveTv;
using MediaEngine.Web.Components.LiveTv;
using MediaEngine.Web.Components.Pages;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.LiveTv;
using MediaEngine.Web.Tests.Support;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

/// <summary>The Watch > Live TV page: nothing to show until a source exists, then Guide, Recordings and Schedule.</summary>
public sealed class LiveTvPageTests : AsyncBunitContext
{
    private static readonly Guid Source = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid ChannelOne = Guid.Parse("00000000-0000-0000-0000-0000000000c1");
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 20, 10, 0, TimeSpan.Zero);

    private readonly List<ScheduleLiveTvRecordingRequest> _booked = [];

    private void Wire(bool administrator, bool hasSources)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddSingleton(TestSessions.For(kids: false, administrator: administrator));
        Services.AddSingleton<TimeProvider>(new FixedClock(Now));
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetLiveTvStatusAsync), _ =>
                Task.FromResult(LiveTvOutcome<LiveTvStatusDto>.Ok(new LiveTvStatusDto { HasSources = hasSources, SourceCount = hasSources ? 1 : 0 })));
            stub.SetHandler(nameof(IEngineApiClient.GetLiveTvNowNextAsync), _ =>
                Task.FromResult(LiveTvOutcome<LiveTvNowNextResponse>.Ok(new LiveTvNowNextResponse
                {
                    At = Now,
                    Total = 1,
                    Items =
                    [
                        new()
                        {
                            Channel = new LiveTvChannelDto { Id = ChannelOne, SourceId = Source, Name = "Channel One", Number = "1.1" },
                            Now = new LiveTvProgramDto { Title = "The Evening News", StartsAt = Now.AddMinutes(-10), EndsAt = Now.AddMinutes(20) },
                        },
                    ],
                })));
            stub.SetHandler(nameof(IEngineApiClient.GetLiveTvRecordingSummaryAsync), _ =>
                Task.FromResult(LiveTvOutcome<LiveTvRecordingSummaryDto>.Ok(new LiveTvRecordingSummaryDto())));
        }));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public void WithNoSource_ThePageSaysLiveTvIsNotSetUp_AndAnOrdinaryPersonGetsNoSetupButton()
    {
        Wire(administrator: false, hasSources: false);

        var cut = Render<LiveTvPage>();

        cut.WaitForAssertion(() => Assert.Contains("Live TV is not set up", cut.Markup, StringComparison.Ordinal));
        Assert.Empty(cut.FindAll("[data-live-tv-add-tuner]"));
        Assert.Empty(cut.FindAll("[data-live-tv-guide]"));
    }

    [Fact]
    public void WithNoSource_AnAdministratorIsPointedToTheLiveTvSettingsPage()
    {
        Wire(administrator: true, hasSources: false);

        var cut = Render<LiveTvPage>();

        var button = cut.WaitForElement("[data-live-tv-add-tuner]");
        Assert.Equal("/settings/live-tv", button.GetAttribute("href"));
    }

    [Fact]
    public void WithASource_TheGuideShowsEachChannelWithWhatIsOnNow()
    {
        Wire(administrator: false, hasSources: true);

        var cut = Render<LiveTvPage>();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Channel One", cut.Markup, StringComparison.Ordinal);
            Assert.Contains("The Evening News", cut.Markup, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void AnUnknownTab_ShowsTheGuideAndLeavesTheAddressAlone()
    {
        Wire(administrator: false, hasSources: true);
        var navigation = Services.GetRequiredService<NavigationManager>();
        var before = navigation.Uri;

        var cut = Render<LiveTvPage>(parameters => parameters.Add(page => page.Tab, "nonsense"));

        cut.WaitForAssertion(() => Assert.Contains("The Evening News", cut.Markup, StringComparison.Ordinal));
        Assert.Equal(before, navigation.Uri);
    }

    [Fact]
    public void TheRecordWindow_StartsOneMinuteEarlyAndFiveMinutesLate_UnlessThePersonChangesIt()
    {
        Assert.Equal(1, LiveTvRecordDialog.DefaultStartEarlyMinutes);
        Assert.Equal(5, LiveTvRecordDialog.DefaultEndLateMinutes);
    }
}
