using Dapper;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage;

/// <summary>Only selected assets and their same-library MP3 parts. Never borrow progress from another edition or replacement file.</summary>
public sealed class CharacterMediaRepository(IDatabaseConnection db)
{
    public static FileInfo? Transcript(string path)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is not (".mp3" or ".m4b" or ".m4a" or ".flac" or ".ogg" or ".opus"))
        {
            return null;
        }
        foreach (var ext in new[] { ".vtt", ".srt" })
        {
            var file = new FileInfo(Path.ChangeExtension(path, ext));
            if (file.Exists && file.LinkTarget == null && file.Length is > 0 and <= 8388608)
            {
                return file;
            }
        }
        return null;
    }

    public sealed class FileRow
    {
        public Guid SelectedAssetId { get; init; }
        public Guid AssetId { get; init; }
        public string Path { get; init; } = "";
        public string Hash { get; init; } = "";
        public double Progress { get; init; }
        public string? Cfi { get; init; }
        public string? Seconds { get; init; }
        public string? Recording { get; init; }
        public string? Narration { get; init; }
        public long Duration { get; init; }
        public long Samples { get; init; }
        public Guid? Track { get; init; }
    }

    public IReadOnlyList<FileRow> Files(Guid profile, Guid[] assets, CancellationToken ct)
    {
        using var connection = db.CreateConnection();
        return connection.Query<FileRow>(new CommandDefinition("""
            SELECT min(selected.id) SelectedAssetId, a.id AssetId, a.file_path_root Path, a.content_hash Hash, n.hits Narration,
                   coalesce(n.samples,0) Samples,
                   CASE WHEN w.media_type='Audiobooks' THEN (SELECT CAST(value AS INTEGER)
                       FROM canonical_values WHERE entity_id=a.id AND key='duration_sec') ELSE 0 END Duration,
                   (SELECT value FROM canonical_values WHERE entity_id=a.id AND key='audiobook_recording_key') Recording,
                   CAST(COALESCE(s.progress_pct,0) AS REAL) Progress,
                   CASE WHEN json_valid(s.extended_properties) THEN json_extract(s.extended_properties,'$.cfi') END Cfi,
                   CASE WHEN json_valid(s.extended_properties) THEN CAST(json_extract(s.extended_properties,'$.position_seconds') AS TEXT) END Seconds,
                   (SELECT t.id FROM subtitle_index_tracks t WHERE t.asset_id=a.id AND t.state='Indexed'
                    ORDER BY t.language LIKE 'en%' DESC, t.id LIMIT 1) Track
            FROM media_assets selected
            JOIN editions se ON se.id=selected.edition_id
            JOIN works w ON w.id=se.work_id
            JOIN editions e ON e.work_id=w.id
            JOIN media_assets a ON a.edition_id=e.id AND a.library_id=selected.library_id
                AND (a.id=selected.id OR (w.media_type='Audiobooks' AND lower(a.file_path_root) LIKE '%.mp3'
                    AND lower(selected.file_path_root) LIKE '%.mp3'
                    AND (SELECT value FROM canonical_values WHERE entity_id=a.id AND key='audiobook_recording_key')
                     IS (SELECT value FROM canonical_values WHERE entity_id=selected.id AND key='audiobook_recording_key')))
            LEFT JOIN collections c ON c.id=w.collection_id
            LEFT JOIN narration_evidence n ON n.asset_id=a.id AND n.content_hash=a.content_hash
                AND n.work_qid=w.wikidata_qid AND n.universe_qid=c.universe_qid
            LEFT JOIN user_states s ON s.asset_id=a.id AND s.user_id=@profile AND s.content_hash=a.content_hash
            WHERE selected.id IN @assets AND a.is_orphaned=0 AND a.derived_from_asset_id IS NULL
              AND NOT EXISTS (SELECT 1 FROM vault_libraries v WHERE v.library_id=a.library_id COLLATE NOCASE)
            -- Several selected parts can expand to the same recording. Count each
            -- file once before applying the read limit, with one stable group key.
            GROUP BY a.id
            ORDER BY a.edition_id,a.id LIMIT 512
            """, new { profile, assets = assets.Select(GuidSql.ToBlob).ToArray() }, cancellationToken: ct)).AsList();
    }
}
