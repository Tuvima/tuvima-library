using System.Data;
using Dapper;

namespace MediaEngine.Storage.Playback;

/// <summary>One playable work with the file chosen for it, its display values and the profile's saved position.</summary>
public sealed record PlayableWorkRow
{
    public Guid WorkId { get; init; }
    public Guid? AssetId { get; init; }
    public Guid? CollectionId { get; init; }
    public string MediaType { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string? Subtitle { get; init; }
    public string? Album { get; init; }
    public string? Author { get; init; }
    public string? Artist { get; init; }
    public string? Narrator { get; init; }
    public string? Series { get; init; }
    public string? Year { get; init; }
    public string? ContentRating { get; init; }
    public string? SeasonNumber { get; init; }
    public string? EpisodeNumber { get; init; }
    public string? EpisodeTitle { get; init; }
    public string? Quality { get; init; }
    public string? Duration { get; init; }
    public double? CoverageStartSeconds { get; init; }
    public double? FileProgressPct { get; init; }
    public double? FilePositionSeconds { get; init; }
}

/// <summary>Read blueprint for the work and file the player opens.</summary>
public static class PlayerPlayableWorkReadRepository
{
    /// <summary>The playable work with its file (the one the caller already checked the viewer may use) and the profile's saved position; null when it is not music, audiobook, film or TV.</summary>
    public static PlayableWorkRow? QueryPlayableWork(IDbConnection connection, Guid workId, Guid allowedAsset, Guid profileId) =>
        connection.QueryFirstOrDefault<PlayableWorkRow>("""
            SELECT w.id AS WorkId,
                   ma.id AS AssetId,
                   w.collection_id AS CollectionId,
                   w.media_type AS MediaType,
                   COALESCE(
                       MAX(CASE WHEN wcv.key = 'title' THEN wcv.value END),
                       MAX(CASE WHEN acv.key = 'title' THEN acv.value END),
                       'Untitled media'
                   ) AS Title,
                   COALESCE(
                       MAX(CASE WHEN wcv.key = 'subtitle' THEN wcv.value END),
                       MAX(CASE WHEN acv.key = 'subtitle' THEN acv.value END)
                   ) AS Subtitle,
                   COALESCE(
                       MAX(CASE WHEN wcv.key = 'album' THEN wcv.value END),
                       MAX(CASE WHEN acv.key = 'album' THEN acv.value END),
                       MAX(CASE WHEN wcv.key = 'series' THEN wcv.value END)
                   ) AS Album,
                   COALESCE(
                       (SELECT value FROM canonical_value_arrays WHERE entity_id = w.id AND key IN ('author', 'creator') ORDER BY ordinal LIMIT 1),
                       (SELECT value FROM canonical_value_arrays WHERE entity_id = ma.id AND key IN ('author', 'creator') ORDER BY ordinal LIMIT 1)
                   ) AS Author,
                   COALESCE(
                       (SELECT value FROM canonical_value_arrays WHERE entity_id = w.id AND key IN ('album_artist', 'artist', 'performer') ORDER BY ordinal LIMIT 1),
                       (SELECT value FROM canonical_value_arrays WHERE entity_id = ma.id AND key IN ('album_artist', 'artist', 'performer') ORDER BY ordinal LIMIT 1)
                   ) AS Artist,
                   COALESCE(
                       (SELECT value FROM canonical_value_arrays WHERE entity_id = w.id AND key = 'narrator' ORDER BY ordinal LIMIT 1),
                       (SELECT value FROM canonical_value_arrays WHERE entity_id = ma.id AND key = 'narrator' ORDER BY ordinal LIMIT 1)
                   ) AS Narrator,
                   COALESCE(
                       MAX(CASE WHEN wcv.key = 'series' THEN wcv.value END),
                       MAX(CASE WHEN acv.key = 'series' THEN acv.value END)
                   ) AS Series,
                   COALESCE(
                       MAX(CASE WHEN wcv.key IN ('year', 'release_year', 'premiere_year') THEN wcv.value END),
                       MAX(CASE WHEN acv.key IN ('year', 'release_year', 'premiere_year') THEN acv.value END)
                   ) AS Year,
                   COALESCE(
                       MAX(CASE WHEN wcv.key IN ('content_rating', 'certification', 'rating_classification') THEN wcv.value END),
                       MAX(CASE WHEN acv.key IN ('content_rating', 'certification', 'rating_classification') THEN acv.value END)
                   ) AS ContentRating,
                   COALESCE(
                       MAX(CASE WHEN wcv.key = 'season_number' THEN wcv.value END),
                       MAX(CASE WHEN acv.key = 'season_number' THEN acv.value END)
                   ) AS SeasonNumber,
                   COALESCE(
                       MAX(CASE WHEN wcv.key = 'episode_number' THEN wcv.value END),
                       MAX(CASE WHEN acv.key = 'episode_number' THEN acv.value END)
                   ) AS EpisodeNumber,
                   COALESCE(
                       MAX(CASE WHEN wcv.key = 'episode_title' THEN wcv.value END),
                       MAX(CASE WHEN acv.key = 'episode_title' THEN acv.value END),
                       MAX(CASE WHEN wcv.key = 'title' THEN wcv.value END)
                   ) AS EpisodeTitle,
                   COALESCE(
                       MAX(CASE WHEN acv.key IN ('quality', 'video_quality', 'resolution', 'video_resolution_label') THEN acv.value END),
                       MAX(CASE WHEN wcv.key IN ('quality', 'video_quality', 'resolution', 'video_resolution_label') THEN wcv.value END)
                   ) AS Quality,
                   COALESCE(
                       MAX(CASE WHEN wcv.key = 'duration' THEN wcv.value END),
                       MAX(CASE WHEN acv.key = 'duration' THEN acv.value END),
                       MAX(CASE WHEN wcv.key = 'runtime' THEN wcv.value END),
                       MAX(CASE WHEN acv.key = 'runtime' THEN acv.value END)
                   ) AS Duration,
                   (SELECT c.start_seconds FROM media_asset_coverage c
                    WHERE c.asset_id = ma.id AND c.work_id = w.id) AS CoverageStartSeconds,
                   (SELECT us.progress_pct FROM user_states us
                    WHERE us.asset_id = ma.id AND us.user_id = @profileId) AS FileProgressPct,
                   (SELECT CAST(json_extract(us.extended_properties, '$.position_seconds') AS REAL) FROM user_states us
                    WHERE us.asset_id = ma.id AND us.user_id = @profileId) AS FilePositionSeconds
            FROM works w
            INNER JOIN work_owned_assets woa ON woa.work_id = w.id
            INNER JOIN media_assets ma ON ma.id = woa.asset_id
            LEFT JOIN canonical_values wcv ON wcv.entity_id = w.id
            -- A covered episode shares the host file; its identity comes from its own work, never the file's.
            LEFT JOIN canonical_values acv ON acv.entity_id = ma.id
                AND (woa.is_covered = 0
                     OR acv.key NOT IN ('title', 'subtitle', 'episode_title', 'episode_number', 'season_number'))
            WHERE w.id = @workId
              AND ma.id = @allowedAsset
              AND LOWER(REPLACE(w.media_type, ' ', '')) IN
                  ('music', 'audiobooks', 'audiobook', 'audio', 'movie', 'movies', 'film', 'films',
                   'tv', 'television', 'tvepisode', 'episode')
            GROUP BY w.id, ma.id
            ORDER BY ma.presented_at IS NULL, ma.presented_at DESC, ma.file_path_root
            LIMIT 1;
            """, new { workId, allowedAsset, profileId });
}
