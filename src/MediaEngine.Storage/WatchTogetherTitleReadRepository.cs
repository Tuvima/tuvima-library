using Dapper;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage;

public sealed class WatchTogetherTitleReadRepository(IDatabaseConnection db) : IWatchTogetherTitleReadRepository
{
    public Task<string?> GetTitleAsync(Guid assetId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (assetId == Guid.Empty)
        {
            return Task.FromResult<string?>(null);
        }

        using var connection = db.CreateConnection();
        // The file's own work gives the film or episode name; for a work under a season or a show, the top of that chain gives the show's name.
        var row = connection.QueryFirstOrDefault<TitleRow>(new CommandDefinition(
            """
            -- readiness: one file's display name for an allowed Watch Together announcement
            SELECT
                (SELECT cv.value FROM canonical_values cv
                  WHERE cv.entity_id = w.id AND cv.key IN ('title', 'episode_title') AND NULLIF(cv.value, '') IS NOT NULL
                  ORDER BY CASE cv.key WHEN 'title' THEN 0 ELSE 1 END LIMIT 1) AS Name,
                (SELECT cv.value FROM canonical_values cv
                  WHERE cv.entity_id = COALESCE(gw.id, pw.id) AND cv.key IN ('show_name', 'title') AND NULLIF(cv.value, '') IS NOT NULL
                  ORDER BY CASE cv.key WHEN 'show_name' THEN 0 ELSE 1 END LIMIT 1) AS Show
            FROM media_assets ma
            JOIN editions e ON e.id = ma.edition_id
            JOIN works w ON w.id = e.work_id
            LEFT JOIN works pw ON pw.id = w.parent_work_id
            LEFT JOIN works gw ON gw.id = pw.parent_work_id
            WHERE ma.id = @assetId;
            """,
            new { assetId }, cancellationToken: ct));

        var name = row?.Name?.Trim();
        var show = row?.Show?.Trim();
        var title = string.IsNullOrEmpty(show) || string.IsNullOrEmpty(name) || string.Equals(show, name, StringComparison.OrdinalIgnoreCase)
            ? (string.IsNullOrEmpty(name) ? show : name)
            : $"{show}: {name}";
        return Task.FromResult(string.IsNullOrEmpty(title) ? null : title);
    }

    private sealed class TitleRow
    {
        public string? Name { get; init; }
        public string? Show { get; init; }
    }
}
