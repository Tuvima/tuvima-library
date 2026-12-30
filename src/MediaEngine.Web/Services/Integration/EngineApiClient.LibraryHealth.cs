using MediaEngine.Contracts.Review;

namespace MediaEngine.Web.Services.Integration;

public partial interface IEngineApiClient
{
    Task<HealthReview?> ReviewHealthAsync(int page, int historyPage, CancellationToken ct = default);
    Task<HealthReceipt[]?> ApplyRepairsAsync(HealthBatch batch, CancellationToken ct = default);
    Task<HealthReceipt[]?> UndoRepairsAsync(HealthUndo undo, CancellationToken ct = default);
}

public sealed partial class EngineApiClient
{
    public Task<HealthReview?> ReviewHealthAsync(int page, int historyPage, CancellationToken ct = default) =>
        GetAsync<HealthReview>("GET /review/health",
            FormattableString.Invariant($"/review/health?page={page}&historyPage={historyPage}"), ct: ct);

    public Task<HealthReceipt[]?> ApplyRepairsAsync(HealthBatch batch, CancellationToken ct = default) =>
        PostAsync<HealthBatch, HealthReceipt[]>("POST /review/health/apply", "/review/health/apply", batch, ct: ct);

    public Task<HealthReceipt[]?> UndoRepairsAsync(HealthUndo undo, CancellationToken ct = default) =>
        PostAsync<HealthUndo, HealthReceipt[]>("POST /review/health/undo", "/review/health/undo", undo, ct: ct);
}
