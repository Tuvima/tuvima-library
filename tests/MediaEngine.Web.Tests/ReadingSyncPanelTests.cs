using Bunit;
using MediaEngine.Contracts.Ai;
using MediaEngine.Contracts.Playback;
using MediaEngine.Web.Components.Settings;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Playback;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;

namespace MediaEngine.Web.Tests;

public sealed class ReadingSyncPanelTests : AsyncBunitContext
{
    [Theory]
    [InlineData(8000, 1, 200, 50000)]
    [InlineData(15000, 1, 200, 57000)]
    [InlineData(15000, 1.5, 200, 64500)]
    [InlineData(15000, 0.5, 200, 50000)]
    [InlineData(30000, 2, 200, 80000)]
    [InlineData(30000, 1, 62, 54000)]
    [InlineData(30000, 1, 53, 50000)]
    [InlineData(30000, double.NaN, 200, 50000)]
    [InlineData(30000, 1, double.PositiveInfinity, 50000)]
    public void PredictionKeepsSentenceContextAndStaysInsideTheRecording(int lead, double rate, double duration, long expected)
    {
        Assert.Equal(expected, ReadingSyncTransfer.PredictionPosition(50000, duration, rate, lead));
    }

    private sealed class PredictionHandler(string? header) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage { Content = new StringContent("true") };
            if (header != null)
            {
                response.Headers.Add(ReadingSyncHint.LeadHeader, header);
            }
            return Task.FromResult(response);
        }
    }

    [Theory]
    [InlineData(null, 8000)]
    [InlineData("invalid", 8000)]
    [InlineData("32000", 8000)]
    [InlineData("15000", 15000)]
    public async Task LeadIsOptionalAndOnlyAppliesToAudio(string? header, int expected)
    {
        using var http = new HttpClient(new PredictionHandler(header)) { BaseAddress = new Uri("http://localhost") };
        using var api = new EngineApiClient(http, NullLogger<EngineApiClient>.Instance);
        Assert.True(await api.PredictReadingSyncAsync(Guid.NewGuid(), new(Guid.NewGuid(), null, 3, 4)));
        Assert.Equal(8000, api.ReadingSyncLeadMs);
        Assert.True(await api.PredictReadingSyncAsync(Guid.NewGuid(), new(Guid.NewGuid(), 50000, null, null)));
        Assert.Equal(expected, api.ReadingSyncLeadMs);
    }

    private readonly List<string> _changes = [];
    private ReadingSyncStatus _status = new(true, true, false, true, "01:00-05:00", "scheduled", 36, 0, 336, 325, 305, 0, false);

    public ReadingSyncPanelTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddLocalization();
        Services.AddNativeUiServices();
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetReadingSyncStatusAsync), _ => Task.FromResult(_status));
            stub.SetHandler(nameof(IEngineApiClient.ChangeReadingSyncAsync), args =>
            {
                var action = ((ReadingSyncChange)args![0]!).Action;
                _changes.Add(action);
                _status = action switch
                {
                    "pause" => _status with { Paused = true, State = "paused" },
                    "clear" => _status with { Total = 0, Checked = 0, Matched = 0, Unprepared = 36 },
                    "resume" => _status with { Paused = false, State = "preparing" },
                    _ => _status
                };
                return Task.FromResult(_status);
            });
        }));
    }

    [Fact]
    public void ClearRequiresPauseAndSeparateConfirmation()
    {
        var cut = Render<ReadingSyncPanel>();
        void Click(string label) => cut.FindAll("button").Single(b => b.TextContent.Trim() == label).Click();

        Assert.Contains("01:00-05:00", cut.Markup);
        Assert.Contains("325 of 336", cut.Markup);
        Assert.DoesNotContain("Clear sync cache", cut.Markup);
        Click("Pause sync");
        Click("Clear sync cache");
        Assert.Contains("Everyone loses", cut.Markup);
        Click("Cancel");
        Assert.Equal(["pause"], _changes);
        Click("Clear sync cache");
        Click("Clear sync cache");
        Assert.DoesNotContain("Clear sync cache", cut.Markup);
        Click("Resume sync");
        Assert.Equal(["pause", "clear", "resume"], _changes);
    }

    [Fact]
    public void ActivityShowsProgressWithoutSpeechOrCacheControls()
    {
        _status = _status with { State = "checking", Running = true };
        var cut = Render<ReadingSyncPanel>(p => p.Add(x => x.SummaryOnly, true));
        Assert.Contains("Checking a passage", cut.Markup);
        Assert.Contains("Manage sync", cut.Markup);
        Assert.Empty(cut.FindAll("input"));
        Assert.Empty(_changes);
    }

    [Fact]
    public void PredictionCanBeDisabledWithoutChangingSpeechOrSchedule()
    {
        _status = _status with { PredictionEnabled = true };
        var cut = Render<ReadingSyncPanel>();
        Assert.Contains("Prepare matches as you read or listen", cut.Markup);
        cut.FindAll("input")[1].Change(false);
        Assert.Equal(["manual"], _changes);
    }

    [Fact]
    public void SpeechRequiresThePackAndSchedulingIsSeparate()
    {
        _status = _status with { State = "off", AudioPackEnabled = false, SpeechEnabled = false };
        var cut = Render<ReadingSyncPanel>();
        var switches = cut.FindAll("input");
        Assert.True(switches[0].HasAttribute("disabled"));
        Assert.True(switches[1].HasAttribute("disabled"));
        switches[2].Change(false);
        Assert.Equal(["automatic"], _changes);
    }
}
