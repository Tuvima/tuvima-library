using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using MediaEngine.Contracts.Playback;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage.Playback;

public sealed record AdaptationSource(Guid Screen, Guid Book, Guid? Track, string ScreenPath,
    string BookPath, string Revision, bool Speech, bool LocalAi = false);

public sealed partial class AdaptationRepository(IDatabaseConnection database)
{
    private sealed class BookRow
    {
        public Guid AssetId { get; init; }
        public required string Title { get; init; }
        public string? Author { get; init; }
        public string? Year { get; init; }
    }

    // The access projection deliberately omits names. Resolve metadata only for the
    // authorized book assets, keeping alternate EPUB editions separate.
    public AdaptationBook[] FindBooks(IEnumerable<Guid> authorized, string query, CancellationToken ct)
    {
        using var db = database.CreateConnection();
        var matches = new List<AdaptationBook>();
        foreach (var ids in authorized.Distinct().Chunk(400))
        {
            ct.ThrowIfCancellationRequested();
            var books = db.Query<BookRow>(new CommandDefinition("""
                SELECT a.id AssetId, coalesce(wt.value,atitle.value,'') Title,
                    coalesce(wa.value,aa.value) Author, coalesce(ay.value,wy.value) Year
                FROM media_assets a JOIN editions e ON e.id=a.edition_id
                LEFT JOIN canonical_values wt ON wt.entity_id=e.work_id AND wt.key='title'
                LEFT JOIN canonical_values atitle ON atitle.entity_id=a.id AND atitle.key='title'
                LEFT JOIN canonical_values wa ON wa.entity_id=e.work_id AND wa.key='author'
                LEFT JOIN canonical_values aa ON aa.entity_id=a.id AND aa.key='author'
                LEFT JOIN canonical_values wy ON wy.entity_id=e.work_id AND wy.key='year'
                LEFT JOIN canonical_values ay ON ay.entity_id=a.id AND ay.key='year'
                WHERE a.id IN @ids AND a.status='Normal' AND a.is_orphaned=0
                  AND a.rendition_purpose='Original' AND lower(substr(a.file_path_root,-5))='.epub'
                """, new { ids = ids.Select(GuidSql.ToBlob).ToArray() }, cancellationToken: ct));
            matches.AddRange(books.Where(b => !string.IsNullOrWhiteSpace(b.Title) &&
                (b.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                 b.Author?.Contains(query, StringComparison.OrdinalIgnoreCase) == true))
                .Select(b => new AdaptationBook(b.AssetId, b.Title, b.Author, b.Year)));
        }
        return matches.OrderBy(b => b.Title).ThenBy(b => b.AssetId).Take(25).ToArray();
    }

    private sealed record ReviewState(Dictionary<int, AlignmentDecision> Decisions, Dictionary<int, EditionPosition> Corrections);

    // First-version caches stored only a dictionary of decisions.
    private static ReviewState Parse(string? json) =>
        json != null && json.Contains("\"Decisions\"", StringComparison.Ordinal)
            ? JsonSerializer.Deserialize<ReviewState>(json)!
            : new(JsonSerializer.Deserialize<Dictionary<int, AlignmentDecision>>(json ?? "{}")!, []);

    private sealed class SourceRow
    {
        public required string ScreenHash { get; init; }
        public required string BookHash { get; init; }
        public required string ScreenPath { get; init; }
        public required string BookPath { get; init; }
        public Guid? Track { get; init; }
        public string? Stamp { get; init; }
    }

    public AdaptationSource? Resolve(Guid screen, Guid book, Guid? track, bool speech, bool localAi = false)
    {
        using var db = database.CreateConnection();
        return Resolve(db, null, screen, book, track, speech, localAi);
    }

    private static AdaptationSource? Resolve(IDbConnection db, IDbTransaction? tx, Guid screen, Guid book, Guid? track, bool speech, bool localAi = false)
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
        if (row is { Track: null } && track == null && !speech)
        {
            // Many rips omit all language tags. Never assume the first unknown track
            // is English, or infer the spoken language from a subtitle.
            foreach (var id in db.Query<Guid>("""
                SELECT id FROM subtitle_index_tracks WHERE asset_id=@screen AND state='Indexed'
                    AND lower(coalesce(language,'')) IN ('','unknown','und') AND line_count>=20
                ORDER BY line_count DESC,id LIMIT 8
                """, new { screen }, tx))
            {
                var sample = db.Query<string>("SELECT text FROM subtitle_lines WHERE track_id=@id ORDER BY line_index LIMIT 80",
                    new { id }, tx);
                if (LooksEnglish(sample))
                {
                    return Resolve(db, tx, screen, book, id, false, localAi);
                }
            }
            // Prefer the established default above. A tagged translation can still
            // support a comparison when this cut has no English text track.
            var fallback = db.QueryFirstOrDefault<Guid?>("""
                SELECT id FROM subtitle_index_tracks WHERE asset_id=@screen AND state='Indexed' AND line_count>0
                  AND lower(language) NOT IN ('und','zxx','mul','unknown')
                  AND (lower(language) GLOB '[a-z][a-z]' OR lower(language) GLOB '[a-z][a-z][a-z]'
                    OR lower(language) GLOB '[a-z][a-z]-*' OR lower(language) GLOB '[a-z][a-z][a-z]-*')
                ORDER BY line_count DESC,id LIMIT 1
                """, new { screen }, tx);
            if (fallback.HasValue)
            {
                return Resolve(db, tx, screen, book, fallback, false, localAi);
            }
        }
        if (row == null || !row.BookPath.EndsWith(".epub", StringComparison.OrdinalIgnoreCase) ||
            (row.Track == null && !speech))
        {
            return null;
        }
        string Revision(int version)
        {
            var json = JsonSerializer.Serialize(new { Version = version, row.ScreenHash, row.BookHash, row.Track, row.Stamp, speech });
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        }
        // Speech proposals now include compressed scene matches. Leave any reviewed
        // list pinned, including other profiles' decisions and corrections.
        if (speech)
        {
            var previousSpeech = Revision(localAi ? 5 : 4);
            var original = Revision(localAi ? 3 : 2);
            var legacy = Revision(1);
            var existing = db.QueryFirstOrDefault<string>("""
                SELECT revision FROM adaptation_reviews WHERE screen_id=@screen AND book_id=@book
                AND (revision=@previousSpeech OR revision=@original OR (@localAi=0 AND revision=@legacy))
                ORDER BY revision=@legacy DESC, revision=@original DESC LIMIT 1
                """, new { screen, book, previousSpeech, original, legacy, localAi }, tx);
            return new(screen, book, row.Track, row.ScreenPath, row.BookPath,
                existing ?? Revision(localAi ? 7 : 6), true, localAi);
        }

        // Keep assisted proposals separate. Never replace an existing list or transfer decisions by index.
        if (localAi)
        {
            return new(screen, book, row.Track, row.ScreenPath, row.BookPath, Revision(3), speech, true);
        }

        // An existing decision references an immutable candidate by revision and index.
        // Pin reviewed lists rather than silently moving someone's approved position.
        var previous = Revision(1);
        var reviewed = db.ExecuteScalar<int>("""
            SELECT EXISTS(SELECT 1 FROM adaptation_reviews
                WHERE screen_id=@screen AND book_id=@book AND revision=@previous)
            """, new { screen, book, previous }, tx) != 0;
        return new(screen, book, row.Track, row.ScreenPath, row.BookPath, reviewed ? previous : Revision(2), speech);
    }

    internal static bool LooksEnglish(IEnumerable<string> sample)
    {
        var words = string.Join(" ", sample).ToLowerInvariant().Split(
            [' ', '\n', '\r', '.', ',', '!', '?', ':', '-', '"'], StringSplitOptions.RemoveEmptyEntries);
        var markers = words.Where(w => w is "the" or "you" or "your" or "this" or "that" or "they" or "with"
            or "are" or "and" or "what" or "for" or "have" or "was" or "she" or "but" or "from" or "who").ToArray();
        return words.Length >= 60 && markers.Distinct().Count() >= 7 && markers.Length * 12 >= words.Length;
    }

    // Only accessible, current comparisons of this exact book edition may contribute
    // evidence. Never read another profile's decisions or count alternate tracks twice.
    public IReadOnlyList<AdaptationCandidate[]> OtherScreens(Guid screen, Guid book,
        IReadOnlySet<Guid> allowed, CancellationToken ct, bool localAi = false)
    {
        using var db = database.CreateConnection();
        var ids = db.Query<Guid>("SELECT DISTINCT screen_id FROM adaptation_alignments WHERE book_id=@book AND screen_id<>@screen ORDER BY screen_id",
            new { screen, book });
        var result = new List<AdaptationCandidate[]>();
        foreach (var id in ids.Where(allowed.Contains).Take(256))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var speech in new[] { false, true })
            {
                var source = Resolve(db, null, id, book, null, speech, localAi);
                if (source == null)
                {
                    continue;
                }

                var json = db.QuerySingleOrDefault<string>("""
                    SELECT positions FROM adaptation_alignments
                    WHERE screen_id=@id AND book_id=@book AND revision=@Revision
                    """, new { id, book, source.Revision });
                if (json == null)
                {
                    continue;
                }

                result.Add(JsonSerializer.Deserialize<AdaptationCandidate[]>(json)!);
                break;
            }
        }
        return result;
    }

    private static bool Current(IDbConnection db, IDbTransaction? tx, AdaptationSource source) =>
        Resolve(db, tx, source.Screen, source.Book, source.Track, source.Speech, source.LocalAi) == source;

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

    // Only reviews by this profile on this file are eligible. Rebuild the current default-track
    // revision in each editor mode, rather than trusting old positions after an edition change.
    public (AdaptationSource Source, EditionPosition Book, long Start)? KeptScene(Guid screen, Guid profile,
        IReadOnlySet<Guid> visibleBooks, long atMs, CancellationToken ct)
    {
        if (profile == Guid.Empty || atMs < 0 || visibleBooks.Count == 0)
        {
            return null;
        }
        using var db = database.CreateConnection();
        var books = db.Query<Guid>(new CommandDefinition("""
            SELECT DISTINCT book_id FROM adaptation_reviews
            WHERE screen_id=@screen AND profile_id=@profile ORDER BY book_id
            """, new { screen, profile }, cancellationToken: ct));
        var found = new List<(AdaptationSource Source, EditionPosition Book, long Start)>();
        foreach (var book in books.Where(visibleBooks.Contains))
        {
            foreach (var (speech, ai) in new[] { (false, false), (false, true), (true, false), (true, true) })
            {
                ct.ThrowIfCancellationRequested();
                var source = Resolve(db, null, screen, book, null, speech, ai);
                if (source == null || Read(source, profile) is not { } list)
                {
                    continue;
                }
                foreach (var scene in list.Candidates.Where(c => c.Decision == AlignmentDecision.Keep &&
                    c.Screen.Start <= atMs && atMs - c.Screen.Start < 45000))
                {
                    found.Add((source, scene.Book, scene.Screen.Start));
                }
            }
        }
        if (found.Count == 0)
        {
            return null;
        }
        var latest = found.MaxBy(x => x.Start);
        // If reviews disagree about the destination, never silently pick an edition or correction.
        return found.Any(x => x.Start == latest.Start && (x.Source.Book != latest.Source.Book || x.Book != latest.Book))
            ? null : latest;
    }

    // Only inspect pairs this profile reviewed. Never infer a scene from chapter or title alone.
    public (AdaptationSource Source, EditionPosition Book, EditionPosition Screen)? KeptPassage(
        Guid book, Guid profile, IReadOnlySet<Guid> visibleScreens, int spine, int word, CancellationToken ct)
    {
        if (profile == Guid.Empty || spine < 0 || word < 0 || visibleScreens.Count == 0)
        {
            return null;
        }
        using var db = database.CreateConnection();
        var screens = db.Query<Guid>(new CommandDefinition("""
            SELECT DISTINCT screen_id FROM adaptation_reviews
            WHERE book_id=@book AND profile_id=@profile ORDER BY screen_id
            """, new { book, profile }, cancellationToken: ct));
        (AdaptationSource Source, EditionPosition Book, EditionPosition Screen)? found = null;
        foreach (var screen in screens.Where(visibleScreens.Contains))
        {
            foreach (var (speech, ai) in new[] { (false, false), (false, true), (true, false), (true, true) })
            {
                ct.ThrowIfCancellationRequested();
                var source = Resolve(db, null, screen, book, null, speech, ai);
                if (source == null || Read(source, profile) is not { } list)
                {
                    continue;
                }
                foreach (var c in list.Candidates.Where(c => c.Decision == AlignmentDecision.Keep &&
                    c.Book.Kind == PlacementKind.Passage && c.Book.IsValid() && c.Book.SpineIndex == spine &&
                    c.Book.Start <= word && word <= c.Book.End && c.Screen.Kind == PlacementKind.Time &&
                    c.Screen.IsValid() && c.Screen.End != null))
                {
                    if (found is { } prior && (prior.Source.Screen != screen || prior.Screen != c.Screen || prior.Book != c.Book))
                    {
                        return null;
                    }
                    found = (source, c.Book, c.Screen);
                }
            }
        }
        return found;
    }

    // An absence is a separate assertion about a particular pair of files. Never turn
    // an unreviewed gap, a rejected candidate or a different cut into that assertion.
    public (AdaptationSource Source, AdaptationCandidate Item)? ConfirmedAbsence(Guid asset, Guid profile,
        IReadOnlySet<Guid> counterparts, int? spine, long position, CancellationToken ct)
    {
        if (profile == Guid.Empty || position < 0 || spine < 0 || counterparts.Count == 0)
        {
            return null;
        }
        var reading = spine != null;
        var decision = reading ? AlignmentDecision.PassageOmitted : AlignmentDecision.ScreenOnly;
        using var db = database.CreateConnection();
        var ids = db.Query<Guid>(new CommandDefinition(reading
            ? "SELECT DISTINCT screen_id FROM adaptation_reviews WHERE book_id=@asset AND profile_id=@profile"
            : "SELECT DISTINCT book_id FROM adaptation_reviews WHERE screen_id=@asset AND profile_id=@profile",
            new { asset, profile }, cancellationToken: ct));
        (AdaptationSource Source, AdaptationCandidate Item)? found = null;
        foreach (var id in ids.Where(counterparts.Contains))
        {
            foreach (var (speech, ai) in new[] { (false, false), (false, true), (true, false), (true, true) })
            {
                ct.ThrowIfCancellationRequested();
                var source = Resolve(db, null, reading ? id : asset, reading ? asset : id, null, speech, ai);
                if (source == null || Read(source, profile) is not { } result)
                {
                    continue;
                }
                foreach (var item in result.Candidates)
                {
                    var span = reading ? item.Book : item.Screen;
                    if (!span.IsValid() || span.SpineIndex != spine || span.End is not long end ||
                        position < span.Start || position > end || !reading && position - span.Start >= 45000)
                    {
                        continue;
                    }
                    if (item.Decision == AlignmentDecision.Keep)
                    {
                        return null;
                    }
                    if (item.Decision != decision || !reading && source.Track == null)
                    {
                        continue;
                    }
                    if (found != null)
                    {
                        return null;
                    }
                    found = (source, item);
                }
            }
        }
        return found;
    }

    // Different cuts can place the same passage at unrelated clocks. Only the same kept
    // book span in both cuts is evidence. Never interpolate between scenes.
    public (AdaptationSource Source, long Start)? SamePassage(Guid screen, Guid profile, Guid book, EditionPosition passage)
    {
        var matches = new List<(AdaptationSource Source, long Start)>();
        foreach (var ai in new[] { false, true })
        {
            var source = Resolve(screen, book, null, false, ai);
            if (source == null || Read(source, profile) is not { } list)
            {
                continue;
            }

            foreach (var candidate in list.Candidates.Where(c => c.Decision == AlignmentDecision.Keep &&
                c.Book == passage && c.Screen.IsValid()))
            {
                matches.Add((source, candidate.Screen.Start));
            }
        }
        return matches.Count == 1 ? matches[0] : null;
    }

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
        var state = Parse(row.Decisions);
        return new(source.Screen, source.Book, source.Track, source.Revision, source.Speech, row.Version,
            candidates.Select(c => c with
            {
                Decision = state.Decisions.GetValueOrDefault(c.Index),
                Book = state.Corrections.GetValueOrDefault(c.Index) ?? c.Book,
                Corrected = state.Corrections.ContainsKey(c.Index)
            }).ToArray());
    }

    public Task<bool> ReviewAsync(Guid screen, AdaptationReview edit, CancellationToken ct) =>
        database.ExecuteWriteAsync((db, tx, _) =>
        {
            if (edit.Replacement != null && (edit.Decision is not (AlignmentDecision.Keep or AlignmentDecision.PassageOmitted) ||
                edit.Replacement.Kind != PlacementKind.Passage || !edit.Replacement.IsValid()) ||
                edit.Index < 0 || !Enum.IsDefined(edit.Decision) || edit.ExpectedVersion < 0)
            {
                return false;
            }
            var source = Resolve(db, tx, screen, edit.BookAssetId, edit.SubtitleTrackId, edit.UseSpeech, edit.UseLocalAi);
            if (source == null || source.Revision != edit.Revision)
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
            var changes = Parse(current);
            changes.Decisions[edit.Index] = edit.Decision;
            if (edit.Replacement != null)
            {
                changes.Corrections[edit.Index] = edit.Replacement;
            }
            else if (edit.Decision == AlignmentDecision.Pending)
            {
                changes.Corrections.Remove(edit.Index);
            }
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
