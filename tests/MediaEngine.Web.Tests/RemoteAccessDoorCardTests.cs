using Bunit;
using MediaEngine.Contracts.Settings;
using MediaEngine.Web.Components.Settings;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Settings;
using MediaEngine.Web.Services.Theming;
using MediaEngine.Web.Tests.Support;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

/// <summary>"Open the door" on Settings &gt; Network &gt; Remote access (spec built-in-https-and-router-door, WP3): every row of section 4.</summary>
public sealed class RemoteAccessDoorCardTests : AsyncBunitContext
{
    private RouterDoorStatusDto? _status = Status(RouterDoorSituations.Closed);
    private readonly List<string> _calls = [];
    private RouterDoorStatusDto? _openAnswer;

    public RemoteAccessDoorCardTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddLocalization();
    }

    private IRenderedComponent<RemoteAccessDoorCard> RenderCard()
    {
        Services.AddSingleton(Api());
        return Render<RemoteAccessDoorCard>(parameters => parameters.Add(p => p.PollInterval, TimeSpan.Zero));
    }

    private IEngineApiClient Api() => EngineApiClientStub.Create(stub =>
    {
        stub.SetHandler(nameof(IEngineApiClient.GetRouterDoorAsync), _ => Task.FromResult(_status));
        stub.SetHandler(nameof(IEngineApiClient.OpenRouterDoorAsync), _ =>
        {
            _calls.Add("open");
            return Task.FromResult(_openAnswer);
        });
        stub.SetHandler(nameof(IEngineApiClient.CheckRouterDoorAsync), _ =>
        {
            _calls.Add("check");
            return Task.FromResult(_openAnswer);
        });
        stub.SetHandler(nameof(IEngineApiClient.MoveRouterDoorPortAsync), args =>
        {
            _calls.Add($"port:{args![0]}");
            return Task.FromResult(_openAnswer);
        });
    });

    [Fact]
    public void OpeningWithoutASecuredAdministrator_ShowsTheRemedyAndNoPortActions()
    {
        _openAnswer = Status(RouterDoorSituations.AdministratorNeedsPassword);
        _openAnswer.Summary = "Add a password or passkey to a server administrator’s sign-in before opening the router port.";
        var cut = RenderCard();
        cut.Find("[data-door-action='open']").Click();
        cut.WaitForAssertion(() => Assert.Equal(_openAnswer.Summary, cut.Find("[data-door-account]").TextContent));
        Assert.Empty(cut.FindAll("[data-door-action]"));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("desktop", "desktop")]
    [InlineData("phone", "phone")]
    public async Task TheStartPage_OffersTheDoorCard_OnDesktopAndOnAPhone(string? deviceClass, string? formFactor)
    {
        var api = Api();
        Services.AddSingleton(api);
        Services.AddScoped<RemoteAccessFlowState>();
        Services.AddSingleton<IFriendInviteService>(new FriendInviteServiceSpy());
        if (deviceClass is not null)
        {
            var device = new DeviceContextService(api);
            await device.InitialiseAsync(new DeviceContextSnapshot(deviceClass, formFactor ?? deviceClass, true));
            Services.AddSingleton(device);
        }

        var cut = Render<RemoteAccessSettingsPanel>(parameters => parameters
            .Add(p => p.Settings, new NetworkSettingsDto()));

        var card = cut.Find("[data-remote-card='door']");
        Assert.Contains("Open the door", card.TextContent, StringComparison.Ordinal);
        Assert.Equal("Open the door", cut.Find("[data-door-action='open']").TextContent.Trim());
        Assert.Contains("unlisted, not secret", cut.Find("[data-door-unlisted]").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void WhenTheEngineCannotBeAsked_NoDoorCardIsDrawn()
    {
        _status = null;

        var cut = RenderCard();

        Assert.Empty(cut.FindAll("[data-remote-card='door']"));
    }

    [Fact]
    public void Normal_PressingOpenTheDoor_ShowsTheTickingStepsFromTheEngine()
    {
        _openAnswer = Status(RouterDoorSituations.RouterOpened, 29443, "Library opened port 29443 on your router. Restart Library to start the secure connection.",
            ("router-answered", "done"), ("port-opened", "done"), ("secure-connection", "waiting"));
        var cut = RenderCard();

        cut.Find("[data-door-action='open']").Click();

        Assert.Equal(["open"], _calls);
        Assert.Contains("Library opened port 29443 on your router", cut.Find("[data-door-summary]").TextContent, StringComparison.Ordinal);
        Assert.Equal("working", cut.Find("[data-remote-row='router-answered']").GetAttribute("data-remote-status"));
        Assert.Equal("working", cut.Find("[data-remote-row='port-opened']").GetAttribute("data-remote-status"));
        Assert.Equal("pending", cut.Find("[data-remote-row='secure-connection']").GetAttribute("data-remote-status"));
        Assert.Contains("Secure connection ready", cut.Find("[data-remote-row='secure-connection']").TextContent, StringComparison.Ordinal);
        Assert.NotEmpty(cut.FindAll("[data-door-action='check-again']"));
        Assert.Empty(cut.FindAll("[data-door-action='open']"));
    }

    [Fact]
    public void TheRouterRefuses_ShowsByHandStepsWithTheAddressAndPortReadyToCopy_AndCheckAgain()
    {
        _status = Status(RouterDoorSituations.ManualNeeded, 29443, "Your router would not open the door by itself.",
            ("router-answered", "done"), ("port-opened", "failed"), ("secure-connection", "waiting"));
        _status.Manual = new RouterDoorManualStepsDto { ComputerAddress = "192.168.1.20", Port = 29443, RouterAddress = "192.168.1.1" };
        _openAnswer = _status;

        var cut = RenderCard();

        var manual = cut.Find("[data-door-manual]");
        Assert.Contains("192.168.1.1", manual.TextContent, StringComparison.Ordinal);
        Assert.Contains("Forward port 29443 (TCP) to this computer", manual.TextContent, StringComparison.Ordinal);
        Assert.Contains("Send it to 192.168.1.20 on port 29443", manual.TextContent, StringComparison.Ordinal);
        Assert.Contains("On your router", manual.TextContent, StringComparison.Ordinal);
        Assert.NotEmpty(cut.FindAll("[data-door-action='copy-address']"));
        Assert.Equal("broken", cut.Find("[data-remote-row='port-opened']").GetAttribute("data-remote-status"));
        cut.Find("[data-door-action='check-again']").Click();
        Assert.Equal(["check"], _calls);
    }

    [Fact]
    public void ASharedAddress_WarnsFirst_AndOffersNoButton()
    {
        _status = Status(RouterDoorSituations.SharedAddress);
        _status.SharedAddress = true;

        var cut = RenderCard();

        Assert.Contains("shares one address between many homes", cut.Find("[data-door-warning]").TextContent, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("[data-door-action='open']"));
        Assert.Empty(cut.FindAll("[data-remote-row]"));
    }

    [Fact]
    public void NoCertificateYet_SaysItIsWaitingForTheTuvimaAddressAndCertificate()
    {
        _status = Status(RouterDoorSituations.WaitingForCertificate, 29443, "Library opened port 29443 on your router. Waiting for your secure address and certificate.",
            ("router-answered", "done"), ("port-opened", "done"), ("secure-connection", "waiting"));

        var cut = RenderCard();

        Assert.Contains("Waiting for your secure address and certificate", cut.Find("[data-door-summary]").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void BeforeTheAwayConnectionShips_TheCardSaysTheSecureConnectionIsNotAvailableYet()
    {
        _status = Status(RouterDoorSituations.SecureUnavailable);

        var cut = RenderCard();

        Assert.Contains("not available yet", cut.Find("[data-door-unavailable]").TextContent, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("[data-door-action='open']"));
    }

    [Fact]
    public void ThePortIsInUse_SaysSo_AndOffersTheNextFreePort()
    {
        _status = Status(RouterDoorSituations.PortInUse, 29443, "Another program on this computer is already using port 29443.");
        _status.NextFreePort = 29444;
        _openAnswer = Status(RouterDoorSituations.RouterOpened, 29444, "Library opened port 29444 on your router.",
            ("router-answered", "done"), ("port-opened", "done"), ("secure-connection", "waiting"));

        var cut = RenderCard();

        Assert.Contains("already using port 29443", cut.Find("[data-door-port-in-use]").TextContent, StringComparison.Ordinal);
        Assert.Equal("Use port 29444", cut.Find("[data-door-action='use-port']").TextContent.Trim());
        cut.Find("[data-door-action='use-port']").Click();
        Assert.Equal(["port:29444"], _calls);
        Assert.Equal("29444", cut.Find("[data-door-port]").GetAttribute("data-door-port"));
    }

    [Fact]
    public void ARunningSecureConnection_TicksAllThreeSteps()
    {
        _status = Status(RouterDoorSituations.SecureReady, 29443, "Library opened port 29443 on your router. The secure connection is ready.",
            ("router-answered", "done"), ("port-opened", "done"), ("secure-connection", "done"));

        var cut = RenderCard();

        Assert.All(new[] { "router-answered", "port-opened", "secure-connection" },
            key => Assert.Equal("working", cut.Find($"[data-remote-row='{key}']").GetAttribute("data-remote-status")));
    }

    [Fact]
    public void ACertificateThatRunsOutSoon_ShowsAnAmberLine()
    {
        _status = Status(RouterDoorSituations.SecureReady, 29443, "ready", ("router-answered", "done"), ("port-opened", "done"), ("secure-connection", "done"));
        _status.CertificateExpiresSoon = true;
        _status.CertificateExpiresAt = new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);

        var cut = RenderCard();

        Assert.Contains("runs out on", cut.Find("[data-door-expiring]").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void WhenTheEngineCannotBeReached_ThePressedButtonSaysSoInPlainWords()
    {
        _openAnswer = null;
        var cut = RenderCard();

        cut.Find("[data-door-action='open']").Click();

        Assert.Contains("could not reach the Engine", cut.Find("[data-door-failure]").TextContent, StringComparison.Ordinal);
    }

    private static RouterDoorStatusDto Status(string situation, int port = 29443, string summary = "", params (string Key, string Status)[] steps) => new()
    {
        Situation = situation,
        Port = port,
        Summary = summary,
        SecureConnectionAvailable = situation != RouterDoorSituations.SecureUnavailable,
        Steps = [.. steps.Select(step => new RouterDoorStepDto { Key = step.Key, Status = step.Status })],
    };
}
