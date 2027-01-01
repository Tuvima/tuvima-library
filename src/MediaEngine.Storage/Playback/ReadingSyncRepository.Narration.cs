using Dapper;
using MediaEngine.Domain;

namespace MediaEngine.Storage.Playback;

public sealed class NarrationSample
{
    public Guid Asset { get; init; }
    public required string Path { get; init; }
    public required string Hash { get; init; }
    public required string Work { get; init; }
    public required string Universe { get; init; }
    public string? Recording { get; init; }
    public string? Language { get; init; }
    public long Duration { get; init; }
    public int Samples { get; init; }
    public required string Hits { get; init; }

    public long StartSeconds => new NarrationPlan(Duration).Window(Samples).Start;
    public long LengthSeconds => new NarrationPlan(Duration).Window(Samples).Length;
}

// Keep every previously persisted checkpoint at its original offset. After all
// full rounds, read the opening and the seams between thirds exactly once.
public readonly record struct NarrationPlan(long Seconds)
{
    private long Lanes => Math.Clamp(Seconds / 32, 1, 3);
    private long Span => Seconds / Lanes;
    private long Rounds => (Span - 8) / 24;
    private long Regular => Rounds * Lanes;
    private long Gap => Span - Rounds * 24;
    private long Tail => Gap - 8 + Seconds % Lanes;

    public long Count => Seconds < 32 ? 0 : Regular + Lanes + (Tail > 0 ? 1 : 0);

    public (long Start, long Length) Window(long index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
        if (index < Regular)
        {
            return (8 + Span * (index % Lanes) + index / Lanes * 24, 24);
        }
        var lane = index - Regular;
        return lane == 0 ? (0, 8) : (lane * Span + 8 - Gap, lane == Lanes ? Tail : Gap);
    }

    public long Covered(long completed)
    {
        if (completed >= Count)
        {
            return Count == 0 ? 0 : Seconds;
        }
        return completed <= Regular ? Math.Max(0, completed) * 24 : Regular * 24 + 8 + (completed - Regular - 1) * Gap;
    }
}

public sealed partial class ReadingSyncRepository
{
    // Give each track a first pass before filling gaps. Avoid repeated clips on short tracks.
    public NarrationSample? NextNarration(CancellationToken ct)
    {
        using var db = database.CreateConnection();
        db.CreateFunction("narration_windows", static (long duration) => new NarrationPlan(duration).Count, isDeterministic: true);
        return db.QueryFirstOrDefault<NarrationSample>(new CommandDefinition("""
            SELECT a.id Asset, a.file_path_root Path, a.content_hash Hash,
                   w.wikidata_qid Work, c.universe_qid Universe,
                   (SELECT value FROM canonical_values WHERE entity_id=a.id AND key='audiobook_recording_key') Recording,
                   (SELECT value FROM canonical_values WHERE entity_id=a.id AND key='language') Language,
                   CAST(d.value AS INTEGER) Duration, coalesce(n.samples,0) Samples, coalesce(n.hits,'[]') Hits
            FROM works w
            JOIN collections c ON c.id=w.collection_id
            JOIN editions e ON e.work_id=w.id
            JOIN media_assets a ON a.edition_id=e.id
            JOIN canonical_values d ON d.entity_id=a.id AND d.key='duration_sec'
            LEFT JOIN narration_evidence n ON n.asset_id=a.id AND n.content_hash=a.content_hash
                AND n.universe_qid=c.universe_qid AND n.work_qid=w.wikidata_qid
            WHERE w.media_type='Audiobooks' AND w.wikidata_qid LIKE 'Q%' AND c.universe_qid LIKE 'Q%'
              AND a.is_orphaned=0 AND a.derived_from_asset_id IS NULL
              AND coalesce(n.retry_after,0)<=unixepoch()
              AND CAST(d.value AS INTEGER)>=32
              AND coalesce(n.samples,0)<narration_windows(CAST(d.value AS INTEGER))
              AND NOT EXISTS (SELECT 1 FROM vault_libraries v WHERE v.library_id=a.library_id COLLATE NOCASE)
              AND NOT EXISTS (SELECT 1 FROM subtitle_index_tracks t WHERE t.asset_id=a.id AND t.state='Indexed')
              AND EXISTS (SELECT 1 FROM fictional_entities f WHERE f.fictional_universe_qid=c.universe_qid
                          AND f.entity_sub_type='Character' AND f.added_by_user=0)
            -- First cover every track, then revisit scenes with character evidence
            -- for two extra rounds before expanding the rest of the recording.
            ORDER BY CASE WHEN coalesce(n.samples,0)<3 THEN 0
                          WHEN n.samples<9 AND n.hits<>'[]' THEN 1 ELSE 2 END,
                     coalesce(n.samples,0), a.id LIMIT 1
            """, cancellationToken: ct));
    }

    public (Guid Id, string Name)[] NarrationCast(string universe)
    {
        using var db = database.CreateConnection();
        return db.Query<(Guid, string)>("""
            WITH roster AS (
                SELECT id,label FROM fictional_entities WHERE fictional_universe_qid=@universe
                  AND entity_sub_type='Character' AND added_by_user=0 ORDER BY id LIMIT 512
            )
            SELECT id,label FROM roster
            UNION ALL
            SELECT r.id,m.claim_value FROM roster r JOIN metadata_claims m ON m.entity_id=r.id
            WHERE m.provider_id=@provider AND m.claim_key=@key AND m.is_current=1
            """, new { universe, provider = WellKnownProviders.Wikidata, key = MetadataFieldConstants.NarrationName }).ToArray();
    }

    // Reserve before reading the cast. If a roster change invalidates the row during inference,
    // the final UPDATE cannot resurrect stale evidence. Interrupted reservations expire.
    public Task ReserveAsync(NarrationSample sample, CancellationToken ct) =>
        database.ExecuteWriteAsync((db, tx, _) =>
        {
            db.Execute("""
                INSERT INTO narration_evidence(asset_id,content_hash,work_qid,universe_qid,samples,hits,retry_after)
                SELECT id,@Hash,@Work,@Universe,@Samples,@Hits,unixepoch()+600 FROM media_assets
                WHERE id=@Asset AND content_hash=@Hash AND (@Samples=0 OR EXISTS
                    (SELECT 1 FROM narration_evidence WHERE asset_id=@Asset AND samples=@Samples))
                ON CONFLICT(asset_id) DO UPDATE SET content_hash=@Hash,work_qid=@Work,
                    universe_qid=@Universe,samples=@Samples,hits=@Hits,retry_after=excluded.retry_after
                """, sample, tx);
        }, ct);

    public Task FinishNarrationAsync(NarrationSample sample, string hits, CancellationToken ct) =>
        database.ExecuteWriteAsync((db, tx, _) =>
        {
            db.Execute("""
                UPDATE narration_evidence SET hits=@hits,samples=samples+1,retry_after=0
                WHERE asset_id=@Asset AND content_hash=@Hash AND work_qid=@Work AND universe_qid=@Universe
                  AND samples=@Samples
                """, new { hits, sample.Asset, sample.Hash, sample.Work, sample.Universe, sample.Samples }, tx);
        }, ct);
}
