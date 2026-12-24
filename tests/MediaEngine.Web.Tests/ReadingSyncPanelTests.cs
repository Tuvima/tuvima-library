using Bunit;
using MediaEngine.Contracts.Ai;
using MediaEngine.Web.Components.Settings;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

namespace MediaEngine.Web.Tests;

public sealed class ReadingSyncPanelTests : AsyncBunitContext
{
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
