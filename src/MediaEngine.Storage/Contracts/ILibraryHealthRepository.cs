using MediaEngine.Contracts.Review;

namespace MediaEngine.Storage.Contracts;

public interface ILibraryHealthRepository
{
    Task<HealthReview> ReviewAsync(int page, int historyPage, CancellationToken ct);
    Task<IReadOnlyList<HealthReceipt>> ApplyAsync(HealthBatch batch, CancellationToken ct);
    Task<IReadOnlyList<HealthReceipt>> UndoAsync(HealthUndo undo, CancellationToken ct);
}

public sealed class HealthConflictException() : Exception("Review the latest values before changing these fields.");
