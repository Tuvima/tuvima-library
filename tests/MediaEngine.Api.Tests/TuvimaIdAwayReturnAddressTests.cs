using MediaEngine.Api.Security;
using MediaEngine.Application.Networking;
using MediaEngine.Contracts.Settings;
using MediaEngine.Domain.Configuration;
using MediaEngine.Storage;

namespace MediaEngine.Api.Tests;

/// <summary>Away connection spec C6: the return address with the outside port joins the others only while the door is open and Tuvima has assigned the address.</summary>
public sealed class TuvimaIdAwayReturnAddressTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima-away-return-{Guid.NewGuid():N}");

    [Fact]
    public void WhileTheDoorIsOpen_TheAddressWithItsPortIsOneMoreReturnAddress()
    {
        var origins = Source(doorOpen: true, hostname: "abc.library.tuvima.app").GetOrigins();

        Assert.Contains("https://abc.library.tuvima.app:29443", origins);
    }

    [Fact]
    public void WhileTheDoorIsClosed_NoOutsideAddressIsPublished()
    {
        var origins = Source(doorOpen: false, hostname: "abc.library.tuvima.app").GetOrigins();

        Assert.DoesNotContain(origins, origin => origin.Contains("tuvima.app", StringComparison.Ordinal));
    }

    [Fact]
    public void WithoutAnAssignedAddress_NothingIsAdded()
    {
        var origins = Source(doorOpen: true, hostname: null).GetOrigins();

        Assert.DoesNotContain(origins, origin => origin.StartsWith("https://", StringComparison.Ordinal));
    }

    private TuvimaIdReturnAddressSource Source(bool doorOpen, string? hostname)
    {
        Directory.CreateDirectory(_root);
        var loader = new ConfigurationDirectoryLoader(_root);
        var settings = new NetworkSettings();
        settings.Remote.BuiltInHttps = doorOpen;
        loader.SaveNetwork(settings);
        return new TuvimaIdReturnAddressSource(loader, new NoAddresses(), new FixedAddress(hostname));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private sealed class NoAddresses : INetworkEnvironmentService
    {
        public IReadOnlyList<NetworkAddressDto> GetUsableAddresses(bool includeIpv6) => [];
    }

    private sealed class FixedAddress(string? hostname) : ITuvimaAddressService
    {
        public TuvimaAddress? Known => hostname is null ? null : new TuvimaAddress(hostname, null, "off", null, null, null);

        public Task<TuvimaAddressResult> GetAsync(CancellationToken ct) => Task.FromResult(new TuvimaAddressResult(TuvimaAddressOutcome.NotConfigured));

        public Task<TuvimaAddressResult> SetRemoteAccessAsync(bool enabled, int? directPort, CancellationToken ct) => GetAsync(ct);

        public Task<(string? Token, TuvimaAddressResult Result)> RequestProbeTokenAsync(CancellationToken ct) =>
            Task.FromResult<(string?, TuvimaAddressResult)>((null, new TuvimaAddressResult(TuvimaAddressOutcome.NotConfigured)));
    }
}
