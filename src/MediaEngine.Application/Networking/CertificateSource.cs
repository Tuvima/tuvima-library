using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MediaEngine.Domain.Services.ServerCertificates;

namespace MediaEngine.Application.Networking;

public enum CertificateOrderState
{
    Pending,
    Ready,
    Failed,
}

/// <summary>
/// The answer to a certificate order, in the shape Tuvima ID's certificate calls use (contract section 8): ready with a chain,
/// pending with a time to ask again, or failed with a plain reason.
/// </summary>
public sealed record CertificateOrderResult(
    CertificateOrderState State,
    string? ChainPem = null,
    DateTimeOffset? NotAfter = null,
    TimeSpan? RetryAfter = null,
    string? Reason = null);

/// <summary>
/// Where the server's certificate comes from. Tuvima ID orders it from the signing request Library makes (the key never leaves
/// home); Library carries no certificate-ordering code of its own. Tuvima's side is not built yet, so until it ships the
/// shipped source says so plainly and tests and development use <see cref="StandInCertificateSource"/>.
/// </summary>
public interface ICertificateSource
{
    /// <summary>False until Tuvima's certificate service exists; the door then says the secure connection is not available yet.</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// A made-up address to order for when the server has none yet. Only a stand-in has one; Tuvima's real service always orders
    /// for the server's own address.
    /// </summary>
    string? TestHostname => null;

    /// <summary>Sends the signing request for <paramref name="hostname"/> (the server's own address).</summary>
    Task<CertificateOrderResult> OrderAsync(string hostname, string signingRequestPem, CancellationToken ct);

    /// <summary>Asks how an order already sent is getting on.</summary>
    Task<CertificateOrderResult> GetOrderAsync(string hostname, CancellationToken ct);
}

/// <summary>What ships until Tuvima's certificate service exists: every order is answered with a plain "not available yet".</summary>
public sealed class UnavailableCertificateSource : ICertificateSource
{
    public const string Reason = "Tuvima's secure address and certificate are not available yet.";

    public bool IsAvailable => false;

    public Task<CertificateOrderResult> OrderAsync(string hostname, string signingRequestPem, CancellationToken ct) =>
        Task.FromResult(new CertificateOrderResult(CertificateOrderState.Failed, Reason: Reason));

    public Task<CertificateOrderResult> GetOrderAsync(string hostname, CancellationToken ct) =>
        Task.FromResult(new CertificateOrderResult(CertificateOrderState.Failed, Reason: Reason));
}

/// <summary>
/// A stand-in for Tuvima ID's certificate service (self-hosted apps contract, section 8): it signs the request with a throwaway
/// authority made in memory and hands back the chain at once. The certificate is not trusted by any browser; it exists so the
/// secure connection can be built and tested before Tuvima's side exists.
/// </summary>
public sealed class StandInCertificateSource : ICertificateSource, IDisposable
{
    private readonly TimeProvider _time;
    private readonly TimeSpan _lifetime;
    private readonly X509Certificate2 _authority;
    private string? _lastChain;
    private DateTimeOffset? _lastNotAfter;

    public StandInCertificateSource(TimeProvider? time = null, TimeSpan? lifetime = null)
    {
        _time = time ?? TimeProvider.System;
        _lifetime = lifetime ?? TimeSpan.FromDays(30);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Tuvima Library stand-in authority", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        var now = _time.GetUtcNow();
        using var created = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(1));
        _authority = X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), null);
    }

    public bool IsAvailable => true;

    public string? TestHostname => "library.test";

    /// <summary>The stand-in authority's certificate, for tests that want to trust it.</summary>
    public X509Certificate2 Authority => _authority;

    public Task<CertificateOrderResult> OrderAsync(string hostname, string signingRequestPem, CancellationToken ct)
    {
        try
        {
            var request = CertificateRequest.LoadSigningRequestPem(signingRequestPem, HashAlgorithmName.SHA256);
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName(hostname);
            request.CertificateExtensions.Add(names.Build());
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));

            var now = _time.GetUtcNow();
            var notAfter = now + _lifetime;
            using var leaf = request.Create(_authority, now.AddMinutes(-1), notAfter, RandomNumberGenerator.GetBytes(16));
            _lastChain = leaf.ExportCertificatePem() + Environment.NewLine + _authority.ExportCertificatePem();
            _lastNotAfter = notAfter;
            return Task.FromResult(new CertificateOrderResult(CertificateOrderState.Ready, _lastChain, notAfter));
        }
        catch (CryptographicException ex)
        {
            return Task.FromResult(new CertificateOrderResult(CertificateOrderState.Failed, Reason: $"The request could not be signed: {ex.Message}"));
        }
    }

    public Task<CertificateOrderResult> GetOrderAsync(string hostname, CancellationToken ct) =>
        Task.FromResult(_lastChain is null
            ? new CertificateOrderResult(CertificateOrderState.Failed, Reason: "No order was made.")
            : new CertificateOrderResult(CertificateOrderState.Ready, _lastChain, _lastNotAfter));

    public void Dispose() => _authority.Dispose();
}

/// <summary>What asking for a certificate came to, in words the Remote access card can show.</summary>
public sealed record ServerCertificateOutcome(ServerCertificateStatus Status, string? Failure, TimeSpan? RetryAfter);

/// <summary>
/// Gets the server a certificate and keeps it fresh: makes the key and signing request at home, asks the
/// <see cref="ICertificateSource"/> to order it, and installs what comes back. Renewal starts when a third of the life is left.
/// </summary>
public sealed class ServerCertificateService
{
    private readonly ServerCertificateStore _store;
    private readonly ICertificateSource _source;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ServerCertificateService(ServerCertificateStore store, ICertificateSource source, TimeProvider time)
    {
        _store = store;
        _source = source;
        _time = time;
    }

    public ServerCertificateStatus GetStatus() => _store.GetStatus(_time.GetUtcNow());

    /// <summary>
    /// Orders a certificate for <paramref name="hostname"/> unless the installed one covers it and is not yet due for renewal.
    /// Any installed certificate keeps serving until it is replaced.
    /// </summary>
    public async Task<ServerCertificateOutcome> EnsureAsync(string hostname, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var now = _time.GetUtcNow();
            var status = _store.GetStatus(now);
            var sameName = string.Equals(status.Hostname, hostname.Trim().TrimEnd('.'), StringComparison.OrdinalIgnoreCase);
            if (status.State is ServerCertificateState.Ready && sameName && !status.RenewalDue(now))
            {
                return new ServerCertificateOutcome(status, null, null);
            }

            CertificateOrderResult order;
            if (status.State is ServerCertificateState.Pending && sameName)
            {
                order = await _source.GetOrderAsync(hostname, ct);
            }
            else
            {
                var request = _store.CreateSigningRequest(hostname);
                order = await _source.OrderAsync(hostname, request, ct);
            }

            return order.State switch
            {
                CertificateOrderState.Ready when !string.IsNullOrWhiteSpace(order.ChainPem) =>
                    InstallOrReport(order, now),
                CertificateOrderState.Pending => new ServerCertificateOutcome(_store.GetStatus(now), null, order.RetryAfter),
                _ => new ServerCertificateOutcome(_store.GetStatus(now), order.Reason ?? "The certificate could not be ordered.", order.RetryAfter),
            };
        }
        finally
        {
            _gate.Release();
        }
    }

    private ServerCertificateOutcome InstallOrReport(CertificateOrderResult order, DateTimeOffset now)
    {
        try
        {
            return new ServerCertificateOutcome(_store.InstallChain(order.ChainPem!, now), null, null);
        }
        catch (InvalidDataException ex)
        {
            return new ServerCertificateOutcome(_store.GetStatus(now), ex.Message, order.RetryAfter);
        }
    }
}
