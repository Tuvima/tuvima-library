using System.Data;
using Dapper;

namespace MediaEngine.Storage.Enrichment;

/// <summary>One music track the MusicBrainz sweep may look up, with the words the lookup asks for.</summary>
public sealed class MusicBrainzCandidate
{
    public Guid AssetId { get; set; }
    public Guid WorkId { get; set; }
    public Guid RootWorkId { get; set; }
    public string? Title { get; set; }
    public string? Album { get; set; }
    public string? Artist { get; set; }
    public string? TrackNumber { get; set; }
    public string? Year { get; set; }
}

/// <summary>
/// Read blueprint for the MusicBrainz enrichment sweep: the next tracks to look up. Takes the caller's connection; which libraries are
/// left out, how many tracks a sweep takes and which rows are worth a lookup are decided by <c>MusicBrainzEnrichmentHostedService</c>, never here.
/// </summary>
public static class MusicBrainzCandidateReadRepository
{
    /// <summary>
    /// Owned music tracks, a batch at a time, whose identity job has finished and that still lack a MusicBrainz recording or release
    /// group, outside the blocked libraries, the staging folder and quarantine.
    /// </summary>
    public static List<MusicBrainzCandidate> QueryCandidates(
        IDbConnection connection, int batchSize, string[] blockedLibraryIds, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<MusicBrainzCandidate>(new CommandDefinition(
            """
            SELECT a.id AS AssetId,
                   w.id AS WorkId,
                   COALESCE(gp.id, p.id, w.id) AS RootWorkId,
                   COALESCE(
                       NULLIF((SELECT CAST(value AS TEXT) FROM canonical_values WHERE entity_id = a.id AND key = 'title' LIMIT 1), ''),
                       NULLIF((SELECT CAST(value AS TEXT) FROM canonical_values WHERE entity_id = w.id AND key = 'title' LIMIT 1), '')
                   ) AS Title,
                   COALESCE(
                       NULLIF((SELECT CAST(value AS TEXT) FROM canonical_values WHERE entity_id = COALESCE(gp.id, p.id, w.id) AND key = 'album' LIMIT 1), ''),
                       NULLIF((SELECT CAST(value AS TEXT) FROM canonical_values WHERE entity_id = w.id AND key = 'album' LIMIT 1), '')
                   ) AS Album,
                   COALESCE(
                       NULLIF((SELECT value FROM canonical_value_arrays WHERE entity_id = a.id AND key IN ('artist', 'album_artist') ORDER BY ordinal LIMIT 1), ''),
                       NULLIF((SELECT value FROM canonical_value_arrays WHERE entity_id = w.id AND key IN ('artist', 'album_artist') ORDER BY ordinal LIMIT 1), ''),
                       NULLIF((SELECT value FROM canonical_value_arrays WHERE entity_id = COALESCE(gp.id, p.id, w.id) AND key IN ('album_artist', 'artist', 'author') ORDER BY ordinal LIMIT 1), '')
                   ) AS Artist,
                   COALESCE(
                       NULLIF((SELECT CAST(value AS TEXT) FROM canonical_values WHERE entity_id = a.id AND key = 'track_number' LIMIT 1), ''),
                       NULLIF((SELECT CAST(value AS TEXT) FROM canonical_values WHERE entity_id = w.id AND key = 'track_number' LIMIT 1), '')
                   ) AS TrackNumber,
                   COALESCE(
                       NULLIF((SELECT CAST(value AS TEXT) FROM canonical_values WHERE entity_id = a.id AND key = 'year' LIMIT 1), ''),
                       NULLIF((SELECT CAST(value AS TEXT) FROM canonical_values WHERE entity_id = w.id AND key = 'year' LIMIT 1), ''),
                       NULLIF((SELECT CAST(value AS TEXT) FROM canonical_values WHERE entity_id = COALESCE(gp.id, p.id, w.id) AND key = 'year' LIMIT 1), '')
                   ) AS Year
            FROM media_assets a
            JOIN editions e ON e.id = a.edition_id
            JOIN works w ON w.id = e.work_id
            LEFT JOIN works p ON p.id = w.parent_work_id
            LEFT JOIN works gp ON gp.id = p.parent_work_id
            WHERE LOWER(w.media_type) = 'music'
              AND a.presented_at IS NOT NULL
              AND COALESCE(w.curator_state, '') NOT IN ('rejected', 'provisional')
              AND COALESCE(w.is_catalog_only, 0) = 0
              AND (a.library_id IS NULL OR lower(a.library_id) NOT IN @blockedLibraryIds)
              AND COALESCE(a.file_path_root, '') NOT LIKE '%/.data/staging/%'
              AND COALESCE(a.file_path_root, '') NOT LIKE '%\.data\staging\%'
              AND COALESCE(a.file_path_root, '') NOT LIKE '%/quarantine/%'
              AND COALESCE(a.file_path_root, '') NOT LIKE '%\quarantine\%'
              -- A track whose identity job is still running gets its MusicBrainz identity from that job;
              -- a second lookup now would race it for the album's release and cover.
              AND NOT EXISTS (
                    SELECT 1 FROM identity_jobs active_job
                    WHERE active_job.entity_id = a.id
                      AND active_job.state NOT IN ('Ready', 'ReadyWithoutUniverse', 'Failed', 'RetailNoMatch', 'QidNoMatch', 'QidNeedsReview')
                  )
              AND (
                    NOT EXISTS (
                        SELECT 1 FROM canonical_values mb
                        WHERE mb.entity_id = COALESCE(gp.id, p.id, w.id)
                          AND mb.key = 'musicbrainz_release_group_id'
                          AND NULLIF(CAST(mb.value AS TEXT), '') IS NOT NULL
                    )
                    OR NOT EXISTS (
                        SELECT 1 FROM canonical_values mb
                        WHERE mb.entity_id IN (a.id, w.id)
                          AND mb.key = 'musicbrainz_recording_id'
                          AND NULLIF(CAST(mb.value AS TEXT), '') IS NOT NULL
                    )
                  )
            ORDER BY RootWorkId, CAST(COALESCE(TrackNumber, '9999') AS INTEGER), Title
            LIMIT @limit;
            """,
            new { limit = batchSize, blockedLibraryIds },
            cancellationToken: ct)).AsList();
    }
}
