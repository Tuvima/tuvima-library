using Dapper;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage.Playback;

public sealed record SyncPair(Guid BookId, Guid AudioId, string Revision);
public sealed record SyncWindow(long StartMs, int Priority);

public sealed class SyncTask
{
    public Guid BookId { get; init; }
    public Guid AudioId { get; init; }
    public required string Revision { get; init; }
    public required string BookPath { get; init; }
    public required string AudioPath { get; init; }
    public string? Inspection { get; init; }
    public string? AudioLanguage { get; init; }
    public string? BookLanguage { get; init; }
    public long DurationMs { get; init; }
    public long StartMs { get; init; }
    public int Priority { get; init; }
    public SyncPair Pair => new(BookId, AudioId, Revision);
}

/// <summary>Only the Engine worker consumes pending windows. A missing result is its durable checkpoint.</summary>
public sealed partial class ReadingSyncRepository(IDatabaseConnection database)
{
    public static string? LanguageKey(string? value)
    {
        var code = value?.Trim().ToLowerInvariant();
        return code switch
        {
            null or "" or "und" or "unknown" => null,
            "en" or "eng" or "english" => "en",
            _ when code.StartsWith("en-", StringComparison.Ordinal) || code.StartsWith("en_", StringComparison.Ordinal) => "en",
            _ => code
        };
    }

    private sealed class Source
    {
        public Guid Id { get; set; }
        public required string Hash { get; set; }
        public required string Kind { get; set; }
        public string? Qid { get; set; }
        public string? Title { get; set; }
        public string? BookTitle { get; set; }
        public string? Album { get; set; }
        public string? Language { get; set; }
        public string? Key => Normalize(Title);
        public string? BookKey => Normalize(BookTitle);
        public string? AlbumKey => Normalize(Album);
        private static string? Normalize(string? value) => value?.Split(':')[0].Trim().ToUpperInvariant();
        public string? Identity => Qid is { Length: > 1 } && Qid[0] == 'Q' && Qid.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0 ? Qid : null;
    }

    // Poll committed, normal assets so either import order, late identification and restarts converge.
    // A unique title may nominate a pair for verification. It never authorizes a position.
    public async Task ReconcileAsync(CancellationToken ct)
    {
        using var connection = database.CreateConnection();
        var sources = connection.Query<Source>("""
            SELECT m.id Id, m.content_hash Hash, w.media_type Kind, w.wikidata_qid Qid,
                   (SELECT value FROM canonical_values WHERE entity_id = m.id AND key = 'book_title') BookTitle,
                   COALESCE((SELECT value FROM canonical_values WHERE entity_id = m.id AND key = 'title'),
                            (SELECT value FROM canonical_values WHERE entity_id = w.id AND key = 'title')) Title,
                   (SELECT value FROM canonical_values WHERE entity_id = m.id AND key = 'language') Language,
                   (SELECT value FROM canonical_values WHERE entity_id = m.id AND key = 'album') Album
            FROM media_assets m JOIN editions e ON m.edition_id = e.id JOIN works w ON e.work_id = w.id
            WHERE m.status = 'Normal' AND m.is_orphaned = 0 AND m.rendition_purpose = 'Original'
              AND w.is_catalog_only = 0 AND w.work_kind IN ('standalone','child')
              AND ((w.media_type = 'Books' AND lower(m.file_path_root) LIKE '%.epub')
                OR (w.media_type = 'Audiobooks' AND lower(substr(m.file_path_root,-4)) IN ('.m4b','.mp3','.m4a')))
            """).AsList();
        var books = sources.Where(x => x.Kind == "Books").ToArray();
        var byId = books.ToLookup(x => x.Identity);
        var byTitle = books.ToLookup(x => x.Key);
        var wanted = new HashSet<SyncPair>();
        foreach (var audio in sources.Where(x => x.Kind == "Audiobooks"))
        {
            ct.ThrowIfCancellationRequested();
            // A chapter can have its own title. Book/album tags can also contain
            // series numbers, so keep the canonical title as a candidate.
            var title = new[] { audio.BookKey, audio.Key, audio.AlbumKey }
                .FirstOrDefault(key => !string.IsNullOrWhiteSpace(key) && byTitle.Contains(key));
            var choices = audio.Identity != null && byId.Contains(audio.Identity)
                ? byId[audio.Identity]
                : byTitle[title].Where(b => !string.IsNullOrWhiteSpace(title) &&
                    (audio.Identity is null || b.Identity is null));
            var language = LanguageKey(audio.Language);
            var matches = choices.Where(b => language == null || LanguageKey(b.Language) is not string other ||
                other == language).Take(2).ToList();
            if (matches.Count != 1)
            {
                continue;
            }

            var book = matches[0];
            wanted.Add(new(book.Id, audio.Id, $"2:{book.Hash}:{audio.Hash}"));
        }
        var current = connection.Query<SyncPair>("SELECT book_id BookId, audio_id AudioId, revision Revision FROM reading_sync_pairs").ToHashSet();
        if (current.SetEquals(wanted))
        {
            return;
        }

        await database.ExecuteWriteAsync((db, tx, _) =>
        {
            foreach (var pair in current.Except(wanted))
            {
                db.Execute("DELETE FROM reading_sync_pairs WHERE book_id=@BookId AND audio_id=@AudioId AND revision=@Revision", pair, tx);
            }

            foreach (var pair in wanted.Except(current))
            {
                db.Execute("""
                    INSERT OR IGNORE INTO reading_sync_pairs(book_id,audio_id,revision)
                    SELECT b.id,a.id,@Revision FROM media_assets b, media_assets a
                    WHERE b.id=@BookId AND a.id=@AudioId AND '2:'||b.content_hash||':'||a.content_hash=@Revision
                      AND b.status='Normal' AND a.status='Normal' AND b.is_orphaned=0 AND a.is_orphaned=0
                    """, pair, tx);
            }
        }, ct);
    }

    public (int Files, int Unprepared, int Total, int Checked, int Matched, int Bulk, int Deferred) Progress()
    {
        using var db = database.CreateConnection();
        return db.QuerySingle<(int, int, int, int, int, int, int)>("""
            SELECT (SELECT count(*) FROM reading_sync_pairs),
                   (SELECT count(*) FROM reading_sync_pairs WHERE duration_ms=0),
                   count(*), count(result_json),
                   count(*) FILTER (WHERE result_json <> '[]'),
                   count(*) FILTER (WHERE result_json IS NULL AND priority>=3),
                   (SELECT count(*) FROM reading_sync_pairs WHERE retry_at>unixepoch()) +
                   count(*) FILTER (WHERE result_json IS NULL AND retry_at>unixepoch())
            FROM reading_sync_windows
            """);
    }

    // Keep the pair identity. Resume rebuilds the original window plan from the current files.
    public Task ClearAsync(CancellationToken ct) =>
        database.ExecuteWriteAsync((db, tx, _) =>
        {
            db.Execute("DELETE FROM narration_evidence", transaction: tx);
            db.Execute("DELETE FROM audiobook_headings", transaction: tx);
            db.Execute("DELETE FROM reading_sync_windows", transaction: tx);
            db.Execute("UPDATE reading_sync_pairs SET duration_ms=0, retry_at=0", transaction: tx);
        }, ct);

    // Predictions are ephemeral. Do not create a durable job or retry if a
    // reader moves away, the host restarts or the resource budget changes.
    public SyncTask? Prediction(SyncPair pair, long position)
    {
        using var db = database.CreateConnection();
        return db.QuerySingleOrDefault<SyncTask>("""
            SELECT p.book_id BookId, p.audio_id AudioId, p.revision Revision, p.duration_ms DurationMs,
                   b.file_path_root BookPath, a.file_path_root AudioPath,
                   i.metadata_json Inspection,
                   (SELECT value FROM canonical_values WHERE entity_id=a.id AND key='language') AudioLanguage,
                   (SELECT value FROM canonical_values WHERE entity_id=b.id AND key='language') BookLanguage,
                   @start StartMs, 0 Priority
            FROM reading_sync_pairs p
            JOIN media_assets b ON b.id=p.book_id JOIN media_assets a ON a.id=p.audio_id
            LEFT JOIN playback_inspection_cache i ON i.asset_id=a.id AND i.source_hash=a.content_hash
            WHERE p.book_id=@BookId AND p.audio_id=@AudioId AND p.revision=@Revision
              AND p.retry_at<=unixepoch() AND @position>=0 AND @position<p.duration_ms
              AND NOT EXISTS (SELECT 1 FROM reading_sync_windows WHERE book_id=@BookId
                  AND audio_id=@AudioId AND start_ms=@start)
            """, new { pair.BookId, pair.AudioId, pair.Revision, position, start = WindowStart(position) });
    }

    public SyncTask? Next(bool speech, bool bulk)
    {
        using var db = database.CreateConnection();
        return db.QueryFirstOrDefault<SyncTask>("""
            WITH turns AS (
                SELECT book_id, count(*) AS completed, count(*) FILTER (WHERE result_json <> '[]') AS hits,
                       count(*) FILTER (WHERE priority >= 4) AS deep
                FROM reading_sync_windows WHERE result_json IS NOT NULL GROUP BY book_id
            )
            SELECT p.book_id BookId, p.audio_id AudioId, p.revision Revision, p.duration_ms DurationMs,
                   b.file_path_root BookPath, a.file_path_root AudioPath,
                   i.metadata_json Inspection,
                   (SELECT value FROM canonical_values WHERE entity_id=a.id AND key='language') AudioLanguage,
                   (SELECT value FROM canonical_values WHERE entity_id=b.id AND key='language') BookLanguage,
                   COALESCE(w.start_ms,0) StartMs, COALESCE(w.priority,1) Priority
            FROM reading_sync_pairs p
            JOIN media_assets b ON b.id=p.book_id JOIN media_assets a ON a.id=p.audio_id
            LEFT JOIN turns t ON t.book_id=p.book_id
            LEFT JOIN playback_inspection_cache i ON i.asset_id=a.id AND i.source_hash=a.content_hash
            LEFT JOIN reading_sync_windows w ON w.book_id=p.book_id AND w.audio_id=p.audio_id AND w.result_json IS NULL
            WHERE p.retry_at<=unixepoch() AND (p.duration_ms=0 OR
                (@speech AND w.priority<=@maxPriority AND w.retry_at<=unixepoch()))
            -- Count turns across all recordings of a book. Give each new title up to
            -- three attempts at a first passage before returning to normal rounds.
            ORDER BY CASE WHEN w.priority=0 THEN 0 WHEN p.duration_ms=0 THEN 1
                          WHEN COALESCE(t.hits,0)=0 AND COALESCE(t.completed,0)<3 AND w.priority<=2 THEN 2
                          ELSE 2+w.priority END,
                     CASE WHEN w.priority>=4 THEN COALESCE(t.deep,0) ELSE COALESCE(t.completed,0) END,
                     p.book_id, CASE WHEN p.duration_ms<60000 THEN 1 ELSE 0 END,
                     CASE WHEN t.hits=0 AND w.start_ms=25000 THEN 0 ELSE 1 END,
                     w.priority, a.file_path_root, StartMs LIMIT 1
            """, new { speech, maxPriority = bulk ? 4 : 2 });
    }

    // Once the planned checks drain, bisect the largest remaining sampling gap
    // per book. Include misses as boundaries so silence cannot loop forever.
    // This also extends previously completed caches without discarding matches.
    public Task<bool> ExpandAsync(CancellationToken ct) =>
        database.ExecuteWriteAsync<bool>((db, tx, _) => db.Execute("""
            WITH gaps AS (
                SELECT w.book_id, w.audio_id, w.start_ms,
                       lead(w.start_ms,1,p.duration_ms) OVER (
                           PARTITION BY w.book_id,w.audio_id ORDER BY w.start_ms) - w.start_ms AS width
                FROM reading_sync_windows w JOIN reading_sync_pairs p USING(book_id,audio_id)
                WHERE p.duration_ms>0
            ), ranked AS (
                SELECT *, row_number() OVER (PARTITION BY book_id ORDER BY width DESC,audio_id,start_ms) AS turn
                FROM gaps WHERE width>60000
            )
            INSERT OR IGNORE INTO reading_sync_windows(book_id,audio_id,start_ms,priority)
            SELECT book_id,audio_id,start_ms+width/2,4 FROM ranked r
            WHERE turn=1 AND NOT EXISTS (
                SELECT 1 FROM reading_sync_windows w WHERE w.book_id=r.book_id AND w.result_json IS NULL)
            """, transaction: tx) > 0, ct);

    public Task SeedAsync(SyncTask task, long duration, IEnumerable<SyncWindow> windows, CancellationToken ct) =>
        database.ExecuteWriteAsync((db, tx, _) =>
        {
            if (db.Execute("""
                UPDATE reading_sync_pairs SET duration_ms=@duration
                WHERE book_id=@BookId AND audio_id=@AudioId AND revision=@Revision AND duration_ms=0
                """, new { task.BookId, task.AudioId, task.Revision, duration }, tx) == 0)
            {
                return;
            }

            // A listener can arrive while the first probe is still queued.
            // Drop impossible pre-probe samples before scheduling the decoder.
            db.Execute("""
                DELETE FROM reading_sync_windows
                WHERE book_id=@BookId AND audio_id=@AudioId AND start_ms>=@duration
                """, new { task.BookId, task.AudioId, duration }, tx);
            db.Execute("""
                INSERT OR IGNORE INTO reading_sync_windows(book_id,audio_id,start_ms,priority)
                VALUES (@BookId,@AudioId,@StartMs,@Priority)
                """, windows.Select(x => new { task.BookId, task.AudioId, x.StartMs, x.Priority }), tx);
        }, ct);

    public Task SavePredictionAsync(SyncTask task, string result, CancellationToken ct) =>
        database.ExecuteWriteAsync((db, tx, _) =>
        {
            // An explicit check may have joined the same window during inference.
            db.Execute("""
                INSERT INTO reading_sync_windows(book_id,audio_id,start_ms,priority,result_json)
                SELECT book_id,audio_id,@StartMs,0,@result FROM reading_sync_pairs
                WHERE book_id=@BookId AND audio_id=@AudioId AND revision=@Revision
                ON CONFLICT(book_id,audio_id,start_ms) DO UPDATE SET result_json=@result WHERE result_json IS NULL
                """, new { task.BookId, task.AudioId, task.StartMs, task.Revision, result }, tx);
        }, ct);

    public Task FinishAsync(SyncTask task, string? result, CancellationToken ct) =>
        database.ExecuteWriteAsync((db, tx, _) =>
        {
            if (result == null)
            {
                // A failed excerpt must not block a different position in the same file.
                db.Execute(task.DurationMs == 0 ? """
                    UPDATE reading_sync_pairs SET retry_at=unixepoch()+900
                    WHERE book_id=@BookId AND audio_id=@AudioId AND revision=@Revision
                    """ : """
                    UPDATE reading_sync_windows SET retry_at=unixepoch()+900
                    WHERE book_id=@BookId AND audio_id=@AudioId AND start_ms=@StartMs AND result_json IS NULL
                      AND EXISTS (SELECT 1 FROM reading_sync_pairs WHERE book_id=@BookId AND audio_id=@AudioId AND revision=@Revision)
                    """, task, tx);
                return;
            }
            var saved = db.Execute("""
                UPDATE reading_sync_windows SET result_json=@result
                WHERE book_id=@BookId AND audio_id=@AudioId AND start_ms=@StartMs
                  AND result_json IS NULL
                  AND EXISTS (SELECT 1 FROM reading_sync_pairs WHERE book_id=@BookId AND audio_id=@AudioId AND revision=@Revision)
                """, new { task.BookId, task.AudioId, task.StartMs, task.Revision, result }, tx);
            // An opening may contain music, a chapter heading or credits. Retry once inside
            // that section, never label the marker itself with the later passage.
            if (saved == 1 && result == "[]" && task.Priority == 1 && task.StartMs + 41000 <= task.DurationMs)
            {
                db.Execute("""
                    INSERT OR IGNORE INTO reading_sync_windows(book_id,audio_id,start_ms,priority)
                    SELECT @BookId,@AudioId,@StartMs+25000,2
                    WHERE NOT EXISTS (SELECT 1 FROM reading_sync_windows
                        WHERE book_id=@BookId AND audio_id=@AudioId AND priority=1
                          AND start_ms>@StartMs AND start_ms<@StartMs+41000)
                    """, task, tx);
            }
        }, ct);

    // Compare the profile's last read with all parts in one query. Never fall back to
    // an older chapter if the newest recording is inaccessible or has no verified match.
    public Guid? LatestNarration(Guid profile, Guid book)
    {
        using var db = database.CreateConnection();
        return db.QueryFirstOrDefault<Guid?>("""
            SELECT p.audio_id
            FROM reading_sync_pairs p
            JOIN user_states a ON a.asset_id=p.audio_id AND a.user_id=@profile
            JOIN media_assets m ON m.id=a.asset_id AND m.content_hash=a.content_hash
            LEFT JOIN user_states b ON b.asset_id=p.book_id AND b.user_id=@profile
            WHERE p.book_id=@book AND p.revision LIKE '2:%'
              AND (b.last_accessed IS NULL OR a.last_accessed>b.last_accessed)
            ORDER BY a.last_accessed DESC, p.audio_id LIMIT 1
            """, new { profile, book });
    }

    public IReadOnlyList<SyncPair> PairsFor(Guid asset)
    {
        using var db = database.CreateConnection();
        return db.Query<SyncPair>("""
            SELECT book_id BookId, audio_id AudioId, revision Revision FROM reading_sync_pairs
            WHERE (book_id=@asset OR audio_id=@asset) AND revision LIKE '2:%'
            """, new { asset }).AsList();
    }

    // A focused check lasts at most 24 seconds. Include one second either
    // side for the overlap reconciliation tolerance.
    public IReadOnlyList<string> Nearby(SyncPair pair, long target)
    {
        using var db = database.CreateConnection();
        return db.Query<string>("""
            SELECT w.result_json FROM reading_sync_windows w
            JOIN reading_sync_pairs p USING(book_id,audio_id)
            WHERE w.book_id=@BookId AND w.audio_id=@AudioId AND p.revision=@Revision
              AND w.start_ms BETWEEN @target-25000 AND @target+1000
              AND w.result_json IS NOT NULL AND w.result_json <> '[]' ORDER BY w.start_ms
            """, new { pair.BookId, pair.AudioId, pair.Revision, target }).AsList();
    }

    public IReadOnlyList<string> Results(Guid book, Guid audio)
    {
        using var db = database.CreateConnection();
        return db.Query<string>("""
            SELECT result_json FROM reading_sync_windows WHERE book_id=@book AND audio_id=@audio
              AND result_json IS NOT NULL AND result_json <> '[]' ORDER BY start_ms
            """, new { book, audio }).AsList();
    }

    // Start 2–6 seconds before the request. An overlapping second check
    // eight seconds earlier gives long sentences 10–14 seconds of lead-in.
    private static long WindowStart(long position) => Math.Max(0, position / 4000 * 4000 - 2000);

    public bool Pending(Guid book, Guid audio, long position)
    {
        using var db = database.CreateConnection();
        return db.ExecuteScalar<bool>("""
            SELECT EXISTS(SELECT 1 FROM reading_sync_windows
                WHERE book_id=@book AND audio_id=@audio AND start_ms=@start AND result_json IS NULL)
            """, new { book, audio, start = WindowStart(position) });
    }

    public Task<bool> RequestAsync(Guid book, Guid audio, long position, CancellationToken ct) =>
        database.ExecuteWriteAsync<bool>((db, tx, _) =>
        {
            var start = WindowStart(position);
            var queued = db.Execute("""
                INSERT INTO reading_sync_windows(book_id,audio_id,start_ms,priority)
                SELECT book_id,audio_id,@start,0 FROM reading_sync_pairs
                WHERE book_id=@book AND audio_id=@audio AND @position>=0 AND (duration_ms=0 OR @position<duration_ms)
                  AND (SELECT count(*) FROM reading_sync_windows WHERE book_id=@book AND audio_id=@audio AND priority=0 AND result_json IS NULL)<8
                ON CONFLICT(book_id,audio_id,start_ms) DO UPDATE SET priority=0,retry_at=CASE WHEN priority=0 THEN retry_at ELSE 0 END WHERE result_json IS NULL
                """, new { book, audio, position, start }, tx) != 0;
            if (queued)
            {
                PostCommitWakes.Note(WorkSignalKeys.ReadingSync);
            }

            return queued;
        }, ct);
}
