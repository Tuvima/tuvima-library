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

    public IEnumerable<(string Text, string Locator)> Passages(WorldFile file, Guid profile) =>
        _observer.Query<(string, string)>("""
            SELECT selected_text,cfi_range FROM reader_highlights WHERE user_id=@user AND asset_id=@Asset
            AND (notebook_hash IS NULL OR notebook_hash=@Hash) AND length(cfi_range)>0
            """, new { user = profile.ToString("D"), file.Asset, file.Hash });

    public IEnumerable<(string Name, long Start, long End, string Text)> Mentions(WorldFile file, double seconds) =>
        _observer.Query<(string, long, long, string)>("""
            SELECT DISTINCT n.matched_text,l.start_ms,l.end_ms,l.text
            FROM subtitle_index_tracks t
            JOIN subtitle_name_tags n ON n.track_id=t.id
            JOIN subtitle_lines l ON l.track_id=t.id AND l.line_index BETWEEN n.first_line_index AND n.last_line_index
            LEFT JOIN text_tracks s ON t.text_track_id=s.id
            LEFT JOIN fictional_entity_user_overrides u ON u.entity_id=n.entity_id
            WHERE t.asset_id=@Asset AND t.lens_source_hash=@Hash AND t.state='Indexed' AND COALESCE(u.is_hidden,0)=0
              AND (t.source_kind='Embedded' OR (s.asset_id=@Asset AND s.kind='Subtitles'
                AND t.source_stamp=COALESCE(s.updated_at,s.created_at)||'|'||s.local_path))
              AND l.end_ms<=@through AND n.window_start_ms<=@through
              AND length(n.matched_text) BETWEEN 1 AND 120
            ORDER BY l.start_ms
            """, new { file.Asset, file.Hash, through = seconds * 1000 });
}
