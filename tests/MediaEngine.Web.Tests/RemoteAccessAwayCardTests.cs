using System.Net;
using Bunit;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Settings;
using MediaEngine.Web.Components.Settings;
using MediaEngine.Web.Endpoints;
using MediaEngine.Web.Services.Configuration;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Tests.Support;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

/// <summary>The away connection by Tuvima address on the door card (spec away-connection-port-first Version 2, WP4 to WP6) and the outside traffic rules (WP5).</summary>
public sealed class RemoteAccessAwayCardTests : AsyncBunitContext
{
    private AwayConnectionStatusDto? _read = new() { Situation = AwayConnectionSituations.Reachable };
    private AwayConnectionStatusDto? _check;
    private readonly List<string> _calls = [];

    public RemoteAccessAwayCardTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddLocalization();
    }

    private IRenderedComponent<RemoteAccessAwayCard> RenderCard()
    {
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetAwayConnectionAsync), _ =>
            {
                _calls.Add("read");
                return Task.FromResult(_read);
            });
            stub.SetHandler(nameof(IEngineApiClient.CheckAwayConnectionAsync), _ =>
            {
                _calls.Add("check");
                return Task.FromResult(_check);
            });
        }));
        return Render<RemoteAccessAwayCard>();
    }

    [Fact]
    public void Reachable_ShowsTheAddressWithCopyAndQr_AndTheCertificateLine()
    {
        _read = new AwayConnectionStatusDto
        {
            Situation = AwayConnectionSituations.Reachable,
            PublicUrl = "https://abc.library.tuvima.app:29443",
            CertificateState = AwayCertificateStates.Ready,
            PlainAddressAllowed = true,
        };

        var cut = RenderCard();

        Assert.Contains("Reachable from anywhere", cut.Find("[data-remote-row='away-check']").TextContent, StringComparison.Ordinal);
        Assert.Equal("https://abc.library.tuvima.app:29443", cut.Find("[data-away-address]").TextContent);
        Assert.NotEmpty(cut.FindAll("[data-away-qr]"));
        Assert.NotEmpty(cut.FindAll("[data-away-action='copy-address']"));
        Assert.Contains("Secure connection ready", cut.Find("[data-away-certificate]").TextContent, StringComparison.Ordinal);
        Assert.Equal(["read"], _calls);
    }

    [Fact]
    public void NotReachable_RunsTheOutsideCheckOnce_AndShowsOneReasonAndOneNextStep_WithCheckAgain()
    {
        _read = new AwayConnectionStatusDto { Situation = AwayConnectionSituations.NotReachable };
        _check = new AwayConnectionStatusDto
        {
            Situation = AwayConnectionSituations.NotReachable,
            Reason = AwayConnectionReasons.PortClosed,
            NextStep = "Forward port 29443 on your router to this computer, then press Check again.",
        };

        var cut = RenderCard();

        Assert.Equal(["read", "check"], _calls);
        Assert.Equal("broken", cut.Find("[data-remote-row='away-check']").GetAttribute("data-remote-status"));
        Assert.Contains("Forward port 29443", cut.Find("[data-remote-row='away-check']").TextContent, StringComparison.Ordinal);
        cut.Find("[data-away-action='check-again']").Click();
        Assert.Equal(["read", "check", "check"], _calls);
    }

    [Fact]
    public void NotLinked_SaysToLinkFirst_WithAButtonToSecurity()
    {
        _read = new AwayConnectionStatusDto { Situation = AwayConnectionSituations.NotLinked };

        var cut = RenderCard();

        Assert.Contains("Link your Tuvima ID first", cut.Find("[data-away-note]").TextContent, StringComparison.Ordinal);
        Assert.NotEmpty(cut.FindAll("[data-away-action='link']"));
        Assert.Empty(cut.FindAll("[data-away-action='check-again']"));
    }

    [Fact]
    public void TuvimaOffline_SaysHomeUseIsUnaffected()
    {
        _read = new AwayConnectionStatusDto { Situation = AwayConnectionSituations.TuvimaOffline };

        var cut = RenderCard();

        Assert.Contains("Home use is unaffected", cut.Find("[data-away-note]").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void CertificateExpired_SaysNotReachableBecauseTheCertificateExpired()
    {
        _read = new AwayConnectionStatusDto { Situation = AwayConnectionSituations.NotReachable, CertificateState = AwayCertificateStates.Expired };
        _check = _read;

        var cut = RenderCard();

        Assert.Contains("certificate expired", cut.Find("[data-away-certificate]").TextContent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("word-1_ok.2", true)]
    [InlineData("", false)]
    [InlineData("../secret", false)]
    [InlineData("a b", false)]
    public void TheProbeAddress_PassesOnlyShortPlainWordsToTheEngine(string token, bool expected) =>
        Assert.Equal(expected, ClientApiEdgeEndpoints.IsProbeToken(token));

    [Fact]
    public void TheProbeAddress_IsADoorPath_SoTheSignInPageDoesNotAnswerIt() =>
        Assert.True(DoorStatusCodePagesExtensions.IsDoorPath("/.well-known/tuvima-probe/abc"));

    [Fact]
    public void ARouterThatLoopsOutsideRequestsBackToTheHome_StillCountsAsOutside_OnTheSecurePort()
    {
        var classifier = new IngressClassifier(proxyPort: null, trustedLocalNetworks: null, outsidePort: 29443);
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("192.168.1.50");
        context.Connection.LocalPort = 29443;

        Assert.Equal(IngressKind.Remote, classifier.Classify(context));
        Assert.Equal(ClientIngressValues.Outside, classifier.ToWirePlace(context));
    }
}
