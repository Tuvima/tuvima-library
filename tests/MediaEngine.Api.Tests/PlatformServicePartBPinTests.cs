using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using MediaEngine.Api.Services.Networking;
using MediaEngine.Api.Services.Settings;
using MediaEngine.Api.Services.WatchTogether;
using MediaEngine.Application.EngineLogs;
using MediaEngine.Application.Networking;
using MediaEngine.Application.Settings;
using MediaEngine.Application.WatchTogether;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Pins the settings, networking, Engine log and Watch Together files that no test named before they moved into the Application
/// module (health pass WP28 part B, D8). Written and run against the unmoved code first.
/// </summary>
public sealed class PlatformServicePartBPinTests
{
    // ── Settings: the refusals a settings service can return ────────────────────────────────────────

    [Fact]
    public void ASettingsRefusal_CarriesItsKindAndItsPlainReason()
    {
        Assert.Equal(new SettingsFailure(SettingsOutcomeKind.BadRequest, "bad"), SettingsOutcome.BadRequest("bad"));
        Assert.Equal(new SettingsFailure(SettingsOutcomeKind.NotFound, "gone"), SettingsOutcome.NotFound("gone"));
        Assert.Equal(new SettingsFailure(SettingsOutcomeKind.Conflict, "clash"), SettingsOutcome.Conflict("clash"));
        Assert.Equal(new SettingsFailure(SettingsOutcomeKind.Forbidden, "no"), SettingsOutcome.Forbidden("no"));
        Assert.Equal(new SettingsFailure(SettingsOutcomeKind.SecureAccountFirst, null), SettingsOutcome.SecureAccountFirst());
    }

    [Fact]
    public void ASettingsAnswer_IsOkWithItsValueWhenItIsAValue_AndTheRefusalWhenItIsARefusal()
    {
        SettingsOutcome<string> ok = "saved";
        SettingsOutcome<string> refused = SettingsOutcome.NotFound("not there");

        Assert.Equal(SettingsOutcomeKind.Ok, ok.Kind);
        Assert.Equal("saved", ok.Value);
        Assert.Null(ok.Detail);
        Assert.Equal(SettingsOutcomeKind.NotFound, refused.Kind);
        Assert.Null(refused.Value);
        Assert.Equal("not there", refused.Detail);
    }

    // ── Watch Together: the answer shape ────────────────────────────────────────────────────────────

    [Fact]
    public void AWatchTogetherCall_IsOkOnlyWithoutAFailure_AndAFailureCarriesItsStatus()
    {
        var ok = WatchTogetherCall<int>.Ok(7);
        var failure = new WatchTogetherFailure("not_member", "You are not in that session.", 403);
        var failed = WatchTogetherCall<int>.Fail(failure);

        Assert.True(ok.IsOk);
        Assert.Equal(7, ok.Value);
        Assert.False(failed.IsOk);
        Assert.Equal(403, failed.Failure!.Status);
        Assert.Equal("not_member", failed.Failure.Code);
    }

    [Fact]
    public async Task TheWatchTogetherSweep_LetsGoOfAQuietRoom_OnItsOwn_AndStopsWhenTheHostStops()
    {
        var clock = new WatchTogetherClock(new DateTimeOffset(2026, 12, 1, 20, 0, 0, TimeSpan.Zero));
        var publisher = new SpyWatchTogetherPublisher();
        var sessions = new WatchTogetherSessionService(publisher, clock, MediaEngine.Application.WatchTogether.NullWatchTogetherAnnouncer.Instance);
        sessions.Create(WatchTogetherPeople.Person("Host"), Guid.NewGuid(), hostOnlyControl: false);
        Assert.Equal(1, sessions.ActiveSessionCount);
        clock.Advance(WatchTogetherSyncRules.StaleAfter + TimeSpan.FromSeconds(1));
        var worker = new WatchTogetherSweepWorker(sessions, NullLogger<WatchTogetherSweepWorker>.Instance);

        await worker.StartAsync(CancellationToken.None);
        var waited = Stopwatch.StartNew();
        while (sessions.ActiveSessionCount > 0 && waited.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(50);
        }

        await worker.StopAsync(CancellationToken.None);
        Assert.Equal(0, sessions.ActiveSessionCount);
    }

    // ── Engine logs ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheWriteQueueSummaryService_StartsAndStopsCleanly_AndNeverStopsTheHost()
    {
        var service = new WriteQueueSummaryService(NullLoggerFactory.Instance);

        await service.StartAsync(CancellationToken.None);
        await service.StopAsync(CancellationToken.None);
    }

    // ── Networking ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheUsableAddresses_NeverIncludeALoopbackOrLinkLocalAddress_AndAnswerNoIpv6WhenNotAskedFor()
    {
        var withoutIpv6 = new NetworkEnvironmentService().GetUsableAddresses(includeIpv6: false);
        var withIpv6 = new NetworkEnvironmentService().GetUsableAddresses(includeIpv6: true);

        Assert.All(withoutIpv6, address => Assert.Equal("ipv4", address.AddressFamily));
        Assert.All(withIpv6.Concat(withoutIpv6), address =>
        {
            var parsed = IPAddress.Parse(address.Address);
            Assert.False(IPAddress.IsLoopback(parsed));
            Assert.False(parsed.IsIPv6LinkLocal);
            Assert.False(parsed.Equals(IPAddress.Any));
        });
        var families = withIpv6.Select(address => address.AddressFamily).ToList();
        Assert.Equal(families.OrderBy(family => family == "ipv4" ? 0 : 1).ToList(), families);
    }

    [Fact]
    public void TheGateways_AreOnlyIpv4_AndAreNeverTheEmptyAddress()
    {
        var gateways = new GatewayDiscoveryService().GetIpv4Gateways();

        Assert.All(gateways, gateway =>
        {
            Assert.Equal(AddressFamily.InterNetwork, gateway.GatewayAddress.AddressFamily);
            Assert.NotEqual(IPAddress.Any, gateway.GatewayAddress);
            Assert.False(IPAddress.IsLoopback(gateway.InternalAddress));
            Assert.False(string.IsNullOrWhiteSpace(gateway.InterfaceName));
        });
    }

    [Fact]
    public async Task ACommand_ThatRuns_AnswersItsExitCodeAndWhatItPrinted()
    {
        var runner = new SystemCommandRunner();

        var result = await runner.RunAsync(Shell, ShellArguments("echo pinned-output"), TimeSpan.FromSeconds(20), CancellationToken.None);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("pinned-output", result.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACommand_ThatFails_AnswersItsExitCode()
    {
        var runner = new SystemCommandRunner();

        var result = await runner.RunAsync(Shell, ShellArguments("exit 3"), TimeSpan.FromSeconds(20), CancellationToken.None);

        Assert.Equal(3, result.ExitCode);
    }

    [Fact]
    public async Task ACommand_ThatDoesNotExist_IsAFileNotFound_NamingIt()
    {
        var runner = new SystemCommandRunner();

        var thrown = await Assert.ThrowsAsync<FileNotFoundException>(() =>
            runner.RunAsync("tuvima-no-such-command-for-the-pin", [], TimeSpan.FromSeconds(5), CancellationToken.None));

        Assert.Contains("tuvima-no-such-command-for-the-pin", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACheckOfAnAddress_ThatAcceptsTheConnectionButNoSecureHandshake_IsResolvedAndNotReachableSecurely()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var accepting = Task.Run(async () =>
        {
            using var accepted = await listener.AcceptTcpClientAsync();
        });
        var probe = new RemoteAddressProbe(NullLogger<RemoteAddressProbe>.Instance);

        var result = await probe.ProbeAsync(new Uri($"https://127.0.0.1:{port}/"), CancellationToken.None);
        await accepting;

        Assert.True(result.NameResolves);
        Assert.Contains("127.0.0.1", result.Addresses);
        Assert.False(result.Reachable);
        Assert.Null(result.CertificateTrusted);
        Assert.Null(result.CertificateExpiresAt);
    }

    private static string Shell => OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh";

    private static string[] ShellArguments(string command) => OperatingSystem.IsWindows() ? ["/c", command] : ["-c", command];
}
