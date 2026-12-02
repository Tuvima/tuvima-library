namespace MediaEngine.Domain.Contracts;

/// <summary>
/// The one stored fact about Tuvima ID (spec tuvima-id-sign-in, ID-WP1): this installation's random id, and once the owner has linked, which
/// server record on Tuvima ID this is. The server's private key is never here: it lives in the encrypted keys store and travels only in the
/// sealed keys bundle of a backup (spec A13). <see cref="Hostname"/> is the server's hidden Tuvima address (spec A12); nothing but an
/// invitation helper may ever show it.
/// </summary>
public sealed record TuvimaIdLinkRecord(
    string InstallationId,
    string? ServerId,
    string? ClientId,
    string? ServerName,
    string? Hostname,
    string? PlanProof,
    DateTimeOffset? PlanProofFetchedAt,
    string? KeyThumbprint,
    DateTimeOffset? LinkedAt,
    DateTimeOffset? DroppedByTuvimaIdAt,
    DateTimeOffset CreatedAt)
{
    /// <summary>True once Tuvima ID has registered this server (a server id and a client id are held) and has not since let go of it.</summary>
    public bool IsLinked => !string.IsNullOrEmpty(ServerId) && !string.IsNullOrEmpty(ClientId) && DroppedByTuvimaIdAt is null;
}

/// <summary>
/// What <see cref="ITuvimaIdLinkRepository.SaveLinkAsync"/> stores when Tuvima ID accepts the server. <paramref name="InstallationIdIfMissing"/>
/// makes the installation record in the same write when none exists, so a link is never half saved.
/// </summary>
public sealed record TuvimaIdLinkDetails(
    string ServerId,
    string ClientId,
    string ServerName,
    string? Hostname,
    string? PlanProof,
    string KeyThumbprint,
    DateTimeOffset LinkedAt,
    string? InstallationIdIfMissing = null);

public interface ITuvimaIdLinkRepository
{
    /// <summary>The single record, or null when the owner has never started linking (or the server was unlinked).</summary>
    Task<TuvimaIdLinkRecord?> GetAsync(CancellationToken ct = default);

    /// <summary>Creates the record with this installation id when there is none; returns what is stored either way.</summary>
    Task<TuvimaIdLinkRecord> EnsureInstallationAsync(string installationId, DateTimeOffset now, CancellationToken ct = default);

    /// <summary>Stores the link in one write. Throws <see cref="InvalidOperationException"/> when no installation record exists and none was given to make.</summary>
    Task SaveLinkAsync(TuvimaIdLinkDetails details, CancellationToken ct = default);

    /// <summary>Keeps the proof exactly as Tuvima ID sent it (checked and used by later packets).</summary>
    Task SavePlanProofAsync(string planProof, DateTimeOffset fetchedAt, CancellationToken ct = default);

    /// <summary>Remembers which public key is current after a key rotation.</summary>
    Task SaveKeyThumbprintAsync(string keyThumbprint, CancellationToken ct = default);

    /// <summary>Notes that Tuvima ID let go of the server (an <c>invalid_client</c> answer). The record is kept; the server then reads as not linked. Does nothing when not linked.</summary>
    Task MarkDroppedByTuvimaIdAsync(DateTimeOffset at, CancellationToken ct = default);

    /// <summary>Removes the record (link and installation id). Does nothing when there is none.</summary>
    Task ClearAsync(CancellationToken ct = default);
}
