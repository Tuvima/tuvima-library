using System.Net;
using System.Net.Sockets;
using MediaEngine.Api.Services.Networking;
using MediaEngine.Application.Networking;
using MediaEngine.Contracts.Settings;
using MediaEngine.Domain.Configuration;
using MediaEngine.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Pins the network checks the Settings page runs (local check, remote check with remote access off, port check). No test named
/// <c>NetworkDiagnosticsService</c> before it moved into the Application module (health pass WP28 part B, D8).
/// </summary>
public sealed class NetworkDiagnosticsPinTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"tuvima-network-diagnostics-{Guid.NewGuid():N}");
    private readonly ConfigurationDirectoryLoader _loader;

    public NetworkDiagnosticsPinTests()
    {
        Directory.CreateDirectory(_path);
        _loader = new ConfigurationDirectoryLoader(_path);
    }

    public void Dispose() => Directory.Delete(_path, recursive: true);

    private sealed class NoAdministrator : IOutsideAccessGate
    {
        public Task<bool> HasSecuredAdministratorAsync(CancellationToken ct) => Task.FromResult(false);
    }

    private NetworkDiagnosticsService Service(NetworkRuntimeState runtime, params string[] addresses) => new(
        _loader,
        new FixedEnvironment(addresses),
        runtime,
        new RouterPortMappingCoordinator(_loader, new FixedEnvironment(addresses), new NativeTopology(), [], runtime,
            NullLogger<RouterPortMappingCoordinator>.Instance, new NoAdministrator(), new UnavailableCertificateSource()),
        [],
        new HttpClient(),
        NullLogger<NetworkDiagnosticsService>.Instance);

    [Fact]
    public async Task TheLocalCheck_PassesWhenSomethingAnswersAtTheConfiguredPort_AndRemembersTheResult()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _loader.SaveNetwork(new NetworkSettings { Local = new LocalNetworkSettings { Port = ((IPEndPoint)listener.LocalEndpoint).Port } });
        var runtime = new NetworkRuntimeState();

        var result = await Service(runtime, "127.0.0.1").TestLocalAsync(CancellationToken.None);

        Assert.Equal("local", result.Kind);
        Assert.Equal("passed", result.Status);
        Assert.Equal("local-server", Assert.Single(result.Checks).Key);
    }

    [Fact]
    public async Task TheLocalCheck_FailsWhenThereIsNoUsableAddress()
    {
        var result = await Service(new NetworkRuntimeState()).TestLocalAsync(CancellationToken.None);

        Assert.Equal("failed", result.Status);
        Assert.Equal("failed", Assert.Single(result.Checks).Status);
    }

    [Fact]
    public async Task TheRemoteCheck_WithRemoteAccessOff_SkipsTheRemoteStep_AndSaysItIsDisabled()
    {
        _loader.SaveNetwork(new NetworkSettings());

        var result = await Service(new NetworkRuntimeState()).TestRemoteAsync(CancellationToken.None);

        Assert.Equal("disabled", result.Status);
        Assert.Contains(result.Checks, check => check.Key == "remote-access" && check.Status == "skipped");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65536)]
    public async Task APortOutsideTheValidRange_IsNeverAvailable(int port)
    {
        var result = await Service(new NetworkRuntimeState()).CheckPortAvailabilityAsync(port, CancellationToken.None);

        Assert.False(result.Available);
        Assert.Equal(port, result.Port);
    }

    [Fact]
    public async Task TheConfiguredPort_IsAlwaysAvailable_BecauseItIsLibrarysOwn()
    {
        _loader.SaveNetwork(new NetworkSettings { Local = new LocalNetworkSettings { Port = 5016 } });

        var result = await Service(new NetworkRuntimeState()).CheckPortAvailabilityAsync(5016, CancellationToken.None);

        Assert.True(result.Available);
    }

    private sealed class FixedEnvironment(params string[] addresses) : INetworkEnvironmentService
    {
        public IReadOnlyList<NetworkAddressDto> GetUsableAddresses(bool includeIpv6) =>
            addresses.Select(address => new NetworkAddressDto { Address = address, AddressFamily = "ipv4", InterfaceName = "test", InterfaceId = "test" }).ToList();
    }

    private sealed class NativeTopology : INetworkTopologyService
    {
        public NetworkTopologySnapshot GetSnapshot() => new("native", true, "LAN gateway available.", "192.168.1.1", "Ethernet");
    }
}
