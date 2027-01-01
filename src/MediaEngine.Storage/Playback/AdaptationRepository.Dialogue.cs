using System.Text.Json;
using Dapper;
using MediaEngine.Contracts.Playback;

namespace MediaEngine.Storage.Playback;

public sealed partial class AdaptationRepository
{
    // Both Wikidata predicates are stored from adaptation to original. Walk up
    // the episode/season hierarchy, but never substitute the series for a file.
    public Guid[] LinkedAssets(Guid asset, bool reading, IReadOnlySet<Guid> visible, CancellationToken ct)
    {
        using var db = database.CreateConnection();
        var source = reading ? "object_qid" : "subject_qid";
        var target = reading ? "subject_qid" : "object_qid";
        var ids = db.Query<Guid>(new CommandDefinition($"""
            WITH origin AS (
                SELECT w.id, w.parent_work_id parent, parent.parent_work_id grandparent
                FROM media_assets a JOIN editions e ON e.id=a.edition_id JOIN works w ON w.id=e.work_id
                LEFT JOIN works parent ON parent.id=w.parent_work_id
                WHERE a.id=@asset AND w.rejected_at IS NULL AND w.placement_unmatched=0
                  AND {VaultSql.NotVaultAnyEntity("a.id")}
            ), links AS (
                SELECT DISTINCT dest.id FROM origin o
                JOIN works src ON src.id=o.id OR (@reading=0 AND src.id IN (o.parent,o.grandparent))
                JOIN entity_relationships edge ON edge.{source}=src.wikidata_qid
                JOIN works dest ON dest.wikidata_qid=edge.{target}
                WHERE edge.relationship_type IN ('based_on','derivative_work')
                  AND edge.is_supplemental=0 AND edge.source_provider='wikidata'
                  AND src.wikidata_qid<>dest.wikidata_qid
                  AND src.rejected_at IS NULL AND dest.rejected_at IS NULL
                  AND src.placement_unmatched=0 AND dest.placement_unmatched=0
                  AND src.match_level='work' AND dest.match_level='work'
                  AND NOT EXISTS (SELECT 1 FROM canonical_values v WHERE v.entity_id IN (src.id,dest.id,@asset)
                      AND v.key='wikidata_qid' AND (v.is_conflicted=1 OR v.needs_review=1))
            ), related AS (
                SELECT id FROM links
                UNION SELECT id FROM works WHERE @reading=1 AND parent_work_id IN (SELECT id FROM links)
                UNION SELECT id FROM works WHERE @reading=1 AND parent_work_id IN
                    (SELECT id FROM works WHERE parent_work_id IN (SELECT id FROM links))
            )
            SELECT a.id FROM related r JOIN works w ON w.id=r.id
            JOIN editions e ON e.work_id=w.id JOIN media_assets a ON a.edition_id=e.id
            WHERE w.rejected_at IS NULL AND w.placement_unmatched=0 AND a.id<>@asset
              AND a.status='Normal' AND a.is_orphaned=0 AND a.rendition_purpose='Original'
              AND NOT EXISTS (SELECT 1 FROM canonical_values v WHERE v.entity_id IN (w.id,a.id)
                  AND v.key='wikidata_qid' AND (v.is_conflicted=1 OR v.needs_review=1))
              AND {VaultSql.NotVaultAnyEntity("a.id")}
            ORDER BY a.id
            """, new { asset, reading }, cancellationToken: ct));
        return ids.Where(visible.Contains).Take(65).ToArray();
    }

    public (Guid Id, string Language, string Stamp)[] DialogueTracks(Guid screen)
    {
        using var db = database.CreateConnection();
        return db.Query<(Guid, string, string)>("""
            SELECT id, coalesce(language,''), source_stamp FROM subtitle_index_tracks
            WHERE asset_id=@screen AND state='Indexed' AND line_count BETWEEN 1 AND 12000
            ORDER BY line_count DESC,id LIMIT 32
            """, new { screen }).ToArray();
    }

    // Preserve every existing review index, including other profiles' edits.
    // Store only coordinates and evidence, never snippets or profile decisions.
    public Task<bool> AppendSuggestionAsync(AdaptationSource source, AdaptationCandidate item, CancellationToken ct) =>
        database.ExecuteWriteAsync((db, tx, _) =>
        {
            if (!Current(db, tx, source) || item.Decision != AlignmentDecision.Pending ||
                item.Evidence != AlignmentEvidence.Similarity || !item.Screen.IsValid() || !item.Book.IsValid())
            {
                return false;
            }
            var json = db.QuerySingleOrDefault<string>("""
                SELECT positions FROM adaptation_alignments
                WHERE screen_id=@Screen AND book_id=@Book AND revision=@Revision
                """, new { source.Screen, source.Book, source.Revision }, tx);
            if (json == null)
            {
                return false;
            }
            var items = JsonSerializer.Deserialize<List<AdaptationCandidate>>(json)!;
            if (items.Any(c => c.Book == item.Book && c.Screen == item.Screen))
            {
                return true;
            }
            if (items.Count >= 60)
            {
                return false;
            }
            items.Add(item with { Index = items.Count });
            return db.Execute("""
                UPDATE adaptation_alignments SET positions=@positions
                WHERE screen_id=@Screen AND book_id=@Book AND revision=@Revision
                """, new { source.Screen, source.Book, source.Revision, positions = JsonSerializer.Serialize(items) }, tx) == 1;
        }, ct);

    // A corrected match owns both its original and replacement span. A rejected
    // proposal must not reappear via a different alignment mode on the same pair.
    public bool CanSuggest(AdaptationSource source, Guid profile, AdaptationCandidate candidate)
    {
        using var db = database.CreateConnection();
        if (profile == Guid.Empty || Resolve(db, null, source.Screen, source.Book, null, false) != source)
        {
            return false;
        }
        var reviews = db.Query<Cached>("""
            SELECT a.positions Positions,r.decisions Decisions,r.version Version
            FROM adaptation_reviews r JOIN adaptation_alignments a
              ON a.screen_id=r.screen_id AND a.book_id=r.book_id AND a.revision=r.revision
            WHERE r.screen_id=@Screen AND r.book_id=@Book AND r.profile_id=@profile
            """, new { source.Screen, source.Book, profile });
        static bool Overlaps(EditionPosition a, EditionPosition b) =>
            a.SpineIndex == b.SpineIndex && a.Start <= b.End && b.Start <= a.End;
        foreach (var review in reviews)
        {
            var state = Parse(review.Decisions);
            foreach (var item in JsonSerializer.Deserialize<AdaptationCandidate[]>(review.Positions)!)
            {
                if (state.Decisions.GetValueOrDefault(item.Index) != AlignmentDecision.Pending &&
                    (Overlaps(item.Screen, candidate.Screen) || Overlaps(item.Book, candidate.Book) ||
                     state.Corrections.TryGetValue(item.Index, out var edit) && Overlaps(edit, candidate.Book)))
                {
                    return false;
                }
            }
        }
        return true;
    }
}
