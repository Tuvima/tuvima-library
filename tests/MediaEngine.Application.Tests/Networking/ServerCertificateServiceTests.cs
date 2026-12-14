using MediaEngine.Application.Networking;
using MediaEngine.Domain.Services.ServerCertificates;

namespace MediaEngine.Application.Tests;

public sealed class ServerCertificateServiceTests : IDisposable
{
    private const string Host = "k7x2m9q4tz.library.tuvima.app";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"tuvima-cert-service-{Guid.NewGuid():N}");
    private readonly ManualTime _time = new();

    [Fact]
    public async Task Ensure_OrdersACertificateFromTheStandIn_AndInstallsIt()
    {
        using var source = new StandInCertificateSource(_time);
        var service = new ServerCertificateService(new ServerCertificateStore(_folder), source, _time);

        var outcome = await service.EnsureAsync(Host, CancellationToken.None);

        Assert.Null(outcome.Failure);
        Assert.Equal(ServerCertificateState.Ready, outcome.Status.State);
        Assert.Equal(Host, outcome.Status.Hostname);
    }

    [Fact]
    public async Task Ensure_DoesNothingWhileTheCertificateIsFreshAndRenewsWhenAThirdOfItsLifeIsLeft()
    {
        using var source = new StandInCertificateSource(_time, TimeSpan.FromDays(45));
        var counting = new CountingSource(source);
        var service = new ServerCertificateService(new ServerCertificateStore(_folder), counting, _time);
        await service.EnsureAsync(Host, CancellationToken.None);

        _time.Advance(TimeSpan.FromDays(29));
        await service.EnsureAsync(Host, CancellationToken.None);
        Assert.Equal(1, counting.Orders);

        _time.Advance(TimeSpan.FromDays(2));
        var outcome = await service.EnsureAsync(Host, CancellationToken.None);
        Assert.Equal(2, counting.Orders);
        Assert.Equal(ServerCertificateState.Ready, outcome.Status.State);
        Assert.False(outcome.Status.RenewalDue(_time.GetUtcNow()));
    }

    [Fact]
    public async Task Ensure_SaysPlainlyThatTuvimasCertificatesAreNotAvailableYet_AndKeepsAnyCertificateItHas()
    {
        var service = new ServerCertificateService(new ServerCertificateStore(_folder), new UnavailableCertificateSource(), _time);

        var outcome = await service.EnsureAsync(Host, CancellationToken.None);

        Assert.Equal(UnavailableCertificateSource.Reason, outcome.Failure);
        Assert.NotEqual(ServerCertificateState.Ready, outcome.Status.State);
    }

    [Fact]
    public async Task Ensure_ReportsACertificateThatDoesNotMatchTheRequest_InsteadOfInstallingIt()
    {
        using var source = new StandInCertificateSource(_time);
        var service = new ServerCertificateService(new ServerCertificateStore(_folder), new WrongNameSource(source), _time);

        var outcome = await service.EnsureAsync(Host, CancellationToken.None);

        Assert.NotNull(outcome.Failure);
        Assert.NotEqual(ServerCertificateState.Ready, outcome.Status.State);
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
        private DateTimeOffset _now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed class CountingSource(ICertificateSource inner) : ICertificateSource
    {
        public int Orders { get; private set; }

        public bool IsAvailable => inner.IsAvailable;

        public Task<CertificateOrderResult> OrderAsync(string hostname, string signingRequestPem, CancellationToken ct)
        {
            Orders++;
            return inner.OrderAsync(hostname, signingRequestPem, ct);
        }

        public Task<CertificateOrderResult> GetOrderAsync(string hostname, CancellationToken ct) => inner.GetOrderAsync(hostname, ct);
    }

    private sealed class WrongNameSource(ICertificateSource inner) : ICertificateSource
    {
        public bool IsAvailable => inner.IsAvailable;

        public Task<CertificateOrderResult> OrderAsync(string hostname, string signingRequestPem, CancellationToken ct) =>
            inner.OrderAsync("someone-else.library.tuvima.app", signingRequestPem, ct);

        public Task<CertificateOrderResult> GetOrderAsync(string hostname, CancellationToken ct) => inner.GetOrderAsync(hostname, ct);
    }
}
