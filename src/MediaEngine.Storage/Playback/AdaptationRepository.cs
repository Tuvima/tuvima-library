using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using MediaEngine.Contracts.Playback;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage.Playback;

public sealed record AdaptationSource(Guid Screen, Guid Book, Guid? Track, string ScreenPath,
    string BookPath, string Revision, bool Speech);

public sealed class AdaptationRepository(IDatabaseConnection database)
{
    private sealed class SourceRow
    {
        public required string ScreenHash { get; init; }
        public required string BookHash { get; init; }
        public required string ScreenPath { get; init; }
        public required string BookPath { get; init; }
        public Guid? Track { get; init; }
        public string? Stamp { get; init; }
    }

    public AdaptationSource? Resolve(Guid screen, Guid book, Guid? track, bool speech)
    {
        using var db = database.CreateConnection();
        return Resolve(db, null, screen, book, track, speech);
    }

    private static AdaptationSource? Resolve(IDbConnection db, IDbTransaction? tx, Guid screen, Guid book, Guid? track, bool speech)
    {
        var row = db.QueryFirstOrDefault<SourceRow>("""
            SELECT v.content_hash ScreenHash, b.content_hash BookHash,
                   v.file_path_root ScreenPath, b.file_path_root BookPath,
                   t.id Track, t.source_stamp Stamp
            FROM media_assets v JOIN media_assets b ON b.id=@book
            LEFT JOIN subtitle_index_tracks t ON t.asset_id=v.id AND t.state='Indexed' AND t.line_count>0
                AND ((@track IS NULL AND lower(t.language) IN ('eng','en','en-us','en-gb')) OR t.id=@track)
            WHERE v.id=@screen AND v.id<>b.id AND b.is_orphaned=0 AND v.is_orphaned=0
              AND v.status='Normal' AND b.status='Normal'
              AND v.rendition_purpose='Original' AND b.rendition_purpose='Original'
              AND (@track IS NULL OR t.id=@track)
            ORDER BY t.line_count DESC,t.id LIMIT 1
            """, new { screen, book, track }, tx);
        if (row == null || !row.BookPath.EndsWith(".epub", StringComparison.OrdinalIgnoreCase) ||
            (row.Track == null && !speech))
        {
            return null;
        }
        var revision = JsonSerializer.Serialize(new { Version = 1, row.ScreenHash, row.BookHash, row.Track, row.Stamp, speech });
        return new(screen, book, row.Track, row.ScreenPath, row.BookPath,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(revision))), speech);
    }

    private static bool Current(IDbConnection db, IDbTransaction? tx, AdaptationSource source) =>
        Resolve(db, tx, source.Screen, source.Book, source.Track, source.Speech) == source;

    public Task<bool> SaveAsync(AdaptationSource source, AdaptationCandidate[] candidates, CancellationToken ct) =>
        database.ExecuteWriteAsync((db, tx, _) =>
        {
            if (!Current(db, tx, source))
            {
                return false;
            }
            db.Execute("""
                INSERT OR IGNORE INTO adaptation_alignments(screen_id,book_id,revision,positions)
                VALUES(@Screen,@Book,@Revision,@positions)
                """, new { source.Screen, source.Book, source.Revision, positions = JsonSerializer.Serialize(candidates) }, tx);
            return true;
        }, ct);

    private sealed record Cached(string Positions, string? Decisions, long Version);

    public AdaptationResult? Read(AdaptationSource source, Guid profile)
    {
        using var db = database.CreateConnection();
        var row = db.QuerySingleOrDefault<Cached>("""
            SELECT a.positions Positions,r.decisions Decisions,coalesce(r.version,0) Version
            FROM adaptation_alignments a LEFT JOIN adaptation_reviews r
              ON r.screen_id=a.screen_id AND r.book_id=a.book_id AND r.revision=a.revision AND r.profile_id=@profile
            WHERE a.screen_id=@Screen AND a.book_id=@Book AND a.revision=@Revision
            """, new { source.Screen, source.Book, source.Revision, profile });
        if (row == null || !Current(db, null, source))
        {
            return null;
        }
        var candidates = JsonSerializer.Deserialize<AdaptationCandidate[]>(row.Positions)!;
        var decisions = JsonSerializer.Deserialize<Dictionary<int, AlignmentDecision>>(row.Decisions ?? "{}")!;
        return new(source.Screen, source.Book, source.Track, source.Revision, source.Speech, row.Version,
            candidates.Select(c => c with { Decision = decisions.GetValueOrDefault(c.Index) }).ToArray());
    }

    public Task<bool> ReviewAsync(Guid screen, AdaptationReview edit, CancellationToken ct) =>
        database.ExecuteWriteAsync((db, tx, _) =>
        {
            if (edit.Index < 0 || !Enum.IsDefined(edit.Decision) || edit.ExpectedVersion < 0)
            {
                return false;
            }
            var args = new { screen, edit.BookAssetId, edit.Revision, edit.ProfileId };
            var length = db.QuerySingleOrDefault<long>("""
                SELECT json_array_length(positions) FROM adaptation_alignments
                WHERE screen_id=@screen AND book_id=@BookAssetId AND revision=@Revision
                """, args, tx);
            if (edit.Index >= length)
            {
                return false;
            }
            var current = db.QuerySingleOrDefault<string>("""
                SELECT decisions FROM adaptation_reviews
                WHERE screen_id=@screen AND book_id=@BookAssetId AND revision=@Revision AND profile_id=@ProfileId
                """, args, tx);
            if (current == null && edit.ExpectedVersion != 0)
            {
                return false;
            }
            var changes = JsonSerializer.Deserialize<Dictionary<int, AlignmentDecision>>(current ?? "{}")!;
            changes[edit.Index] = edit.Decision;
            return db.Execute("""
                INSERT INTO adaptation_reviews(screen_id,book_id,revision,profile_id,version,decisions)
                VALUES(@screen,@BookAssetId,@Revision,@ProfileId,1,@decisions)
                ON CONFLICT(screen_id,book_id,revision,profile_id) DO UPDATE SET
                    version=version+1, decisions=excluded.decisions WHERE version=@ExpectedVersion
                """, new
            {
                screen,
                edit.BookAssetId,
                edit.Revision,
                edit.ProfileId,
                edit.ExpectedVersion,
                decisions = JsonSerializer.Serialize(changes)
            }, tx) == 1;
        }, ct);
}
