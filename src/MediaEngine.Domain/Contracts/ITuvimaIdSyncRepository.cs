namespace MediaEngine.Domain.Contracts;

/// <summary>
/// What this server has learned from Tuvima ID since linking (spec tuvima-id-sign-in, ID-WP5): its place in the changes feed, a suspension, the
/// plan proof key list and when a plan proof last passed its checks. All fields are empty/false when nothing has been learned yet.
/// <see cref="LatestTimeSeenAt"/> is the latest moment this server has ever seen (it only moves forward), so a clock set back cannot undo what time already did.
/// </summary>
public sealed record TuvimaIdSyncRecord(
    string? ChangesCursor,
    DateTimeOffset? ChangesCheckedAt,
    string? SuspendedReason,
    DateTimeOffset? SuspendedAt,
    string? PlanProofKeys,
    DateTimeOffset? PlanProofKeysFetchedAt,
    DateTimeOffset? PlanCheckedAt,
    bool PlanRefreshRequested,
    DateTimeOffset? PlanProofRejectedAt,
    DateTimeOffset? LatestTimeSeenAt = null)
{
    public static TuvimaIdSyncRecord Empty { get; } = new(null, null, null, null, null, null, null, false, null, null);
}

/// <summary>
/// The one row of Tuvima ID facts kept beside the link. Every write does nothing when the server is not linked, so a late answer can never
/// bring a link back or leave facts behind after an unlink.
/// </summary>
public interface ITuvimaIdSyncRepository
{
    /// <summary>The row, or <see cref="TuvimaIdSyncRecord.Empty"/> when there is none.</summary>
    Task<TuvimaIdSyncRecord> GetAsync(CancellationToken ct = default);

    /// <summary>Saves where the changes feed has been read up to, and when.</summary>
    Task SaveChangesCursorAsync(string cursor, DateTimeOffset checkedAt, CancellationToken ct = default);

    /// <summary>Sets (reason given) or clears (null) the suspension.</summary>
    Task SetSuspendedAsync(string? reason, DateTimeOffset at, CancellationToken ct = default);

    /// <summary>Keeps the plan proof key list exactly as Tuvima ID published it.</summary>
    Task SavePlanProofKeysAsync(string keysJson, DateTimeOffset fetchedAt, CancellationToken ct = default);

    /// <summary>A plan proof passed every check: notes when, and clears the refresh request and any earlier rejection.</summary>
    Task SavePlanCheckedAsync(DateTimeOffset at, CancellationToken ct = default);

    /// <summary>Asks for a new plan proof as soon as the one-a-minute limit allows (a <c>plan_changed</c> change). Survives a restart.</summary>
    Task RequestPlanRefreshAsync(CancellationToken ct = default);

    /// <summary>A fetched plan proof failed a check: the plan reads as unknown until a good one arrives.</summary>
    Task MarkPlanProofRejectedAsync(DateTimeOffset at, CancellationToken ct = default);

    /// <summary>
    /// Notes that <paramref name="at"/> has been seen: the stored latest time seen becomes the larger of itself and <paramref name="at"/>, never smaller.
    /// Every other write that carries a time does the same with it.
    /// </summary>
    Task NoteTimeSeenAsync(DateTimeOffset at, CancellationToken ct = default);

    /// <summary>Updates the server name held in the link record (a <c>server_renamed</c> change).</summary>
    Task SaveServerNameAsync(string name, CancellationToken ct = default);
}
