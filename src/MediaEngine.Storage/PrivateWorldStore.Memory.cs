using Dapper;

namespace MediaEngine.Storage;

public sealed partial class PrivateWorldStore
{
    public bool Returning(WorldFile file, Guid profile, int days) =>
        _observer.ExecuteScalar<bool>("""
            SELECT EXISTS(SELECT 1 FROM user_states
                WHERE asset_id=@Asset AND user_id=@profile AND content_hash=@Hash AND progress_pct>0 AND progress_pct<100
                AND (julianday('now')-julianday(last_accessed)>=@days OR
                     (julianday('now')-julianday(lens_returned_at) BETWEEN 0 AND 1.0/48
                     AND julianday(lens_returned_at)-julianday(lens_previous_at)>=@days)))
            """, new { file.Asset, file.Hash, profile, days });

    public (int Count, string? LastPlayed) Listening(WorldFile file, Guid profile) =>
        _observer.QuerySingleOrDefault<(int, string?)>("""
            SELECT play_count,last_played_at FROM music_play_stats
            WHERE profile_id=@profile AND work_id=@Work AND play_count>0
            """, new { file.Work, profile });

    // Only labels, excerpts and current placements belong in recall. A correction supersedes
    // the original, even when the new placement cannot be used on this copy. Never follow
    // a correction to another asset without a separate access decision for that source.
    public IEnumerable<(Guid Source, string? Text, string? Label, string? Locator, long? Page, double? Seconds, double? End)>
        NotebookMoments(WorldFile file, Guid profile) =>
        _observer.Query<(Guid, string?, string?, string?, long?, double?, double?)>("""
            WITH copies AS (
                SELECT a.id FROM media_assets a JOIN editions e ON e.id=a.edition_id
                WHERE e.work_id=@Work AND a.status='Normal' AND a.is_orphaned=0
                  AND a.library_id IS NOT NULL AND a.rendition_purpose='Original'
            ), saves(source, excerpt, label, original, original_hash, details) AS (
                SELECT asset_id,selected_text,NULL,json_object('Cfi',cfi_range),notebook_hash,notebook
                FROM reader_highlights WHERE user_id=@user AND asset_id IN (SELECT id FROM copies)
                UNION ALL
                SELECT asset_id,json_extract(source_json,'$.Excerpt'),json_extract(source_json,'$.Label'),
                       json_extract(source_json,'$.Position'),original_hash,notebook
                FROM notebook_annotations WHERE profile_id=@profile AND asset_id IN (SELECT id FROM copies)
                  AND json_valid(source_json)
            ), placed AS (
                SELECT source,excerpt,label, CASE
                    WHEN details IS NOT NULL AND NOT json_valid(details) THEN NULL
                    WHEN json_extract(details,'$.Correction') IS NULL THEN
                        CASE WHEN source=@Asset AND (original_hash IS NULL OR original_hash=@Hash) THEN original END
                    WHEN json_extract(details,'$.Correction.AssetId')=@assetText
                     AND json_extract(details,'$.Correction.ContentHash')=@Hash
                    THEN json_extract(details,'$.Correction.Position')
                END location
                FROM saves
            )
            SELECT source, excerpt, label, json_extract(location,'$.Cfi'), json_extract(location,'$.Page'),
                   json_extract(location,'$.Seconds'), json_extract(location,'$.EndSeconds')
            FROM placed WHERE json_valid(location) AND (length(trim(excerpt))>0 OR length(trim(label))>0)
            """, new { profile, user = profile.ToString("D"), file.Work, file.Asset, file.Hash, assetText = file.Asset.ToString("D") });

    public IEnumerable<(string Name, long Start, long End, string Text)> Mentions(WorldFile file, double seconds) =>
        _observer.Query<(string, long, long, string)>(LensTrack + """

            SELECT DISTINCT n.matched_text,l.start_ms,l.end_ms,l.text
            FROM track t
            JOIN subtitle_name_tags n ON n.track_id=t.id
            JOIN subtitle_lines l ON l.track_id=t.id AND l.line_index BETWEEN n.first_line_index AND n.last_line_index
            LEFT JOIN fictional_entity_user_overrides u ON u.entity_id=n.entity_id
            WHERE COALESCE(u.is_hidden,0)=0 AND l.end_ms<=@through AND n.window_start_ms<=@through
              AND length(n.matched_text) BETWEEN 1 AND 120
            ORDER BY l.start_ms
            """, new { file.Asset, file.Hash, through = seconds * 1000 });

    // Stream only on explicit lookup. Keep line numbers so omitted or unfinished
    // cues break a phrase. A free-text lookup must not reopen hidden tag ranges.
    public IEnumerable<(int Index, long Start, long End, string Text)> EarlierDialogue(WorldFile file, double seconds) =>
        _observer.Query<(int, long, long, string)>(LensTrack + """
            , hidden AS MATERIALIZED (
                SELECT n.first_line_index first, n.last_line_index last
                FROM track t JOIN subtitle_name_tags n ON n.track_id=t.id
                JOIN fictional_entity_user_overrides u ON u.entity_id=n.entity_id AND u.is_hidden=1
            )
            SELECT l.line_index,l.start_ms,l.end_ms,l.text
            FROM track t JOIN subtitle_lines l ON l.track_id=t.id
            WHERE l.end_ms<=@through AND l.end_ms>l.start_ms AND length(l.text) BETWEEN 1 AND 600
              AND NOT EXISTS (SELECT 1 FROM hidden h WHERE l.line_index BETWEEN h.first AND h.last)
            ORDER BY l.line_index
            """, new { file.Asset, file.Hash, through = seconds * 1000 }, buffered: false);
}
