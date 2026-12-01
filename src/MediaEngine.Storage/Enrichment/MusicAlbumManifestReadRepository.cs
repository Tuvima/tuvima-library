using System.Data;
using Dapper;

namespace MediaEngine.Storage.Enrichment;

/// <summary>One music album that still needs its track list or cover repaired, with what the lookup asks for.</summary>
public sealed class MusicAlbumManifestCandidate
{
    public Guid RootWorkId { get; init; }
    public Guid AssetId { get; init; }
    public string? Album { get; init; }
    public string? Artist { get; init; }
    public string? ChildEntitiesJson { get; init; }
}

/// <summary>
/// Read blueprint for the music album manifest repair: the next albums to look at. Takes the caller's connection; which libraries are
/// left out and how many albums a pass takes are decided by <c>MusicAlbumManifestHostedService</c>, never here.
/// </summary>
public static class MusicAlbumManifestReadRepository
{
    /// <summary>
    /// Owned music albums, a batch at a time, whose tracks are not still being identified and whose files are not in one of the
    /// blocked libraries.
    /// </summary>
    public static List<MusicAlbumManifestCandidate> QueryCandidates(
        IDbConnection connection, int batchSize, string[] blockedLibraryIds, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<MusicAlbumManifestCandidate>(new CommandDefinition(
            """
            SELECT parent.id AS RootWorkId,
                   MIN(asset.id) AS AssetId,
                   COALESCE(
                       NULLIF((SELECT CAST(value AS TEXT) FROM canonical_values WHERE entity_id = parent.id AND key = 'album' LIMIT 1), ''),
                       NULLIF((SELECT CAST(value AS TEXT) FROM canonical_values WHERE entity_id = parent.id AND key = 'title' LIMIT 1), ''),
                       NULLIF((SELECT CAST(value AS TEXT) FROM canonical_values WHERE entity_id IN (child.id, asset.id) AND key = 'album' LIMIT 1), '')
                   ) AS Album,
                   COALESCE(
                       NULLIF((SELECT value FROM canonical_value_arrays WHERE entity_id = parent.id AND key IN ('album_artist', 'artist', 'author') ORDER BY ordinal LIMIT 1), ''),
                       NULLIF((SELECT value FROM canonical_value_arrays WHERE entity_id IN (child.id, asset.id) AND key IN ('album_artist', 'artist', 'author') ORDER BY ordinal LIMIT 1), '')
                   ) AS Artist,
                   (SELECT CAST(value AS TEXT) FROM canonical_values WHERE entity_id = parent.id AND key = 'child_entities_json' LIMIT 1) AS ChildEntitiesJson
            FROM works parent
            INNER JOIN works child ON child.parent_work_id = parent.id
            INNER JOIN editions edition ON edition.work_id = child.id
            INNER JOIN media_assets asset ON asset.edition_id = edition.id
            WHERE LOWER(parent.media_type) = 'music'
              AND parent.work_kind = 'parent'
              AND COALESCE(parent.curator_state, '') NOT IN ('rejected', 'provisional')
              AND COALESCE(parent.is_catalog_only, 0) = 0
              AND asset.presented_at IS NOT NULL
              AND (asset.library_id IS NULL OR lower(asset.library_id) NOT IN @blockedLibraryIds)
              -- An album whose tracks are still being identified belongs to that work: repairing it now
              -- would download whichever cover the first finished track left, not the album's settled one.
              AND NOT EXISTS (
                  SELECT 1
                  FROM works busy_child
                  INNER JOIN editions busy_edition ON busy_edition.work_id = busy_child.id
                  INNER JOIN media_assets busy_asset ON busy_asset.edition_id = busy_edition.id
                  INNER JOIN identity_jobs busy_job ON busy_job.entity_id = busy_asset.id
                  WHERE busy_child.parent_work_id = parent.id
                    AND busy_job.state NOT IN ('Ready', 'ReadyWithoutUniverse', 'Failed', 'RetailNoMatch', 'QidNoMatch', 'QidNeedsReview'))
            GROUP BY parent.id
            ORDER BY parent.id
            LIMIT @BatchSize
            """,
            new { BatchSize = batchSize, blockedLibraryIds },
            cancellationToken: ct)).AsList();
    }
}
