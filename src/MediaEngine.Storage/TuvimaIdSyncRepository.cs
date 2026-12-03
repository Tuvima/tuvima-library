using System.Globalization;
using Dapper;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage;

/// <summary>
/// The single Tuvima ID sync row (see <see cref="ITuvimaIdSyncRepository"/>). The row follows the link row (it is removed with it) and no write
/// makes it while the server is not linked.
/// </summary>
public sealed class TuvimaIdSyncRepository(IDatabaseConnection db) : ITuvimaIdSyncRepository
{
    private const string EnsureRow =
        """
        INSERT OR IGNORE INTO tuvima_id_sync (id)
        SELECT 1 WHERE EXISTS (SELECT 1 FROM tuvima_id_link WHERE id = 1 AND server_id IS NOT NULL AND dropped_by_tuvima_id_at IS NULL);
        """;

    public Task<TuvimaIdSyncRecord> GetAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = db.CreateConnection();
        var row = connection.QuerySingleOrDefault<Row>(new CommandDefinition(
            """
            SELECT changes_cursor AS ChangesCursor, changes_checked_at AS ChangesCheckedAt, suspended_reason AS SuspendedReason,
                   suspended_at AS SuspendedAt, plan_proof_keys AS PlanProofKeys, plan_proof_keys_fetched_at AS PlanProofKeysFetchedAt,
                   plan_checked_at AS PlanCheckedAt, plan_refresh_requested AS PlanRefreshRequested, plan_proof_rejected_at AS PlanProofRejectedAt
              FROM tuvima_id_sync
             WHERE id = 1;
            """,
            cancellationToken: ct));
        return Task.FromResult(row is null
            ? TuvimaIdSyncRecord.Empty
            : new TuvimaIdSyncRecord(
                row.ChangesCursor, Parse(row.ChangesCheckedAt), row.SuspendedReason, Parse(row.SuspendedAt), row.PlanProofKeys,
                Parse(row.PlanProofKeysFetchedAt), Parse(row.PlanCheckedAt), row.PlanRefreshRequested != 0, Parse(row.PlanProofRejectedAt)));
    }

    public Task SaveChangesCursorAsync(string cursor, DateTimeOffset checkedAt, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cursor);
        return Update("changes_cursor = @cursor, changes_checked_at = @at", new { cursor, at = Text(checkedAt) }, ct);
    }

    public Task SetSuspendedAsync(string? reason, DateTimeOffset at, CancellationToken ct = default) =>
        Update(
            "suspended_reason = @reason, suspended_at = @at",
            new { reason, at = reason is null ? null : Text(at) },
            ct);

    public Task SavePlanProofKeysAsync(string keysJson, DateTimeOffset fetchedAt, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keysJson);
        return Update("plan_proof_keys = @keys, plan_proof_keys_fetched_at = @at", new { keys = keysJson, at = Text(fetchedAt) }, ct);
    }

    public Task SavePlanCheckedAsync(DateTimeOffset at, CancellationToken ct = default) =>
        Update("plan_checked_at = @at, plan_refresh_requested = 0, plan_proof_rejected_at = NULL", new { at = Text(at) }, ct);

    public Task RequestPlanRefreshAsync(CancellationToken ct = default) => Update("plan_refresh_requested = 1", new { }, ct);

    public Task MarkPlanProofRejectedAsync(DateTimeOffset at, CancellationToken ct = default) =>
        Update("plan_proof_rejected_at = @at", new { at = Text(at) }, ct);

    public Task SaveServerNameAsync(string name, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return db.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            connection.Execute(new CommandDefinition(
                "UPDATE tuvima_id_link SET server_name = @name WHERE id = 1 AND server_id IS NOT NULL AND dropped_by_tuvima_id_at IS NULL;",
                new { name }, transaction, cancellationToken: token));
        }, ct);
    }

    /// <summary>Runs one update of the sync row, making the row first when the server is linked and it does not exist yet.</summary>
    private Task Update(string assignments, object parameters, CancellationToken ct) =>
        db.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            connection.Execute(new CommandDefinition(EnsureRow, transaction: transaction, cancellationToken: token));
            connection.Execute(new CommandDefinition($"UPDATE tuvima_id_sync SET {assignments} WHERE id = 1;", parameters, transaction, cancellationToken: token));
        }, ct);

    private static string Text(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset? Parse(string? text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value) ? value : null;

    private sealed class Row
    {
        public string? ChangesCursor { get; set; }
        public string? ChangesCheckedAt { get; set; }
        public string? SuspendedReason { get; set; }
        public string? SuspendedAt { get; set; }
        public string? PlanProofKeys { get; set; }
        public string? PlanProofKeysFetchedAt { get; set; }
        public string? PlanCheckedAt { get; set; }
        public long PlanRefreshRequested { get; set; }
        public string? PlanProofRejectedAt { get; set; }
    }
}
