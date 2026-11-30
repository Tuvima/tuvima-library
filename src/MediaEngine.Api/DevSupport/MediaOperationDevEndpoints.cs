using Dapper;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Api.DevSupport;

/// <summary>
/// Development-only hook for checking that a task whose worker died is handed back while the Engine keeps running
/// (health pass WP1, Local check L1).
///
///   POST /dev/media-operations/{id}/abandon  — make a claimed task look as if its worker died
/// </summary>
public static class MediaOperationDevEndpoints
{
    public static void MapMediaOperationDevEndpoints(this WebApplication app)
    {
        var group = app.MapDevelopmentGroup();

        group.MapPost("/media-operations/{id:guid}/abandon", AbandonAsync)
            .WithSummary("Make a task a worker has claimed look abandoned: its lease has run out and its worker stopped reporting. The Engine's rescue then hands it back within a few minutes. Use it on work that is idle or stuck; a worker that is still reporting progress keeps its task.");
    }

    private static async Task<IResult> AbandonAsync(
        Guid id,
        IMediaOperationRepository operations,
        IDatabaseConnection db,
        CancellationToken ct)
    {
        var operation = await operations.GetByIdAsync(id, ct);
        if (operation is null)
        {
            return Results.NotFound(new { message = "No media operation has that id." });
        }

        var now = DateTimeOffset.UtcNow;
        using var conn = db.CreateConnection();
        var changed = conn.Execute("""
            UPDATE media_operations
            SET lease_expires_at = @leaseExpiresAt,
                heartbeat_at = @heartbeatAt,
                updated_at = @now
            WHERE id = @id
              AND status IN ('leased','running')
              AND lease_owner IS NOT NULL;
            """,
            new
            {
                id,
                leaseExpiresAt = now.AddSeconds(-1).ToString("O"),
                heartbeatAt = now.AddHours(-1).ToString("O"),
                now = now.ToString("O"),
            });

        return changed > 0
            ? Results.Ok(new { id, abandoned = true, message = "The task now looks abandoned; the rescue hands it back within one rescue interval." })
            : Results.Conflict(new { id, abandoned = false, message = $"The task is {operation.Status} and is not claimed by a worker, so there is nothing to abandon." });
    }
}
