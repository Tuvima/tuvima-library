using MediaEngine.Domain.Entities;

namespace MediaEngine.Domain.Contracts;

/// <summary>
/// Defines the contract for persisting user-specific interaction data.
/// Spec: Phase 2 – Interfaces § IUserStateStore.
///
/// Implementations live in the Infrastructure / Storage layer, not here.
/// The Domain Core references only this interface, keeping it storage-independent.
/// </summary>
public interface IUserStateStore
{
    /// <summary>
    /// Retrieves the state for a (user, asset) pair.
    /// Returns <see langword="null"/> when no record exists yet.
    /// </summary>
    Task<UserState?> GetAsync(Guid userId, Guid assetId, CancellationToken ct = default);

    /// <summary>
    /// Persists a <see cref="UserState"/>, inserting or replacing the existing row.
    /// </summary>
    Task SaveAsync(UserState state, CancellationToken ct = default);

    Task<ProgressReplay> ReplayAsync(UserState candidate, Guid deviceId, DateTimeOffset deviceTime,
        long? baseRevision, Func<UserState?, bool>? requiresReview = null, CancellationToken ct = default);

    Task<IReadOnlyList<PendingProgress>> GetPendingAsync(Guid profileId, CancellationToken ct = default);

    Task<bool> ResolveAsync(Guid profileId, Guid assetId, Guid receiptId, long expectedRevision,
        bool useDevice, CancellationToken ct = default);
}

public sealed record ProgressReplay(UserState? Current, bool Pending);

public sealed record PendingProgress(Guid Id, string? DeviceName, UserState Candidate, UserState? Current, bool SameVersion,
    string? CurrentDeviceName = null);
