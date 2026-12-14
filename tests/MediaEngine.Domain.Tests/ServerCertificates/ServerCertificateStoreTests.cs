using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MediaEngine.Domain.Services.ServerCertificates;

namespace MediaEngine.Domain.Tests.ServerCertificates;

public sealed class ServerCertificateStoreTests : IDisposable
{
    private const string Host = "k7x2m9q4tz.library.tuvima.app";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"tuvima-cert-store-{Guid.NewGuid():N}");

    [Fact]
    public void CreateSigningRequest_KeepsTheKeyInTheFolder_AndSendsOnlyTheRequest()
    {
        var store = new ServerCertificateStore(_folder);

        var request = store.CreateSigningRequest(Host);

        Assert.StartsWith("-----BEGIN CERTIFICATE REQUEST-----", request, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE KEY", request, StringComparison.Ordinal);
        Assert.Contains("PRIVATE KEY", File.ReadAllText(Path.Combine(_folder, ServerCertificateStore.PendingKeyFileName)), StringComparison.Ordinal);
        Assert.Equal(ServerCertificateState.Pending, store.GetStatus().State);
        Assert.Equal(Host, store.GetStatus().Hostname);
        Assert.Null(store.LoadCurrent());
    }

    [Fact]
    public void CreateSigningRequest_RefusesAnAddressThatIsNotAHostName()
    {
        var store = new ServerCertificateStore(_folder);

        Assert.Throws<ArgumentException>(() => store.CreateSigningRequest("not a host/name"));
        Assert.Throws<ArgumentException>(() => store.CreateSigningRequest(""));
    }

    [Fact]
    public void InstallChain_StoresKeyAndChainTogether_AndLoadsACertificateThatCanSign()
    {
        var store = new ServerCertificateStore(_folder);
        using var authority = TestAuthority.Create();
        var chain = authority.Sign(store.CreateSigningRequest(Host), Host, DateTimeOffset.UtcNow, TimeSpan.FromDays(30));

        var status = store.InstallChain(chain);

        Assert.Equal(ServerCertificateState.Ready, status.State);
        Assert.False(File.Exists(Path.Combine(_folder, ServerCertificateStore.PendingKeyFileName)));
        var bundle = store.LoadCurrent();
        Assert.NotNull(bundle);
        Assert.True(bundle!.Leaf.HasPrivateKey);
        Assert.Single(bundle.Intermediates);
        using var key = bundle.Leaf.GetECDsaPrivateKey();
        Assert.NotNull(key);
    }

    [Fact]
    public void InstallChain_RefusesACertificateMadeForAnotherKey_AndChangesNothing()
    {
        var store = new ServerCertificateStore(_folder);
        using var authority = TestAuthority.Create();
        var other = new ServerCertificateStore(Path.Combine(_folder, "other"));
        var foreign = authority.Sign(other.CreateSigningRequest(Host), Host, DateTimeOffset.UtcNow, TimeSpan.FromDays(30));
        store.CreateSigningRequest(Host);

        var error = Assert.Throws<InvalidDataException>(() => store.InstallChain(foreign));

        Assert.Contains("key", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ServerCertificateState.Pending, store.GetStatus().State);
        Assert.False(File.Exists(store.CurrentPath));
    }

    [Fact]
    public void InstallChain_RefusesAnotherAddress_AndAnExpiredCertificate()
    {
        var store = new ServerCertificateStore(_folder);
        using var authority = TestAuthority.Create();
        var request = store.CreateSigningRequest(Host);

        var wrongName = authority.Sign(request, "other.library.tuvima.app", DateTimeOffset.UtcNow, TimeSpan.FromDays(30));
        Assert.Throws<InvalidDataException>(() => store.InstallChain(wrongName));

        var expired = authority.Sign(request, Host, DateTimeOffset.UtcNow.AddDays(-60), TimeSpan.FromDays(30));
        var error = Assert.Throws<InvalidDataException>(() => store.InstallChain(expired));
        Assert.Contains("date", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ServerCertificateState.Pending, store.GetStatus().State);
    }

    [Fact]
    public void RenewalIsDueWhenAThirdOfTheLifeIsLeft_NotAfterAFixedNumberOfDays()
    {
        var from = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var shortLife = new ServerCertificateStatus(ServerCertificateState.Ready, Host, from, from.AddDays(45));
        var longLife = new ServerCertificateStatus(ServerCertificateState.Ready, Host, from, from.AddDays(90));

        Assert.False(shortLife.RenewalDue(from.AddDays(29)));
        Assert.True(shortLife.RenewalDue(from.AddDays(30)));
        Assert.False(longLife.RenewalDue(from.AddDays(59)));
        Assert.True(longLife.RenewalDue(from.AddDays(60)));
        Assert.True(new ServerCertificateStatus(ServerCertificateState.None, null, null, null).RenewalDue(from));
        Assert.False(new ServerCertificateStatus(ServerCertificateState.Pending, Host, null, null).RenewalDue(from));
    }

    [Fact]
    public void Provider_PicksUpAReplacedCertificateWithoutARestart_AndKeepsTheOldOneWhenTheNewOneIsBroken()
    {
        var store = new ServerCertificateStore(_folder);
        using var authority = TestAuthority.Create();
        store.InstallChain(authority.Sign(store.CreateSigningRequest(Host), Host, DateTimeOffset.UtcNow, TimeSpan.FromDays(30)));
        var clock = new ManualTime();
        var provider = new ServerCertificateProvider(store, clock);
        var failures = new List<Exception>();
        provider.LoadFailed += failures.Add;

        var first = provider.SelectLeaf()?.Thumbprint;
        Assert.NotNull(first);

        // A renewal: new key, new certificate, same file.
        var renewed = authority.Sign(store.CreateSigningRequest(Host), Host, DateTimeOffset.UtcNow, TimeSpan.FromDays(30));
        File.SetLastWriteTimeUtc(store.CurrentPath, DateTime.UtcNow.AddMinutes(-5));
        store.InstallChain(renewed);
        Assert.Equal(first, provider.SelectLeaf()?.Thumbprint); // still inside the recheck window
        clock.Advance(TimeSpan.FromSeconds(10));
        var second = provider.SelectLeaf()?.Thumbprint;
        Assert.NotNull(second);
        Assert.NotEqual(first, second);

        File.WriteAllText(store.CurrentPath, "damaged");
        File.SetLastWriteTimeUtc(store.CurrentPath, DateTime.UtcNow.AddMinutes(5));
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(second, provider.SelectLeaf()?.Thumbprint);
        Assert.Single(failures);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}

/// <summary>A throwaway certificate authority that signs a request the way Tuvima's certificate service will.</summary>
internal sealed class TestAuthority : IDisposable
{
    private readonly X509Certificate2 _certificate;

    private TestAuthority(X509Certificate2 certificate) => _certificate = certificate;

    public static TestAuthority Create()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Test authority", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddYears(-1), DateTimeOffset.UtcNow.AddYears(5));
        return new TestAuthority(X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), null));
    }

    public string Sign(string signingRequestPem, string hostname, DateTimeOffset notBefore, TimeSpan lifetime)
    {
        var request = CertificateRequest.LoadSigningRequestPem(signingRequestPem, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(hostname);
        request.CertificateExtensions.Add(names.Build());
        using var leaf = request.Create(_certificate, notBefore, notBefore + lifetime, RandomNumberGenerator.GetBytes(16));
        return leaf.ExportCertificatePem() + "\n" + _certificate.ExportCertificatePem();
    }

    public void Dispose() => _certificate.Dispose();
}
