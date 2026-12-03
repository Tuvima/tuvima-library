namespace MediaEngine.Application.Backups;

/// <summary>One sealed backup held by Tuvima Cloud. Date and size only (spec tuvima-cloud-backup D8): Tuvima cannot see inside, so nothing else is listed.</summary>
public sealed record TuvimaCloudBackup(string Name, DateTimeOffset CreatedAt, long SizeBytes);

/// <summary>Why Tuvima Cloud refused or could not do something. Each has a plain message for the person (<see cref="TuvimaCloudException.Message"/>).</summary>
public enum TuvimaCloudFailure
{
    /// <summary>Tuvima could not be reached (offline, the service is down, or it is not available yet).</summary>
    Unreachable,

    /// <summary>The account's plan does not include <c>cloud_backup</c>.</summary>
    PlanRequired,

    /// <summary>The plan paused past its grace period; backups are kept for a while but cannot be used (D10).</summary>
    Lapsed,

    /// <summary>The sealed backup is larger than one backup may be.</summary>
    BackupTooLarge,

    /// <summary>Adding it would take the account past its total.</summary>
    AccountFull,

    NotFound,
}

/// <summary>Tuvima Cloud could not do what it was asked. The message is plain words for the person and holds no secrets.</summary>
public sealed class TuvimaCloudException(TuvimaCloudFailure failure, string message, Exception? inner = null) : Exception(message, inner)
{
    public const string UnreachableMessage = "Tuvima Cloud can't be reached right now.";

    public TuvimaCloudFailure Failure { get; } = failure;

    public static TuvimaCloudException Unreachable(Exception? inner = null) => new(TuvimaCloudFailure.Unreachable, UnreachableMessage, inner);
}

/// <summary>
/// Tuvima ID's per-account sealed storage, as the Library needs it (spec tuvima-cloud-backup section 5, handoff 2026-12-02). Tuvima's side is not built
/// yet, so this is the contract the Library codes against: <c>engineering/contracts/tuvima-cloud-backup-storage.md</c> describes it for Tuvima. The store
/// belongs to the signed-in Tuvima ID account, not to a server, and it only ever holds sealed bytes. It enforces the keep-last-N rule, the per-backup and
/// per-account size limits, the plan check and the lapse rule itself; the Library checks the limits first so the person gets a plain message.
/// Every method throws <see cref="TuvimaCloudException"/> for a refusal and nothing else for a normal failure.
/// </summary>
public interface ITuvimaCloudBackupStore
{
    /// <summary>The account's backups, newest first.</summary>
    Task<IReadOnlyList<TuvimaCloudBackup>> ListAsync(CancellationToken ct);

    /// <summary>
    /// Stores one sealed backup. It never removes anything older: the oldest is replaced only when the Library confirms this copy with
    /// <see cref="ConfirmAsync"/>, so a copy that arrived damaged can never cost the person an older good one. The per-backup and per-account limits are
    /// checked here (the account total counts the copies a confirm would replace as already gone). A name that is already held is overwritten.
    /// </summary>
    Task<TuvimaCloudBackup> PutAsync(string name, DateTimeOffset createdAt, byte[] sealedBackup, CancellationToken ct);

    /// <summary>
    /// The Library checked the stored copy (size and hash) and it is good: the account now keeps the "keep last" number, replacing the oldest. The
    /// confirmed copy is never one of those removed, even when another copy carries a later date (a clock that ran ahead).
    /// </summary>
    Task ConfirmAsync(string name, CancellationToken ct);

    Task<byte[]> GetAsync(string name, CancellationToken ct);

    Task DeleteAsync(string name, CancellationToken ct);
}

/// <summary>The plan features Library asks about. The names are the ones in the plan proof.</summary>
public static class TuvimaPlanFeatureNames
{
    public const string CloudBackup = "cloud_backup";
}

/// <summary>
/// What the signed-in Tuvima ID account's plan includes (spec tuvima-cloud-backup D1). The plan proof itself is read by the Tuvima ID sign-in work
/// (spec tuvima-id-sign-in); this is the narrow question the backup needs answered. Until that lands the only implementation is
/// <see cref="StandInTuvimaPlanFeatures"/>.
/// </summary>
public interface ITuvimaPlanFeatures
{
    Task<bool> HasFeatureAsync(string feature, CancellationToken ct);
}
