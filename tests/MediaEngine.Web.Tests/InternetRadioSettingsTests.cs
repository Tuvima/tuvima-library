using Bunit;
using MediaEngine.Contracts.Music;
using MediaEngine.Web.Components.Settings;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

/// <summary>Settings > Playback > Internet radio (spec music-similar-songs-and-radio D8): off until an administrator turns it on, with the outside contact named first.</summary>
public sealed class InternetRadioSettingsTests : AsyncBunitContext
{
    private readonly List<bool> _asked = [];
    private bool _enabled;
    private bool _engineRefuses;

    public InternetRadioSettingsTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetInternetRadioStatusAsync), _ =>
                Task.FromResult<InternetRadioStatusDto?>(new InternetRadioStatusDto { Enabled = _enabled }));
            stub.SetHandler(nameof(IEngineApiClient.SetInternetRadioEnabledAsync), args =>
            {
                _asked.Add((bool)args![0]!);
                if (_engineRefuses)
                {
                    return Task.FromResult<InternetRadioStatusDto?>(null);
                }

                _enabled = (bool)args[0]!;
                return Task.FromResult<InternetRadioStatusDto?>(new InternetRadioStatusDto { Enabled = _enabled });
            });
        }));
    }

    [Fact]
    public void BeforeItIsTurnedOn_ThePageNamesTheOutsideContact_AndTheSwitchIsOff()
    {
        var cut = Render<InternetRadioSettings>();

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[role=switch]")));
        Assert.Contains("Radio Browser", cut.Markup);
        Assert.Contains("Nothing about your music or your listening is sent", cut.Markup);
        Assert.Contains("Internet radio is off.", cut.Markup);
    }

    [Fact]
    public void TurningTheSwitchOn_AsksTheEngineAndShowsItIsOn()
    {
        var cut = Render<InternetRadioSettings>();
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[role=switch]")));

        cut.Find("[role=switch]").Change(true);

        cut.WaitForAssertion(() => Assert.Contains("Internet radio is on.", cut.Markup));
        Assert.Equal([true], _asked);
    }

    [Fact]
    public void WhenTheEngineRefuses_ThePageSaysSoAndStaysOff()
    {
        _engineRefuses = true;
        var cut = Render<InternetRadioSettings>();
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[role=switch]")));

        cut.Find("[role=switch]").Change(true);

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-internet-radio-failure]")));
        Assert.Contains("Internet radio is off.", cut.Markup);
    }
}
