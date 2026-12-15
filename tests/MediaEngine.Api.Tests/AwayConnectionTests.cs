using MediaEngine.Api.Security;
using MediaEngine.Application.Networking;
using MediaEngine.Application.TuvimaId;
using MediaEngine.Contracts.Settings;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Services.ServerCertificates;
using MediaEngine.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

/// <summary>The away connection by Tuvima address (spec away-connection-port-first Version 2): the address, the ordered certificate, the outside check and its plain answers, all against a fake Tuvima ID.</summary>
public sealed class AwayConnectionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima-away-{Guid.NewGuid():N}");

    [Fact]
    public async Task Certificate_IsOrderedFromTuvima_InstalledAndRenewedEarly()
    {
        var tuvima = new FakeTuvima();
        var time = TimeProvider.System;
        var store = new ServerCertificateStore(Path.Combine(_root, "keys", "cert"));
        using var authority = new StandInCertificateSource(time, TimeSpan.FromDays(30));
        tuvima.CertificateAnswer = async request => Ready(await authority.OrderAsync("abc.library.tuvima.app", System.Text.Json.JsonDocument.Parse(request).RootElement.GetProperty("csr").GetString()!, default));
        var source = new TuvimaCertificateSource(tuvima, new TuvimaAddressService(tuvima), Enabled());
        var service = new ServerCertificateService(store, source, time);

        var first = await service.EnsureAsync("abc.library.tuvima.app", default);

        Assert.Null(first.Failure);
        Assert.Equal(ServerCertificateState.Ready, first.Status.State);
        Assert.Equal("POST me/certificate", tuvima.Calls[0].Split('|')[0]);
        Assert.Contains("BEGIN CERTIFICATE REQUEST", tuvima.Calls[0], StringComparison.Ordinal);

        // Nothing is ordered again while the certificate has most of its life left.
        var again = await service.EnsureAsync("abc.library.tuvima.app", default);
        Assert.Null(again.Failure);
        Assert.Single(tuvima.Calls);
    }

    [Fact]
    public async Task Certificate_WhenTuvimaFailsTheOrder_GivesAPlainReason_AndKeepsWhatIsInstalled()
    {
        var tuvima = new FakeTuvima { CertificateAnswer = _ => Task.FromResult(new TuvimaIdCallResult(TuvimaIdCallOutcome.Completed, 200, "{\"status\":\"failed\",\"reason\":\"The address check did not pass.\"}")) };
        var source = new TuvimaCertificateSource(tuvima, new TuvimaAddressService(tuvima), Enabled());
        var service = new ServerCertificateService(new ServerCertificateStore(Path.Combine(_root, "keys", "cert")), source, TimeProvider.System);

        var outcome = await service.EnsureAsync("abc.library.tuvima.app", default);

        Assert.Equal("The address check did not pass.", outcome.Failure);
        Assert.NotEqual(ServerCertificateState.Ready, outcome.Status.State);
    }

    [Theory]
    [InlineData(TuvimaIdCallOutcome.Unreachable, 0, null, CertificateOrderState.Failed)]
    [InlineData(TuvimaIdCallOutcome.NotLinked, 0, null, CertificateOrderState.Failed)]
    [InlineData(TuvimaIdCallOutcome.Completed, 402, "{\"error\":\"plan_required\"}", CertificateOrderState.Failed)]
    [InlineData(TuvimaIdCallOutcome.Completed, 202, "{\"status\":\"pending\",\"retryAfter\":30}", CertificateOrderState.Pending)]
    public void Certificate_AnswersMapToReadyPendingOrFailed(TuvimaIdCallOutcome outcome, int status, string? body, CertificateOrderState expected)
    {
        var result = TuvimaCertificateSource.Read(new TuvimaIdCallResult(outcome, status, body));

        Assert.Equal(expected, result.State);
        if (expected == CertificateOrderState.Failed)
        {
            Assert.False(string.IsNullOrWhiteSpace(result.Reason));
        }
    }

    [Fact]
    public void Certificate_WhenThePlanHasLapsed_SaysSoAndPromisesTheSameAddressBack()
    {
        var result = TuvimaCertificateSource.Read(new TuvimaIdCallResult(TuvimaIdCallOutcome.Completed, 402, "{\"error\":\"plan_required\"}"));

        Assert.Contains("same address", result.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Schedule_IsDailyWithJitter_ThenBacksOffAfterFailures_ThenHonoursTuvimasRetryAfter()
    {
        Assert.InRange(CertificateRenewalSchedule.Next(0, null, 0).TotalHours, 24, 24);
        Assert.InRange(CertificateRenewalSchedule.Next(0, null, 1).TotalHours, 26, 26);
        Assert.Equal(TimeSpan.FromHours(1), CertificateRenewalSchedule.Next(1, null, 0));
        Assert.Equal(TimeSpan.FromHours(6), CertificateRenewalSchedule.Next(2, null, 0));
        Assert.Equal(TimeSpan.FromHours(24), CertificateRenewalSchedule.Next(3, null, 0));
        Assert.Equal(TimeSpan.FromHours(24), CertificateRenewalSchedule.Next(9, null, 0));
        Assert.Equal(TimeSpan.FromMinutes(5), CertificateRenewalSchedule.Next(0, TimeSpan.FromMinutes(5), 0));
        Assert.Equal(TimeSpan.FromMinutes(1), CertificateRenewalSchedule.Next(0, TimeSpan.FromSeconds(3), 0));
    }

    [Fact]
    public void ProbeWords_AreAnsweredOnlyWhenAskedFor_AndOnlyForAWhile()
    {
        var time = new ManualTime();
        var tokens = new ProbeTokenRegister(time);
        tokens.Add("word-1");

        Assert.True(tokens.IsExpected("word-1"));
        Assert.False(tokens.IsExpected("word-2"));
        Assert.False(tokens.IsExpected(""));
        time.Advance(TimeSpan.FromMinutes(21));
        Assert.False(tokens.IsExpected("word-1"));
    }

    [Fact]
    public async Task OutsideCheck_WhenTuvimaReachesTheDoor_SaysReachableFromAnywhere_AndGivesTheAddress()
    {
        var kit = Kit(directAfterPolls: 1);

        var status = await kit.Away.CheckAsync(default);

        Assert.Equal(AwayConnectionSituations.Reachable, status.Situation);
        Assert.Equal("Reachable from anywhere", status.Summary);
        Assert.Equal("https://abc.library.tuvima.app:29443", status.PublicUrl);
        Assert.True(status.PlainAddressAllowed);
        Assert.Contains(kit.Tuvima.Calls, call => call.StartsWith("PUT me/remote-access", StringComparison.Ordinal) && call.Contains("29443", StringComparison.Ordinal));
        Assert.True(kit.Tokens.IsExpected("check-word"));
        Assert.Equal(AwayCertificateStates.Ready, status.CertificateState);
    }

    [Fact]
    public async Task OutsideCheck_WhenTheRouterRefused_NamesTheClosedPort_AndOneNextStep()
    {
        var kit = Kit(directAfterPolls: int.MaxValue, mapperState: RouterMappingState.RouterRefused);

        var status = await kit.Away.CheckAsync(default);

        Assert.Equal(AwayConnectionSituations.NotReachable, status.Situation);
        Assert.Equal(AwayConnectionReasons.PortClosed, status.Reason);
        Assert.Contains("Forward port", status.NextStep, StringComparison.Ordinal);
        Assert.Null(status.PublicUrl);
        Assert.False(status.PlainAddressAllowed);
    }

    [Fact]
    public async Task OutsideCheck_WhenThePortIsOpenButNothingAnswers_BlamesTheFirewall()
    {
        var kit = Kit(directAfterPolls: int.MaxValue);

        var status = await kit.Away.CheckAsync(default);

        Assert.Equal(AwayConnectionReasons.Firewall, status.Reason);
    }

    [Fact]
    public async Task OutsideCheck_WhenTuvimaIsDown_SaysHomeUseIsUnaffected()
    {
        var kit = Kit(directAfterPolls: 0);
        kit.Tuvima.Down = true;

        var status = await kit.Away.CheckAsync(default);

        Assert.Equal(AwayConnectionSituations.TuvimaOffline, status.Situation);
        Assert.Contains("Home use is unaffected", status.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OutsideCheck_WhenNotLinked_AsksToLinkFirst()
    {
        var kit = Kit(directAfterPolls: 0);
        kit.Tuvima.NotLinked = true;

        var status = await kit.Away.CheckAsync(default);

        Assert.Equal(AwayConnectionSituations.NotLinked, status.Situation);
        Assert.Empty(kit.Tuvima.Calls);
    }

    [Fact]
    public async Task Status_WhileTheDoorIsClosed_IsOff_AndAsksTuvimaNothing()
    {
        var kit = Kit(directAfterPolls: 0, doorOn: false);

        var status = await kit.Away.GetStatusAsync(default);

        Assert.Equal(AwayConnectionSituations.Off, status.Situation);
        Assert.Empty(kit.Tuvima.Calls);
    }

    [Fact]
    public async Task TurningOff_TellsTuvimaToStopPublishingTheAddress()
    {
        var kit = Kit(directAfterPolls: 0);

        await kit.Away.TurnOffAsync(default);

        Assert.Contains(kit.Tuvima.Calls, call => call.StartsWith("PUT me/remote-access", StringComparison.Ordinal) && call.Contains("\"enabled\":false", StringComparison.Ordinal));
    }

    private static TuvimaIdCallResult Ready(CertificateOrderResult order) =>
        new(TuvimaIdCallOutcome.Completed, 200, System.Text.Json.JsonSerializer.Serialize(new { status = "ready", chain = order.ChainPem, notAfter = order.NotAfter }));

    private TuvimaIdConfigurationProvider Enabled()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "tuvima-id.json"), "{\"issuer_url\":\"https://id.example.test/\",\"client_id\":\"tuvima-library\"}");
        return new TuvimaIdConfigurationProvider(() => _root);
    }

    private Harness Kit(int directAfterPolls, RouterMappingState mapperState = RouterMappingState.Active, bool doorOn = true)
    {
        Directory.CreateDirectory(_root);
        var loader = new ConfigurationDirectoryLoader(_root);
        var settings = new NetworkSettings();
        if (doorOn)
        {
            settings.Remote.BuiltInHttps = true;
            settings.Remote.HttpsPort = OutsideDoor.DefaultPort;
            settings.Remote.ExternalPort = OutsideDoor.DefaultPort;
            settings.Remote.ConnectionMode = NetworkConnectionModes.DirectOnly;
            settings.Remote.AutomaticRouterConfiguration = true;
        }

        loader.SaveNetwork(settings);
        var time = TimeProvider.System;
        var runtime = new NetworkRuntimeState();
        var environment = new FakeEnvironment();
        var topology = new FakeTopology();
        var mapper = new FakeMapper(mapperState);
        var standIn = new StandInCertificateSource(time);
        var coordinator = new RouterPortMappingCoordinator(loader, environment, topology, [mapper], runtime,
            NullLogger<RouterPortMappingCoordinator>.Instance, new SecuredOwner(), standIn);
        var status = new NetworkStatusService(loader, environment, topology, runtime, time);
        var store = new ServerCertificateStore(Path.Combine(_root, "keys", "server-certificate"));
        var certificates = new ServerCertificateService(store, standIn, time);
        if (doorOn)
        {
            certificates.EnsureAsync("abc.library.tuvima.app", default).GetAwaiter().GetResult();
        }

        var tuvima = new FakeTuvima { DirectAfterPolls = directAfterPolls };
        var door = new RouterDoorService(loader, coordinator, status, runtime, topology, environment, certificates, store, standIn,
            new FakeProbe(true, store), new FakePorts(), time);
        if (doorOn)
        {
            coordinator.EnsureMappingAsync(default).GetAwaiter().GetResult();
        }

        var tokens = new ProbeTokenRegister(time);
        var away = new AwayConnectionService(loader, door, new TuvimaAddressService(tuvima), tokens, certificates, time, TimeSpan.Zero, polls: 3);
        return new Harness(away, tuvima, tokens);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private sealed record Harness(AwayConnectionService Away, FakeTuvima Tuvima, ProbeTokenRegister Tokens);

    private sealed class SecuredOwner : IOutsideAccessGate
    {
        public Task<bool> HasSecuredAdministratorAsync(CancellationToken ct) => Task.FromResult(true);
    }

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    /// <summary>A stand-in Tuvima ID that records every call and answers the address, probe, remote-access and certificate calls.</summary>
    private sealed class FakeTuvima : ITuvimaIdServerClient
    {
        private int _reads;
        public List<string> Calls { get; } = [];
        public bool Down { get; set; }
        public bool NotLinked { get; set; }
        public int DirectAfterPolls { get; set; }
        public Func<string, Task<TuvimaIdCallResult>>? CertificateAnswer { get; set; }

        public Task<TuvimaIdCallResult> GetAsync(string path, CancellationToken ct = default) => Send("GET", path, null);

        public Task<TuvimaIdCallResult> PostAsync(string path, object? body, CancellationToken ct = default) => Send("POST", path, body);

        public Task<TuvimaIdCallResult> PatchAsync(string path, object body, CancellationToken ct = default) => Send("PATCH", path, body);

        public Task<TuvimaIdCallResult> PutAsync(string path, object body, CancellationToken ct = default) => Send("PUT", path, body);

        public Task<TuvimaIdCallResult> DeleteAsync(string path, CancellationToken ct = default) => Send("DELETE", path, null);

        private Task<TuvimaIdCallResult> Send(string method, string path, object? body)
        {
            if (NotLinked)
            {
                return Task.FromResult(new TuvimaIdCallResult(TuvimaIdCallOutcome.NotLinked));
            }

            var text = body is null ? string.Empty : System.Text.Json.JsonSerializer.Serialize(body);
            Calls.Add($"{method} {path}|{text}");
            if (Down)
            {
                return Task.FromResult(new TuvimaIdCallResult(TuvimaIdCallOutcome.Unreachable));
            }

            switch ($"{method} {path}")
            {
                case "PUT me/remote-access":
                    return Task.FromResult(new TuvimaIdCallResult(TuvimaIdCallOutcome.Completed, 204));
                case "POST me/probe":
                    return Task.FromResult(Json("{\"token\":\"check-word\"}"));
                case "GET me/address":
                    var direct = ++_reads > DirectAfterPolls;
                    return Task.FromResult(Json(direct
                        ? "{\"hostname\":\"abc.library.tuvima.app\",\"publicUrl\":\"https://abc.library.tuvima.app:29443\",\"mode\":\"direct\",\"checkedAt\":\"2026-12-03T12:00:00Z\",\"certificate\":{\"status\":\"ready\"}}"
                        : "{\"hostname\":\"abc.library.tuvima.app\",\"publicUrl\":null,\"mode\":\"introductions\"}"));
                case "POST me/certificate":
                case "GET me/certificate":
                    return CertificateAnswer?.Invoke(text) ?? Task.FromResult(new TuvimaIdCallResult(TuvimaIdCallOutcome.Completed, 404));
                default:
                    return Task.FromResult(new TuvimaIdCallResult(TuvimaIdCallOutcome.Completed, 404));
            }
        }

        private static TuvimaIdCallResult Json(string body) => new(TuvimaIdCallOutcome.Completed, 200, body);
    }

    private sealed class FakeEnvironment : INetworkEnvironmentService
    {
        public IReadOnlyList<NetworkAddressDto> GetUsableAddresses(bool includeIpv6) =>
            [new NetworkAddressDto { Address = "192.168.1.20", AddressFamily = "ipv4", InterfaceName = "Ethernet", InterfaceId = "test" }];
    }

    private sealed class FakeTopology : INetworkTopologyService
    {
        public NetworkTopologySnapshot GetSnapshot() => new("native", true, "LAN gateway available.", "192.168.1.1", "Ethernet");
    }

    private sealed class FakeMapper(RouterMappingState state) : IRouterPortMapper
    {
        public string Method => "UPnP";

        public int Priority => 1;

        public Task<RouterMappingResult> TryCreateAsync(RouterMappingRequest request, CancellationToken ct) =>
            Task.FromResult(new RouterMappingResult(state, Method, state.ToString(), request.ExternalPort));

        public Task<RouterMappingResult> TryRenewAsync(RouterMappingRequest request, CancellationToken ct) => TryCreateAsync(request, ct);

        public Task RemoveOwnedAsync(RouterMappingRequest request, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class FakeProbe(bool answers, ServerCertificateStore store) : ISecureConnectionProbe
    {
        public Task<bool> AnswersWithAsync(int port, string expectedThumbprint, CancellationToken ct) =>
            Task.FromResult(answers && store.LoadCurrent()?.Leaf.Thumbprint == expectedThumbprint);
    }

    private sealed class FakePorts : ILocalPortChecker
    {
        public bool IsFree(int port) => true;
    }
}
