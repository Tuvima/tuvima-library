namespace MediaEngine.Application.Networking;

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

    /// <summary>
    /// The server's own address as Tuvima ID assigned it, or null when none is known. Tuvima's real service always has one once the
    /// server is linked; the stand-in and the unavailable source have none.
    /// </summary>
    Task<string?> GetAssignedHostnameAsync(CancellationToken ct) => Task.FromResult<string?>(null);

    /// <summary>Sends the signing request for <paramref name="hostname"/> (the server's own address).</summary>
    Task<CertificateOrderResult> OrderAsync(string hostname, string signingRequestPem, CancellationToken ct);

    /// <summary>Asks how an order already sent is getting on.</summary>
    Task<CertificateOrderResult> GetOrderAsync(string hostname, CancellationToken ct);
}
