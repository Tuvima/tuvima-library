using System.Data;
using Dapper;

namespace MediaEngine.Storage.Details;

public sealed record AudiobookAssetRow
{
    public string? InspectionJson { get; init; }
    public Guid WorkId { get; init; }
    public Guid AssetId { get; init; }
    public string Title { get; init; } = string.Empty;
    public string? Author { get; init; }
    public string? Narrator { get; init; }
    public string? DurationSecondsValue { get; init; }
    public string? Duration { get; init; }
}

public sealed class AudiobookResumeRow
{
    public int SourceRank { get; init; }
    public double? PositionSeconds { get; init; }
    public double? DurationSeconds { get; init; }
    public double? ProgressPct { get; init; }
    public string? LastAccessed { get; init; }
    public string? ExtendedProperties { get; init; }
}

/// <summary>Read blueprints for the detail pages.</summary>
public static class DetailMediaGroupReadRepository
{
    /// <summary>The files of an audiobook (and of its parts) with their names, narrator and length.</summary>
    public static Task<IEnumerable<AudiobookAssetRow>> QueryAudiobookAssetRowsAsync(IDbConnection conn, Guid workId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<AudiobookAssetRow>>(conn.Query<AudiobookAssetRow>(new CommandDefinition(
            """
            -- readiness: detail page of one item opened by id
            SELECT @workId AS WorkId,
                   ma.id AS AssetId,
                   (SELECT metadata_json FROM playback_inspection_cache WHERE asset_id = ma.id AND source_hash = ma.content_hash LIMIT 1) AS InspectionJson,
                   COALESCE(
                       MAX(CASE WHEN acv.key = 'track_title' THEN acv.value END),
                       MAX(CASE WHEN wcv.key = 'title' THEN wcv.value END),
                       MAX(CASE WHEN acv.key = 'title' THEN acv.value END),
                       'Full audiobook'
                   ) AS Title,
                   COALESCE(
                       (SELECT value FROM canonical_value_arrays WHERE entity_id = w.id AND key IN ('author', 'creator') ORDER BY ordinal LIMIT 1),
                       (SELECT value FROM canonical_value_arrays WHERE entity_id = ma.id AND key IN ('author', 'creator') ORDER BY ordinal LIMIT 1)
                   ) AS Author,
                   COALESCE(
                       (SELECT value FROM canonical_value_arrays WHERE entity_id = w.id AND key = 'narrator' ORDER BY ordinal LIMIT 1),
                       (SELECT value FROM canonical_value_arrays WHERE entity_id = ma.id AND key = 'narrator' ORDER BY ordinal LIMIT 1)
                   ) AS Narrator,
                   COALESCE(
                       MAX(CASE WHEN acv.key IN ('duration_seconds', 'duration_sec') THEN acv.value END),
                       MAX(CASE WHEN wcv.key IN ('duration_seconds', 'duration_sec') THEN wcv.value END)
                   ) AS DurationSecondsValue,
                   COALESCE(
                       MAX(CASE WHEN wcv.key = 'duration' THEN wcv.value END),
                       MAX(CASE WHEN acv.key = 'duration' THEN acv.value END),
                       MAX(CASE WHEN wcv.key = 'runtime' THEN wcv.value END),
                       MAX(CASE WHEN acv.key = 'runtime' THEN acv.value END)
                   ) AS Duration
            FROM works w
            INNER JOIN editions e ON e.work_id = w.id
            INNER JOIN media_assets ma ON ma.edition_id = e.id
            LEFT JOIN canonical_values wcv ON wcv.entity_id = w.id
            LEFT JOIN canonical_values acv ON acv.entity_id = ma.id
            WHERE (w.id = @workId OR w.parent_work_id = @workId)
              AND LOWER(w.media_type) IN ('audiobook', 'audiobooks', 'audio')
            GROUP BY w.id, ma.id
            ORDER BY COALESCE(w.ordinal_sort, w.ordinal, 2147483647),
                     CAST(MAX(CASE WHEN acv.key = 'audiobook_part_number' THEN acv.value END) AS INTEGER), ma.file_path_root;
            """,
            new { workId },
            cancellationToken: ct)));
    }

    /// <summary>Where a listener stopped in one audiobook file: the active segment, the history and the saved state, best source first.</summary>
    public static Task<IEnumerable<AudiobookResumeRow>> QueryAudiobookResumeRowsAsync(IDbConnection conn, Guid workId, Guid assetId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<AudiobookResumeRow>>(conn.Query<AudiobookResumeRow>(new CommandDefinition(
            """
            SELECT 0 AS SourceRank,
                   last_position_seconds AS PositionSeconds,
                   duration_seconds AS DurationSeconds,
                   CASE WHEN duration_seconds IS NOT NULL AND duration_seconds > 0 THEN (last_position_seconds / duration_seconds) * 100.0 ELSE NULL END AS ProgressPct,
                   last_heartbeat_at AS LastAccessed,
                   NULL AS ExtendedProperties
            FROM audiobook_listen_active_segments
            WHERE work_id = @workId
              AND asset_id = @assetId
            UNION ALL
            SELECT 1 AS SourceRank,
                   position_seconds AS PositionSeconds,
                   duration_seconds AS DurationSeconds,
                   progress_pct AS ProgressPct,
                   ended_at AS LastAccessed,
                   NULL AS ExtendedProperties
            FROM audiobook_listen_history
            WHERE work_id = @workId
              AND asset_id = @assetId
            UNION ALL
            SELECT 2 AS SourceRank,
                   NULL AS PositionSeconds,
                   NULL AS DurationSeconds,
                   progress_pct AS ProgressPct,
                   last_accessed AS LastAccessed,
                   extended_properties AS ExtendedProperties
            FROM user_states
            WHERE asset_id = @assetId
            ORDER BY SourceRank ASC, LastAccessed DESC
            LIMIT 25;
            """,
            new { workId, assetId },
            cancellationToken: ct)));
    }
}
