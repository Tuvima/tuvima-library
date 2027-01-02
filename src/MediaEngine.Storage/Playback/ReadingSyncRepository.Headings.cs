using Dapper;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage.Playback;

public sealed class HeadingJob
{
    public Guid Audio { get; init; }
    public Guid? Book { get; init; }
    public required string Hash { get; init; }
    public required string AudioPath { get; init; }
    public string? BookPath { get; init; }
    public string? Inspection { get; init; }
    public string? Language { get; init; }
    public int Next { get; init; }
    public required string Titles { get; init; }
}

public sealed partial class ReadingSyncRepository
{
    // A per-recording checkpoint. One unpaired opening per idle turn. Paired
    // recordings reuse verified opening checks, including existing caches.
    public HeadingJob? NextHeading(CancellationToken ct)
    {
        using var db = database.CreateConnection();
        return db.QueryFirstOrDefault<HeadingJob>(new CommandDefinition("""
            SELECT a.id Audio, a.content_hash Hash, a.file_path_root AudioPath,
                p.book_id Book, b.file_path_root BookPath, i.metadata_json Inspection,
                (SELECT value FROM canonical_values WHERE entity_id=a.id AND key='language') Language,
                coalesce(h.next_marker,0) Next, coalesce(h.titles_json,'[]') Titles
            FROM works w JOIN editions e ON e.work_id=w.id JOIN media_assets a ON a.edition_id=e.id
            LEFT JOIN playback_inspection_cache i ON i.asset_id=a.id AND i.source_hash=a.content_hash
            LEFT JOIN reading_sync_pairs p ON p.audio_id=a.id
            LEFT JOIN media_assets b ON b.id=p.book_id
            LEFT JOIN audiobook_headings h ON h.audio_id=a.id
            WHERE w.media_type='Audiobooks' AND a.status='Normal' AND a.is_orphaned=0
              AND a.rendition_purpose='Original' AND a.derived_from_asset_id IS NULL
              AND w.is_catalog_only=0
              AND coalesce(h.next_marker,0)>=0 AND coalesce(h.retry_after,0)<=unixepoch()
              AND (p.book_id IS NULL OR (p.duration_ms>0 AND NOT EXISTS (
                SELECT 1 FROM reading_sync_windows q WHERE q.audio_id=a.id AND q.book_id=p.book_id
                AND q.priority=1 AND q.result_json IS NULL)))
              AND NOT EXISTS (SELECT 1 FROM vault_libraries v WHERE v.library_id COLLATE NOCASE IN (a.library_id,b.library_id))
            ORDER BY p.book_id IS NULL, coalesce(h.next_marker,0), a.id LIMIT 1
            """, cancellationToken: ct));
    }

    public Task ReserveHeadingAsync(HeadingJob job, CancellationToken ct) =>
        database.ExecuteWriteAsync((db, tx, _) =>
        {
            db.Execute("""
                INSERT INTO audiobook_headings(audio_id,content_hash,book_id,retry_after)
                SELECT a.id,a.content_hash,p.book_id,unixepoch()+600 FROM media_assets a
                LEFT JOIN reading_sync_pairs p ON p.audio_id=a.id
                WHERE a.id=@Audio AND a.content_hash=@Hash AND p.book_id IS @Book AND a.status='Normal' AND a.is_orphaned=0
                ON CONFLICT(audio_id) DO UPDATE SET retry_after=excluded.retry_after
                WHERE next_marker=@Next AND book_id IS @Book AND content_hash=@Hash
                """, job, tx);
        }, ct);

    public Task FinishHeadingAsync(HeadingJob job, int next, string titles, CancellationToken ct) =>
        database.ExecuteWriteAsync((db, tx, _) =>
        {
            db.Execute("""
                UPDATE audiobook_headings SET next_marker=@marker, titles_json=@titles,retry_after=0
                WHERE audio_id=@Audio AND content_hash=@Hash AND book_id IS @Book AND next_marker=@Next
                """, new { job.Audio, job.Hash, job.Book, job.Next, marker = next, titles }, tx);
        }, ct);

    public IReadOnlyList<(Guid Audio, Guid? Book, int Marker, long StartMs, string Title)> HeadingRows(Guid asset)
    {
        using var db = database.CreateConnection();
        return db.Query<(Guid, Guid?, int, long, string)>("""
            SELECT a.id, h.book_id, j.value ->> '$.Marker', j.value ->> '$.StartMs', j.value ->> '$.Title'
            FROM media_assets current
            JOIN media_assets a ON a.edition_id=current.edition_id
            JOIN audiobook_headings h ON h.audio_id=a.id AND h.content_hash=a.content_hash
            JOIN json_each(h.titles_json) j
            WHERE current.id=@asset AND h.titles_json<>'[]' AND a.status='Normal' AND a.is_orphaned=0
              AND NOT EXISTS (SELECT 1 FROM audiobook_chapter_title_overrides o
                  WHERE o.asset_id=a.id AND o.chapter_index=(j.value ->> '$.Marker'))
            LIMIT 2000
            """, new { asset }).AsList();
    }
}
