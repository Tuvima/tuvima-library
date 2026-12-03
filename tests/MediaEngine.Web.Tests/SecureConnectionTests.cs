using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Services.ServerCertificates;
using MediaEngine.Web.Services.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Web.Tests;

/// <summary>Built-in HTTPS and router door spec WP1: the Dashboard's own secure connection.</summary>
public sealed class SecureConnectionTests : IDisposable
{
    private const string Host = "k7x2m9q4tz.library.tuvima.app";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"tuvima-secure-{Guid.NewGuid():N}");
    private readonly X509Certificate2 _root = NewAuthority();
    private X509Certificate2? _authorityCache;

    // The signing certificate sits under a root, as Let's Encrypt's does, so the chain sent has a certificate above the server's own.
    private X509Certificate2 _authority => _authorityCache ??= NewIntermediate(_root);

    [Fact]
    public async Task SecureConnection_PresentsTheStoredCertificate_AndPicksUpAReplacementWithoutARestart()
    {
        var store = new ServerCertificateStore(_folder);
        var clock = new ManualTime();
        var provider = new ServerCertificateProvider(store, clock);
        var first = Install(store);

        await using var app = await StartAsync(provider);
        var port = app.Port;

        // Before any certificate is installed a connection cannot start; after one is, it works.
        Assert.Equal(first.Thumbprint, await PresentedThumbprintAsync(port));

        var second = Install(store);
        Assert.NotEqual(first.Thumbprint, second.Thumbprint);
        File.SetLastWriteTimeUtc(store.CurrentPath, DateTime.UtcNow.AddMinutes(1));
        clock.Advance(TimeSpan.FromSeconds(10));

        Assert.Equal(second.Thumbprint, await PresentedThumbprintAsync(port));
        Assert.Equal(2, await ChainLengthAsync(port));
    }

    [Fact]
    public async Task SecureConnection_RefusesToStartAConnection_WhileNoCertificateIsInstalled()
    {
        var provider = new ServerCertificateProvider(new ServerCertificateStore(_folder));
        await using var app = await StartAsync(provider);

        await Assert.ThrowsAnyAsync<Exception>(() => PresentedThumbprintAsync(app.Port));
    }

    [Fact]
    public void IngressClassifier_TreatsEverythingOnTheSecurePortAsOutside_EvenFromAHomeAddress()
    {
        var classifier = new IngressClassifier(null, null, outsidePort: 29443);

        Assert.Equal(IngressKind.Remote, classifier.Classify(IPAddress.Parse("192.168.1.20"), 29443));
        Assert.Equal(IngressKind.Remote, classifier.Classify(IPAddress.Loopback, 29443));
        Assert.Equal(IngressKind.HomeNetwork, classifier.Classify(IPAddress.Parse("192.168.1.20"), 5016));
    }

    [Fact]
    public void DashboardBinding_AddsTheSecureAddress_OnTheNetworkEvenWhenOtherDevicesAreTurnedOff()
    {
        var network = new NetworkSettings { Local = { ReachOtherDevices = false } };

        var urls = DashboardBinding.Resolve(network, null, null, null, inContainer: false, secureUrl: "https://0.0.0.0:29443");

        Assert.Equal("http://127.0.0.1:5016;https://0.0.0.0:29443", urls);
        Assert.Equal("http://0.0.0.0:5016", DashboardBinding.Resolve(new NetworkSettings(), null, null, null, inContainer: false));
    }

    [Fact]
    public void RemoteSettings_DefaultToTheDoorBeingClosed_WithTheFixedHighPort()
    {
        var remote = new RemoteNetworkSettings();

        Assert.False(remote.BuiltInHttps);
        Assert.Equal(OutsideDoor.DefaultPort, remote.EffectiveHttpsPort);
        Assert.InRange(OutsideDoor.DefaultPort, 1024, 29999);
    }

    private X509Certificate2 Install(ServerCertificateStore store)
    {
        var request = CertificateRequest.LoadSigningRequestPem(store.CreateSigningRequest(Host), HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(Host);
        request.CertificateExtensions.Add(names.Build());
        using var leaf = request.Create(_authority, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(30), RandomNumberGenerator.GetBytes(16));
        store.InstallChain(leaf.ExportCertificatePem() + "\n" + _authority.ExportCertificatePem());
        return X509CertificateLoader.LoadCertificate(leaf.RawData);
    }

    private static async Task<RunningApp> StartAsync(ServerCertificateProvider provider)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.ConfigureHttpsDefaults(https => SecureConnectionConfiguration.Apply(https, provider));
            kestrel.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps());
        });
        var app = builder.Build();
        app.MapGet("/", () => "ok");
        await app.StartAsync();
        var address = new Uri(app.Urls.First());
        return new RunningApp(app, address.Port);
    }

    private static async Task<string> PresentedThumbprintAsync(int port)
    {
        string? thumbprint = null;
        using var handler = new SocketsHttpHandler
        {
            SslOptions = { RemoteCertificateValidationCallback = (_, certificate, _, _) =>
            {
                thumbprint = (certificate as X509Certificate2 ?? new X509Certificate2(certificate!)).Thumbprint;
                return true;
            } },
        };
        using var client = new HttpClient(handler);
        var body = await client.GetStringAsync($"https://127.0.0.1:{port}/");
        Assert.Equal("ok", body);
        return thumbprint!;
    }

    private static async Task<int> ChainLengthAsync(int port)
    {
        var length = 0;
        using var handler = new SocketsHttpHandler
        {
            SslOptions = { RemoteCertificateValidationCallback = (_, _, chain, _) =>
            {
                length = chain?.ChainElements.Count ?? 0;
                return true;
            } },
        };
        using var client = new HttpClient(handler);
        await client.GetStringAsync($"https://127.0.0.1:{port}/");
        return length;
    }

    private static X509Certificate2 NewAuthority()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Test authority", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddYears(-1), DateTimeOffset.UtcNow.AddYears(5));
        return X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), null);
    }

    private static X509Certificate2 NewIntermediate(X509Certificate2 root)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Test intermediate", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var signed = request.Create(root, DateTimeOffset.UtcNow.AddYears(-1), DateTimeOffset.UtcNow.AddYears(2), RandomNumberGenerator.GetBytes(16));
        using var withKey = signed.CopyWithPrivateKey(key);
        return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pfx), null);
    }

    public void Dispose()
    {
        _authorityCache?.Dispose();
        _root.Dispose();
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private sealed record RunningApp(WebApplication App, int Port) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await App.StopAsync();
            await App.DisposeAsync();
        }
    }

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
