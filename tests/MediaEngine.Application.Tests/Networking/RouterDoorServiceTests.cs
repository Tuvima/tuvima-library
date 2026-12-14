using MediaEngine.Application.Networking;
using MediaEngine.Contracts.Settings;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Services.ServerCertificates;
using MediaEngine.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Application.Tests;

public sealed class RouterDoorServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima-door-{Guid.NewGuid():N}");

    [Fact]
    public async Task Startup_WhenTheRouterFirstReportsASharedAddress_UndoesTheMappingAndSkipsRenewal()
    {
        var kit = Kit(answerWithPublicAddress: "100.72.10.4");
        EnableAutomaticHttps(kit);

        var result = await kit.Coordinator.EnsureMappingAsync(CancellationToken.None);
        var next = await kit.Coordinator.EnsureMappingAsync(CancellationToken.None);

        Assert.Equal(RouterDoorSituations.SharedAddress, result.ReasonCode);
        Assert.Equal(RouterDoorSituations.SharedAddress, next.ReasonCode);
        Assert.Equal(Assert.Single(kit.Mapper.Calls), Assert.Single(kit.Mapper.Removals));
    }

    [Theory]
    [InlineData(RouterDoorSituations.AdministratorNeedsPassword)]
    [InlineData(RouterDoorSituations.SecureUnavailable)]
    [InlineData(RouterDoorSituations.SharedAddress)]
    public async Task AutomaticHttps_WhenPrerequisitesAreMissing_NeverOpensOrSuggestsManualForwarding(string reason)
    {
        var kit = Kit(secured: reason != RouterDoorSituations.AdministratorNeedsPassword,
            source: reason == RouterDoorSituations.SecureUnavailable ? new UnavailableCertificateSource() : null,
            knownPublicAddress: reason == RouterDoorSituations.SharedAddress ? "100.72.10.4" : null);
        EnableAutomaticHttps(kit);

        var result = await kit.Coordinator.EnsureMappingAsync(CancellationToken.None);
        var status = await kit.Door.GetStatusAsync(CancellationToken.None);

        Assert.Equal(RouterMappingState.NotAttempted, result.State);
        Assert.Equal(reason, result.ReasonCode);
        Assert.Equal(reason, status.Situation);
        Assert.Null(status.Manual);
        Assert.Empty(kit.Mapper.Calls);
    }

    private static void EnableAutomaticHttps(Harness kit)
    {
        var settings = kit.Settings;
        settings.Remote.ConnectionMode = NetworkConnectionModes.DirectOnly;
        settings.Remote.BuiltInHttps = true;
        settings.Remote.AutomaticRouterConfiguration = true;
        kit.Loader.SaveNetwork(settings);
    }

    [Fact]
    public async Task StatusBeforeAnyAction_IsClosed_AndNeverAsksTheRouter()
    {
        var kit = Kit();

        var status = await kit.Door.GetStatusAsync(CancellationToken.None);

        Assert.Equal(RouterDoorSituations.Closed, status.Situation);
        Assert.Empty(kit.Mapper.Calls);
        Assert.False(kit.Settings.Remote.BuiltInHttps);
    }

    [Fact]
    public async Task Open_WhenTheRouterAnswers_SaysLibraryOpenedThePort_AndTicksTheFirstTwoSteps()
    {
        var kit = Kit();

        var status = await kit.Door.OpenAsync(CancellationToken.None);

        Assert.Equal(RouterDoorSituations.RouterOpened, status.Situation);
        Assert.Contains($"Library opened port {OutsideDoor.DefaultPort} on your router", status.Summary, StringComparison.Ordinal);
        Assert.Equal(["done", "done", "waiting"], status.Steps.Select(step => step.Status).ToArray());
        Assert.True(status.RestartRequired);
        var saved = kit.Settings.Remote;
        Assert.True(saved.BuiltInHttps);
        Assert.True(saved.AutomaticRouterConfiguration);
        Assert.Equal(NetworkConnectionModes.DirectOnly, saved.ConnectionMode);
        Assert.Equal(OutsideDoor.DefaultPort, saved.HttpsPort);
        Assert.Equal(OutsideDoor.DefaultPort, kit.Mapper.Calls[0].ExternalPort);
        Assert.Equal(OutsideDoor.DefaultPort, kit.Mapper.Calls[0].InternalPort);
    }

    [Fact]
    public async Task Status_TicksTheSecureConnection_OnceItAnswersWithTheStoredCertificate()
    {
        var kit = Kit(probeAnswers: true);
        await kit.Door.OpenAsync(CancellationToken.None);

        var status = await kit.Door.GetStatusAsync(CancellationToken.None);

        Assert.Equal(RouterDoorSituations.SecureReady, status.Situation);
        Assert.Equal(["done", "done", "done"], status.Steps.Select(step => step.Status).ToArray());
        Assert.False(status.RestartRequired);
    }

    [Fact]
    public async Task Open_WhenTheRouterRefuses_GivesPlainByHandSteps_AfterTryingTheNextOutsidePorts()
    {
        var kit = Kit(mapperState: RouterMappingState.RouterRefused);

        var status = await kit.Door.OpenAsync(CancellationToken.None);

        Assert.Equal(RouterDoorSituations.ManualNeeded, status.Situation);
        Assert.NotNull(status.Manual);
        Assert.Equal("192.168.1.20", status.Manual!.ComputerAddress);
        Assert.Equal("192.168.1.1", status.Manual.RouterAddress);
        Assert.Equal(OutsideDoor.DefaultPort, status.Manual.Port);
        Assert.Equal("TCP", status.Manual.Protocol);
        Assert.Equal(["done", "failed", "waiting"], status.Steps.Select(step => step.Status).ToArray());
        Assert.Equal(
            [OutsideDoor.DefaultPort, OutsideDoor.DefaultPort + 1, OutsideDoor.DefaultPort + 2, OutsideDoor.DefaultPort + 3],
            kit.Mapper.Calls.Select(call => call.ExternalPort).ToArray());
        // The by-hand steps show one number, inside and out.
        Assert.Equal(OutsideDoor.DefaultPort, kit.Settings.Remote.ExternalPort);
    }

    [Fact]
    public async Task Open_WhenTheRouterRefusesTheFirstOutsidePortButAcceptsTheNext_UsesTheNext()
    {
        var kit = Kit(acceptOnlyExternal: OutsideDoor.DefaultPort + 1);

        var status = await kit.Door.OpenAsync(CancellationToken.None);

        Assert.Equal(RouterDoorSituations.RouterOpened, status.Situation);
        Assert.Equal(OutsideDoor.DefaultPort + 1, status.Port);
        Assert.Equal(OutsideDoor.DefaultPort + 1, kit.Settings.Remote.ExternalPort);
        Assert.Equal(OutsideDoor.DefaultPort, kit.Settings.Remote.HttpsPort);
    }

    [Fact]
    public async Task Open_OnASharedAddress_WarnsFirstAndChangesNothing()
    {
        var kit = Kit(knownPublicAddress: "100.72.10.4");

        var status = await kit.Door.OpenAsync(CancellationToken.None);

        Assert.Equal(RouterDoorSituations.SharedAddress, status.Situation);
        Assert.True(status.SharedAddress);
        Assert.Contains("Tailscale", status.Summary, StringComparison.Ordinal);
        Assert.False(kit.Settings.Remote.BuiltInHttps);
        Assert.Empty(kit.Mapper.Calls);
    }

    [Fact]
    public async Task Open_WhenTheRouterAnswersWithASharedAddress_TakesTheDoorDownAgain()
    {
        var kit = Kit(answerWithPublicAddress: "10.64.0.9");

        var status = await kit.Door.OpenAsync(CancellationToken.None);

        Assert.Equal(RouterDoorSituations.SharedAddress, status.Situation);
        Assert.False(kit.Settings.Remote.BuiltInHttps);
        Assert.False(kit.Settings.Remote.AutomaticRouterConfiguration);
    }

    [Fact]
    public async Task Open_WhenThePortIsTaken_UsesTheNextFreeOne()
    {
        var kit = Kit(takenPorts: [OutsideDoor.DefaultPort, OutsideDoor.DefaultPort + 1]);

        var status = await kit.Door.OpenAsync(CancellationToken.None);

        Assert.Equal(RouterDoorSituations.RouterOpened, status.Situation);
        Assert.Equal(OutsideDoor.DefaultPort + 2, kit.Settings.Remote.HttpsPort);
    }

    [Fact]
    public async Task Open_WhenEveryNearbyPortIsTaken_SaysSoAndChangesNothing()
    {
        var kit = Kit(takenPorts: Enumerable.Range(OutsideDoor.DefaultPort, OutsideDoor.NextFreePortAttempts).ToArray());

        var status = await kit.Door.OpenAsync(CancellationToken.None);

        Assert.Equal(RouterDoorSituations.PortInUse, status.Situation);
        Assert.Contains("already using", status.Summary, StringComparison.Ordinal);
        Assert.False(kit.Settings.Remote.BuiltInHttps);
        Assert.Empty(kit.Mapper.Calls);
    }

    [Fact]
    public async Task Status_WhileClosedAndThePortIsTaken_OffersTheNextFreePort()
    {
        var kit = Kit(takenPorts: [OutsideDoor.DefaultPort]);

        var status = await kit.Door.GetStatusAsync(CancellationToken.None);

        Assert.Equal(RouterDoorSituations.PortInUse, status.Situation);
        Assert.Equal(OutsideDoor.DefaultPort + 1, status.NextFreePort);
    }

    [Fact]
    public async Task UsePort_WhenCertificatesAreUnavailable_LeavesNetworkAndRouterAlone()
    {
        var kit = Kit(source: new UnavailableCertificateSource());

        var status = await kit.Door.UsePortAsync(OutsideDoor.DefaultPort + 1, CancellationToken.None);

        Assert.Equal(RouterDoorSituations.SecureUnavailable, status.Situation);
        AssertUnchanged(kit);
    }

    [Fact]
    public async Task UsePort_WithAKnownSharedAddress_LeavesNetworkAndRouterAlone()
    {
        var kit = Kit(knownPublicAddress: "100.72.10.4");

        var status = await kit.Door.UsePortAsync(OutsideDoor.DefaultPort + 1, CancellationToken.None);

        Assert.Equal(RouterDoorSituations.SharedAddress, status.Situation);
        AssertUnchanged(kit);
    }

    [Fact]
    public async Task OpeningOrMovingTheDoor_RequiresASecuredAdministrator()
    {
        var kit = Kit(secured: false);

        var opened = await kit.Door.OpenAsync(CancellationToken.None);
        var moved = await kit.Door.UsePortAsync(OutsideDoor.DefaultPort + 1, CancellationToken.None);

        Assert.Equal(RouterDoorSituations.AdministratorNeedsPassword, opened.Situation);
        Assert.Equal(RouterDoorSituations.AdministratorNeedsPassword, moved.Situation);
        AssertUnchanged(kit);
    }

    [Fact]
    public async Task RecheckWithoutASecuredAdministrator_CannotMapAPort_ButTurningOffStillWorks()
    {
        var kit = Kit(secured: false);
        EnableAutomaticHttps(kit);

        var status = await kit.Door.CheckAgainAsync(CancellationToken.None);

        Assert.Equal(RouterDoorSituations.AdministratorNeedsPassword, status.Situation);
        Assert.Empty(kit.Mapper.Calls);
        await kit.Door.TurnOffAsync(CancellationToken.None);
        Assert.False(kit.Settings.Remote.BuiltInHttps);
    }

    private static void AssertUnchanged(Harness kit)
    {
        Assert.False(kit.Settings.Remote.BuiltInHttps);
        Assert.False(kit.Settings.Remote.AutomaticRouterConfiguration);
        Assert.Equal(NetworkConnectionModes.LocalOnly, kit.Settings.Remote.ConnectionMode);
        Assert.Null(kit.Settings.Remote.HttpsPort);
        Assert.Empty(kit.Mapper.Calls);
    }

    [Fact]
    public async Task MovingAnOpenDoor_ReleasesTheOldPortAndOnlyRenewsTheNewOne()
    {
        var kit = Kit();
        await kit.Door.OpenAsync(CancellationToken.None);
        var first = Assert.Single(kit.Mapper.Calls);

        var moved = await kit.Door.UsePortAsync(OutsideDoor.DefaultPort + 1, CancellationToken.None);
        await kit.Coordinator.EnsureMappingAsync(CancellationToken.None);

        Assert.Equal(first, Assert.Single(kit.Mapper.Removals));
        Assert.Equal(OutsideDoor.DefaultPort + 1, moved.Port);
        Assert.Equal([first.ExternalPort, moved.Port, moved.Port], kit.Mapper.Calls.Select(c => c.ExternalPort).ToArray());
        await kit.Door.TurnOffAsync(CancellationToken.None);
        Assert.Equal([first.ExternalPort, moved.Port], kit.Mapper.Removals.Select(c => c.ExternalPort).ToArray());
    }

    [Fact]
    public async Task UsePort_MovesTheDoorToTheOfferedPort()
    {
        var kit = Kit(takenPorts: [OutsideDoor.DefaultPort]);

        var status = await kit.Door.UsePortAsync(OutsideDoor.DefaultPort + 1, CancellationToken.None);

        Assert.Equal(RouterDoorSituations.RouterOpened, status.Situation);
        Assert.Equal(OutsideDoor.DefaultPort + 1, kit.Settings.Remote.HttpsPort);
    }

    [Fact]
    public async Task UsePort_RefusesPortsThatAreTakenOrBelongToTheDashboard()
    {
        var kit = Kit(takenPorts: [30000]);

        await kit.Door.UsePortAsync(30000, CancellationToken.None);
        await kit.Door.UsePortAsync(kit.Settings.Local.Port, CancellationToken.None);
        await kit.Door.UsePortAsync(80, CancellationToken.None);

        Assert.False(kit.Settings.Remote.BuiltInHttps);
        Assert.Empty(kit.Mapper.Calls);
    }

    [Fact]
    public async Task Open_BeforeTuvimasCertificatesExist_SaysSoAndChangesNothing()
    {
        var kit = Kit(source: new UnavailableCertificateSource());

        var status = await kit.Door.OpenAsync(CancellationToken.None);

        Assert.Equal(RouterDoorSituations.SecureUnavailable, status.Situation);
        Assert.False(status.SecureConnectionAvailable);
        Assert.Contains("not available yet", status.Summary, StringComparison.Ordinal);
        Assert.False(kit.Settings.Remote.BuiltInHttps);
        Assert.Empty(kit.Mapper.Calls);
    }

    [Fact]
    public async Task TurnOff_ClosesTheSecureConnectionAndTheRouterDoor()
    {
        var kit = Kit();
        await kit.Door.OpenAsync(CancellationToken.None);

        await kit.Door.TurnOffAsync(CancellationToken.None);

        Assert.False(kit.Settings.Remote.BuiltInHttps);
        Assert.False(kit.Settings.Remote.AutomaticRouterConfiguration);
        Assert.Equal(NetworkConnectionModes.LocalOnly, kit.Settings.Remote.ConnectionMode);
    }

    [Fact]
    public async Task Status_AmberWhenTheCertificateHasLessThanTenDaysLeft()
    {
        var kit = Kit(certificateLifetime: TimeSpan.FromDays(8));
        await kit.Door.OpenAsync(CancellationToken.None);

        var status = await kit.Door.GetStatusAsync(CancellationToken.None);

        Assert.Equal(RouterDoorCertificateStates.Ready, status.CertificateState);
        Assert.True(status.CertificateExpiresSoon);
    }

    private Harness Kit(
        RouterMappingState mapperState = RouterMappingState.Active,
        int? acceptOnlyExternal = null,
        string? knownPublicAddress = null,
        string? answerWithPublicAddress = null,
        int[]? takenPorts = null,
        bool probeAnswers = false,
        ICertificateSource? source = null,
        TimeSpan? certificateLifetime = null,
        bool secured = true)
    {
        Directory.CreateDirectory(_root);
        var loader = new ConfigurationDirectoryLoader(_root);
        loader.SaveNetwork(new NetworkSettings());
        var runtime = new NetworkRuntimeState();
        if (knownPublicAddress is not null)
        {
            runtime.RecordRouterMapping(new RouterMappingResult(RouterMappingState.Expired, "UPnP", "earlier", PublicAddress: knownPublicAddress));
        }

        var time = TimeProvider.System;
        var environment = new FakeEnvironment();
        var topology = new FakeTopology();
        var mapper = new FakeMapper(mapperState, acceptOnlyExternal, answerWithPublicAddress);
        var certificateSource = source ?? new StandInCertificateSource(time, certificateLifetime);
        var coordinator = new RouterPortMappingCoordinator(loader, environment, topology, [mapper], runtime,
            NullLogger<RouterPortMappingCoordinator>.Instance, new Gate(secured), certificateSource);
        var status = new NetworkStatusService(loader, environment, topology, runtime, time);
        var store = new ServerCertificateStore(Path.Combine(_root, "keys", "server-certificate"));
        var certificates = new ServerCertificateService(store, certificateSource, time);
        var door = new RouterDoorService(
            loader, coordinator, status, runtime, topology, environment, certificates, store, certificateSource,
            new FakeProbe(probeAnswers, store), new FakePorts(takenPorts ?? []), time);
        return new Harness(door, loader, mapper, coordinator);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private sealed class Gate(bool secured) : IOutsideAccessGate
    {
        public Task<bool> HasSecuredAdministratorAsync(CancellationToken ct) => Task.FromResult(secured);
    }

    private sealed record Harness(RouterDoorService Door, ConfigurationDirectoryLoader Loader, FakeMapper Mapper, RouterPortMappingCoordinator Coordinator)
    {
        public NetworkSettings Settings => Loader.LoadNetwork();
    }

    private sealed class FakeEnvironment : INetworkEnvironmentService
    {
        public IReadOnlyList<NetworkAddressDto> GetUsableAddresses(bool includeIpv6) =>
        [
            new NetworkAddressDto { Address = "192.168.1.20", AddressFamily = "ipv4", InterfaceName = "Ethernet", InterfaceId = "test" },
        ];
    }

    private sealed class FakeTopology : INetworkTopologyService
    {
        public NetworkTopologySnapshot GetSnapshot() => new("native", true, "LAN gateway available.", "192.168.1.1", "Ethernet");
    }

    private sealed class FakeMapper(RouterMappingState state, int? acceptOnlyExternal, string? publicAddress) : IRouterPortMapper
    {
        public string Method => "UPnP";

        public int Priority => 1;

        public List<RouterMappingRequest> Calls { get; } = [];
        public List<RouterMappingRequest> Removals { get; } = [];

        public Task<RouterMappingResult> TryCreateAsync(RouterMappingRequest request, CancellationToken ct)
        {
            Calls.Add(request);
            var result = acceptOnlyExternal is int only && request.ExternalPort != only ? RouterMappingState.RouterRefused : state;
            return Task.FromResult(new RouterMappingResult(result, Method, result.ToString(), request.ExternalPort, PublicAddress: publicAddress));
        }

        public Task<RouterMappingResult> TryRenewAsync(RouterMappingRequest request, CancellationToken ct) => TryCreateAsync(request, ct);

        public Task RemoveOwnedAsync(RouterMappingRequest request, CancellationToken ct)
        {
            Removals.Add(request);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeProbe(bool answers, ServerCertificateStore store) : ISecureConnectionProbe
    {
        public Task<bool> AnswersWithAsync(int port, string expectedThumbprint, CancellationToken ct) =>
            Task.FromResult(answers && store.LoadCurrent()?.Leaf.Thumbprint == expectedThumbprint);
    }

    private sealed class FakePorts(int[] taken) : ILocalPortChecker
    {
        public bool IsFree(int port) => !taken.Contains(port);
    }
}
