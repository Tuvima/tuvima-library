using Dapper;
using MediaEngine.Storage.Contracts;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage;

public sealed record WorldFile
{
    public Guid Work { get; init; }
    public Guid Asset { get; init; }
    public Guid Edition { get; init; }
    public string Library { get; init; } = "";
    public string Hash { get; init; } = "";
    public string Media { get; init; } = "";
    public string Label { get; init; } = "";
    public double? Position { get; init; }
}

public sealed record WorldSlot(string Slot, string Version, string State, long? Expires = null);

public sealed record WorldChange
{
    public Guid Guide { get; init; }
    public Guid Operation { get; init; }
    public string Fingerprint { get; init; } = "";
    public long Revision { get; init; }
    public string Accepted { get; init; } = "";
    public Guid? Reverses { get; init; }
    public Guid? Character { get; init; }
    public Guid? Craft { get; init; }
    public string? Person { get; init; }
    public string? Vessel { get; init; }
    public string? Kind { get; init; }
    public string? Role { get; init; }
    public string? Citation { get; init; }
    public string Subject { get; init; } = "individual";
    public string Relation { get; init; } = "Crew";
    public string? Illustration { get; init; }
    public string? Origin { get; init; }
    public string? Replaces { get; init; }
    public int? Reveal { get; init; }
}

/// <summary>Hold a connection across the external authorization decision. SQLite's data_version
/// changes on another connection's commit. Recheck it under the writer lock to close the race
/// without blocking the writer on asynchronous permission lookups.</summary>
public sealed class PrivateWorldStore(IDatabaseConnection database) : IDisposable
{
    private readonly SqliteConnection _observer = database.CreateConnection();
    private long Version => _observer.ExecuteScalar<long>("PRAGMA data_version");
    private long _version;
    public void Observe() => _version = Version;
    public void Dispose() => _observer.Dispose();

    public WorldFile? Resolve(Guid title, Guid owner) =>
        Candidates(title, owner).SingleOrDefault();

    public IReadOnlyList<WorldFile> Candidates(Guid? title, Guid owner) =>
        _observer.Query<WorldFile>("""
            SELECT w.id Work, a.id Asset, e.id Edition, a.library_id Library,
                   a.content_hash Hash, w.media_type Media, s.progress_pct Position,
                   COALESCE((SELECT value FROM canonical_values WHERE entity_id=a.id AND key='title'),
                            (SELECT value FROM canonical_values WHERE entity_id=w.id AND key='title'),w.media_type)
                   || ' · ' || COALESCE(NULLIF(e.format_label,''),w.media_type) Label
            FROM works w JOIN editions e ON e.work_id=w.id JOIN media_assets a ON a.edition_id=e.id
            LEFT JOIN user_states s ON s.asset_id=a.id AND s.user_id=@owner
            WHERE (w.id=@title OR a.id=@title OR (@title IS NULL AND EXISTS (
                   SELECT 1 FROM private_world_changes c WHERE c.profile_id=@owner AND c.work_id=w.id
                   AND c.asset_id=a.id AND c.source_hash=a.content_hash)))
              AND w.media_type IN ('Books','Movies','Comics','Audiobooks','Music','TV')
              AND w.ownership='Owned' AND w.is_catalog_only=0 AND a.status='Normal'
              AND a.is_orphaned=0 AND a.library_id IS NOT NULL AND a.rendition_purpose='Original'
            ORDER BY Label, a.id
            """, new { title, owner }).AsList();

    public IReadOnlyList<WorldChange> Read(WorldFile file, Guid owner) =>
        _observer.Query<WorldChange>("""
            SELECT guide_id Guide, operation_id Operation, request_hash Fingerprint, revision Revision,
                   accepted_at Accepted, reverses Reverses, character_id Character, craft_id Craft,
                   character_name Person, craft_name Vessel, craft_type Kind, crew_role Role,
                   citation Citation, reveal_pct Reveal, subject_type Subject, relation Relation,
                   illustration Illustration, replaces_operation Replaces, draft_origin Origin
            FROM private_world_changes WHERE profile_id=@owner AND work_id=@Work
              AND asset_id=@Asset AND source_hash=@Hash ORDER BY revision
            """, new { owner, file.Work, file.Asset, file.Hash }).AsList();

    public bool Unchanged => Version == _version;

    public WorldSlot? GetSlot(Guid owner, string slot) =>
        _observer.QueryFirstOrDefault<WorldSlot>("""
            SELECT slot Slot,version Version,state State,expires Expires FROM private_world_drafts
            WHERE profile_id=@owner AND slot=@slot
            """, new { owner, slot });

    // The observer spans policy resolution, authorization and the final compare and write.
    // A failed assertion insert rolls back the decision and receipt together.
    public Task<bool> CommitAsync(Guid owner, long now, WorldSlot[] slots, CancellationToken ct, WorldFile? file = null, WorldChange? row = null) =>
        database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (!Unchanged)
            {
                return false;
            }

            if (file != null && row != null && !Insert(connection, transaction, owner, file, row))
            {
                return false;
            }

            connection.Execute("DELETE FROM private_world_drafts WHERE profile_id=@owner AND expires<=@now", new { owner, now }, transaction);
            foreach (var slot in slots)
            {
                connection.Execute("""
                    INSERT INTO private_world_drafts(profile_id,slot,version,state,expires)
                    VALUES(@owner,@Slot,@Version,@State,@Expires)
                    ON CONFLICT(profile_id,slot) DO UPDATE SET version=excluded.version,state=excluded.state,expires=excluded.expires
                    """, new { owner, slot.Slot, slot.Version, slot.State, slot.Expires }, transaction);
            }
            return true;
        }, ct);

    public Task<bool> AppendAsync(WorldFile file, Guid owner, WorldChange row, CancellationToken ct) =>
        database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (!Unchanged)
            {
                return false;
            }

            return Insert(connection, transaction, owner, file, row);
        }, ct);

    private static bool Insert(SqliteConnection connection, SqliteTransaction transaction, Guid owner, WorldFile file, WorldChange row) =>
            connection.Execute("""
                INSERT INTO private_world_changes
                (profile_id,work_id,asset_id,source_hash,guide_id,operation_id,request_hash,revision,accepted_at,
                 reverses,character_id,craft_id,character_name,craft_name,craft_type,crew_role,citation,reveal_pct,
                 subject_type,relation,illustration,replaces_operation,draft_origin)
                SELECT @owner,@Work,@Asset,@Hash,@Guide,@Operation,@Fingerprint,
                       1+(SELECT coalesce(max(revision),0) FROM private_world_changes
                          WHERE profile_id=@owner AND work_id=@Work),@Accepted,
                       @Reverses,@Character,@Craft,@Person,@Vessel,@Kind,@Role,@Citation,@Reveal,
                       @Subject,@Relation,@Illustration,@Replaces,@Origin
                WHERE @Revision=1+(SELECT coalesce(max(revision),0) FROM private_world_changes
                                   WHERE profile_id=@owner AND work_id=@Work AND asset_id=@Asset AND source_hash=@Hash)
                """, new
            {
                owner,
                file.Work,
                file.Asset,
                file.Hash,
                row.Guide,
                row.Operation,
                row.Fingerprint,
                row.Revision,
                row.Accepted,
                row.Reverses,
                row.Character,
                row.Craft,
                row.Person,
                row.Vessel,
                row.Kind,
                row.Role,
                row.Citation,
                row.Reveal,
                row.Subject,
                row.Relation,
                row.Illustration,
                row.Replaces,
                row.Origin
            }, transaction) == 1;
}
