namespace MediaEngine.Domain.Contracts;

/// <summary>
/// The one stored fact about Tuvima ID (spec tuvima-id-sign-in, ID-WP1): this installation's random id, and once the owner has linked, which
/// server record on Tuvima ID this is. The server's private key is never here: it lives in the encrypted keys store and travels only in the
/// sealed keys bundle of a backup (spec A13). <see cref="HostnameLabel"/> is the server's hidden Tuvima address (spec A12); nothing but an
/// invitation helper may ever show it.
/// </summary>
public sealed record TuvimaIdLinkRecord(
    string InstallationId,
    string? ServerId,
    string? ClientId,
    string? ServerName,
    string? HostnameLabel,
    string? PlanProof,
    DateTimeOffset? PlanProofFetchedAt,
    string? KeyThumbprint,
    DateTimeOffset? LinkedAt,
    DateTimeOffset CreatedAt)
{
    /// <summary>True once Tuvima ID has registered this server (a server id and a client id are held).</summary>
    public bool IsLinked => !string.IsNullOrEmpty(ServerId) && !string.IsNullOrEmpty(ClientId);
}

/// <summary>What <see cref="ITuvimaIdLinkRepository.SaveLinkAsync"/> stores when Tuvima ID accepts the server.</summary>
public sealed record TuvimaIdLinkDetails(
    string ServerId,
    string ClientId,
    string ServerName,
    string? HostnameLabel,
    string? PlanProof,
    string KeyThumbprint,
    DateTimeOffset LinkedAt);

public interface ITuvimaIdLinkRepository
{
    /// <summary>The single record, or null when the owner has never started linking (or the server was unlinked).</summary>
    Task<TuvimaIdLinkRecord?> GetAsync(CancellationToken ct = default);

    /// <summary>Creates the record with this installation id when there is none; returns what is stored either way.</summary>
    Task<TuvimaIdLinkRecord> EnsureInstallationAsync(string installationId, DateTimeOffset now, CancellationToken ct = default);

    /// <summary>Stores the link. Throws <see cref="InvalidOperationException"/> when no installation record exists.</summary>
    Task SaveLinkAsync(TuvimaIdLinkDetails details, CancellationToken ct = default);

    /// <summary>Keeps the proof exactly as Tuvima ID sent it (checked and used by later packets).</summary>
    Task SavePlanProofAsync(string planProof, DateTimeOffset fetchedAt, CancellationToken ct = default);

    /// <summary>Remembers which public key is current after a key rotation.</summary>
    Task SaveKeyThumbprintAsync(string keyThumbprint, CancellationToken ct = default);

    /// <summary>Removes the record (link and installation id). Does nothing when there is none.</summary>
    Task ClearAsync(CancellationToken ct = default);
}
