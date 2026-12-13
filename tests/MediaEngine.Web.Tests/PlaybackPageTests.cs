using Bunit;
using MediaEngine.Contracts.Playback;
using MediaEngine.Contracts.Settings;
using MediaEngine.Web.Components.Settings;
using MediaEngine.Web.Components.Shared;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

namespace MediaEngine.Web.Tests;

/// <summary>Playback has two tabs, Quality and Advanced, both opened by address.</summary>
public sealed class PlaybackPageTests : AsyncBunitContext
{
    private TranscodingSettings? _saved;
    private bool _refuseSave;

    public PlaybackPageTests()
    {
        Services.AddNativeUiServices();
        JSInterop.Mode = JSRuntimeMode.Loose;
        var api = EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetTranscodingSettingsAsync),
                _ => Task.FromResult<TranscodingSettings?>(new TranscodingSettings { MaintenanceWindow = "01:30-05:45" }));
            stub.SetHandler(nameof(IEngineApiClient.SaveTranscodingSettingsAsync), args =>
            {
                if (_refuseSave)
                {
                    return Task.FromResult<TranscodingSettings?>(null);
                }

                _saved = (TranscodingSettings)args![0]!;
                return Task.FromResult<TranscodingSettings?>(_saved);
            });
            stub.SetHandler(nameof(IEngineApiClient.GetPlaybackDiagnosticsAsync),
                _ => Task.FromResult<PlaybackDiagnosticsDto?>(new PlaybackDiagnosticsDto { FFmpegAvailable = true, FFmpegVersion = "7.1" }));
            stub.SetHandler(nameof(IEngineApiClient.GetEncodeJobsAsync), _ => Task.FromResult(new List<EncodeJobDto>()));
            stub.SetHandler(nameof(IEngineApiClient.GetNetworkSettingsAsync),
                _ => Task.FromResult<MediaEngine.Contracts.Settings.NetworkSettingsDto?>(new MediaEngine.Contracts.Settings.NetworkSettingsDto()));
        });
        Services.AddSingleton(api);
    }

    [Fact]
    public void QualityOpensByAddress_WithoutTheDisabledStreamAllocationSelect()
    {
        var cut = Render<PlaybackDeliverySettingsTab>(p => p.Add(c => c.Subsection, string.Empty));

        cut.WaitForAssertion(() => Assert.Contains("shares your internet connection", cut.Markup));
        Assert.DoesNotContain("Remote stream allocation", cut.Markup);
        Assert.Equal("limits", cut.Find("[data-delivery-section]").GetAttribute("data-delivery-section"));
    }

    [Fact]
    public void AdvancedOpensByAddress_AndShowsFfmpegOnceWithALinkToTools()
    {
        var cut = Render<PlaybackDeliverySettingsTab>(p => p.Add(c => c.Subsection, "advanced"));

        cut.WaitForAssertion(() => Assert.Contains("7.1", cut.Markup));
        Assert.Equal("advanced", cut.Find("[data-delivery-section]").GetAttribute("data-delivery-section"));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(cut.Markup, "7\\.1"));
        Assert.Contains(cut.FindAll("a"), a => a.GetAttribute("href") == "/settings/system/tools");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Advanced_PreservesBothSavesAndKeepsDraftsLocal(bool hardwareFirst)
    {
        var cut = Render<PlaybackDeliverySettingsTab>(p => p.Add(c => c.Subsection, "advanced"));
        cut.WaitForElement("input[type='time']").Input("02:00");
        var hardware = cut.FindComponents<AppSelect>().Single(x => x.Instance.Label == "Hardware acceleration");
        Task ChangeHardware() => cut.InvokeAsync(() => hardware.Instance.ValueChanged.InvokeAsync("cpu"));

        if (hardwareFirst)
        {
            await ChangeHardware();
            Assert.Equal("01:30-05:45", _saved!.MaintenanceWindow);
        }

        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Save changes").Click();
        if (!hardwareFirst)
        {
            await ChangeHardware();
        }

        Assert.Equal("cpu", _saved!.HardwareAcceleration);
        Assert.Equal("02:00-05:45", _saved.MaintenanceWindow);
    }

    [Fact]
    public async Task Advanced_FailedSecondSaveKeepsTheHardwareChoiceAndRetryableDraft()
    {
        var cut = Render<PlaybackDeliverySettingsTab>(p => p.Add(c => c.Subsection, "advanced"));
        cut.WaitForElement("input[type='time']").Input("02:00");
        var hardware = cut.FindComponents<AppSelect>().Single(x => x.Instance.Label == "Hardware acceleration");
        await cut.InvokeAsync(() => hardware.Instance.ValueChanged.InvokeAsync("cpu"));
        void Save() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Save changes").Click();

        _refuseSave = true;
        Save();
        cut.WaitForElement("[data-encode-failure]");
        Assert.Equal("cpu", _saved!.HardwareAcceleration);
        Assert.Equal("01:30-05:45", _saved.MaintenanceWindow);

        _refuseSave = false;
        Save();
        Assert.Equal("cpu", _saved.HardwareAcceleration);
        Assert.Equal("02:00-05:45", _saved.MaintenanceWindow);
    }

    [Fact]
    public void MaintenanceWindowIsTwoTimePickers_ThatSaveTheSameStoredValue()
    {
        var cut = Render<EncodeSettingsTab>(p => p.Add(c => c.Section, "optimized-copies"));
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("input[type='time']").Count));

        var pickers = cut.FindAll("input[type='time']");
        Assert.Equal("01:30", pickers[0].GetAttribute("value"));
        Assert.Equal("05:45", pickers[1].GetAttribute("value"));

        pickers[0].Input("02:00");
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Save changes").Click();

        cut.WaitForAssertion(() => Assert.NotNull(_saved));
        Assert.Equal("02:00-05:45", _saved!.MaintenanceWindow);
    }

    [Theory]
    [InlineData("01:00-05:00", "01:00", "05:00")]
    [InlineData(" 22:15 - 03:30 ", "22:15", "03:30")]
    public void MaintenanceWindowSplitsAndJoinsTheStoredString(string stored, string start, string end)
    {
        Assert.Equal((start, end), EncodeSettingsTab.SplitMaintenanceWindow(stored));
        Assert.Equal($"{start}-{end}", EncodeSettingsTab.JoinMaintenanceWindow(start, end, stored));
    }

    [Fact]
    public void MaintenanceWindowKeepsTheCurrentValueWhenAPickerIsCleared() =>
        Assert.Equal("01:00-05:00", EncodeSettingsTab.JoinMaintenanceWindow("", "05:00", "01:00-05:00"));
}
