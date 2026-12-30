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

public sealed record LocalMark
{
    public Guid? Personal { get; init; }
    public string Kind { get; init; } = "";
    public double Position { get; init; }
    public string? Locator { get; init; }
    public string Category { get; init; } = "";
    public string Label { get; init; } = "";
}

public sealed record HouseholdWorld(string Hash, string Version, string State);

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
    public string? AnchorKind { get; init; }
    public double AnchorPosition { get; init; }
    public string? AnchorLocator { get; init; }
}

/// <summary>Hold a connection across the external authorization decision. SQLite's data_version
/// changes on another connection's commit. Recheck it under the writer lock to close the race
/// without blocking the writer on asynchronous permission lookups.</summary>
public sealed partial class PrivateWorldStore(IDatabaseConnection database) : IDisposable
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
                   AND c.asset_id=a.id AND c.source_hash=a.content_hash
                   UNION ALL SELECT 1 FROM household_worlds h WHERE h.profile_id=@owner AND h.asset_id=a.id
                   AND h.source_hash=a.content_hash)))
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
                   illustration Illustration, replaces_operation Replaces, draft_origin Origin,
                   m.kind AnchorKind, m.seconds AnchorPosition, m.locator AnchorLocator
            FROM private_world_changes c
            LEFT JOIN lens_marks m ON m.profile_id=@owner AND m.sender=@owner AND m.asset_id=@Asset
                AND m.source_hash=@Hash AND m.category='World' AND m.source_id=c.operation_id
            WHERE c.profile_id=@owner AND work_id=@Work
              AND c.asset_id=@Asset AND c.source_hash=@Hash ORDER BY revision
            """, new { owner, file.Work, file.Asset, file.Hash }).AsList();

    public WorldChange? ReadAnchor(WorldFile file, Guid owner, Guid bookmark) => _observer.QuerySingleOrDefault<WorldChange>("""
        SELECT position_kind AnchorKind, position_seconds AnchorPosition, locator AnchorLocator
        FROM audiobook_bookmarks WHERE id=@bookmark AND profile_id=@owner
            AND work_id=@Work AND asset_id=@Asset AND is_global=0
        """, new { owner, bookmark, file.Asset, file.Work });

    public bool SameHousehold(Guid sender, Guid recipient) => _observer.ExecuteScalar<bool>("""
        SELECT EXISTS(SELECT 1 FROM profiles a JOIN profiles b ON b.household_id=a.household_id
                      WHERE a.id=@sender AND b.id=@recipient)
        """, new { sender, recipient });

    public IReadOnlyList<LocalMark> Marks(WorldFile file, Guid viewer, double? seconds, int? page, string? locator, bool earlier = false) =>
        _observer.Query<LocalMark>("""
            WITH marks AS (
                SELECT CASE WHEN is_global=0 THEN id END Personal,
                       CASE WHEN is_global=1 THEN 'Library' ELSE 'Personal' END Category,
                       coalesce(label,'') Label, position_kind kind, position_seconds at_time, locator place
                FROM audiobook_bookmarks WHERE asset_id=@Asset AND work_id=@Work AND (profile_id=@viewer OR is_global=1)
                  AND (notebook_hash IS NULL OR notebook_hash=@Hash)
                  AND (position_kind!='time' OR end_seconds IS NULL OR end_seconds<=@seconds)
                UNION ALL
                SELECT NULL,category,label,kind,seconds,locator FROM lens_marks m
                WHERE asset_id=@Asset AND source_hash=@Hash AND profile_id=@viewer
                  AND NOT EXISTS(SELECT 1 FROM private_world_changes c WHERE c.profile_id=@viewer
                      AND c.asset_id=@Asset AND c.operation_id=m.source_id)
                  AND (sender=@viewer OR EXISTS(SELECT 1 FROM profiles a JOIN profiles b ON b.household_id=a.household_id
                      WHERE a.id=sender AND b.id=@viewer))
            )
            SELECT Personal,Category,Label,kind Kind,at_time Position,place Locator FROM marks
            WHERE (kind='time' AND at_time<=@seconds AND (@earlier OR at_time>@seconds-45))
               OR (kind='page' AND at_time<=@page AND (@earlier OR at_time=@page))
               OR (kind='text' AND (@earlier OR place=@locator) AND length(place)>0)
            ORDER BY Category,Label
            """, new { file.Asset, file.Work, file.Hash, viewer, seconds, page, locator, earlier }).AsList();

    public Task<bool> CopyMarkAsync(WorldFile file, Guid sender, Guid recipient, Guid bookmark,
        string category, string label, bool remove, CancellationToken ct) =>
        database.ExecuteWriteAsync((connection, tx, token) =>
        {
            token.ThrowIfCancellationRequested();
            var args = new { file.Asset, file.Work, file.Hash, sender, recipient, bookmark, category, label };
            if (!Unchanged || !connection.ExecuteScalar<bool>("SELECT EXISTS(SELECT 1 FROM profiles WHERE id=@recipient)", args, tx))
            {
                return false;
            }

            if (remove)
            {
                return connection.Execute("""
                    DELETE FROM lens_marks WHERE asset_id=@Asset AND sender=@sender AND profile_id=@recipient
                      AND source_id=@bookmark AND category=@category
                    """, args, tx) == 1;
            }
            return connection.Execute("""
                INSERT INTO lens_marks(profile_id,asset_id,source_hash,sender,source_id,category,label,kind,seconds,locator)
                SELECT @recipient,@Asset,@Hash,@sender,id,@category,@label,position_kind,position_seconds,locator
                FROM audiobook_bookmarks WHERE id=@bookmark AND asset_id=@Asset AND work_id=@Work
                  AND profile_id=@sender AND is_global=0
                ON CONFLICT(profile_id,asset_id,sender,source_id,category) DO UPDATE SET
                    label=excluded.label,source_hash=excluded.source_hash,kind=excluded.kind,
                    seconds=excluded.seconds,locator=excluded.locator
                """, args, tx) == 1;
        }, ct);

    public HouseholdWorld? Household(Guid recipient, WorldFile file) =>
        _observer.QuerySingleOrDefault<HouseholdWorld>("""
            SELECT source_hash Hash, revision Version, facts State
            FROM household_worlds WHERE profile_id=@recipient AND asset_id=@Asset
            """, new { recipient, file.Asset });

    public Task<bool> PublishAsync(Guid recipient, WorldFile file, string version, string? facts, CancellationToken ct) =>
        database.ExecuteWriteAsync((connection, tx, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (!Unchanged || (Household(recipient, file)?.Version ?? "") != version ||
                !connection.ExecuteScalar<bool>("SELECT EXISTS(SELECT 1 FROM profiles WHERE id=@recipient)", new { recipient }, tx))
            {
                return false;
            }

            var args = new { recipient, file.Asset, file.Hash, facts, revision = Guid.NewGuid().ToString("N") };
            connection.Execute("DELETE FROM household_worlds WHERE profile_id=@recipient AND asset_id=@Asset", args, tx);
            if (facts != null)
            {
                connection.Execute("""
                    INSERT INTO household_worlds(profile_id,asset_id,source_hash,revision,facts)
                    VALUES(@recipient,@Asset,@Hash,@revision,@facts)
                    """, args, tx);
            }
            return true;
        }, ct);

    public Task<bool> AppendBatchAsync(WorldFile file, Guid owner, List<WorldChange> changes, CancellationToken ct) =>
        database.ExecuteWriteAsync((connection, tx, token) =>
        {
            if (!Unchanged)
            {
                return false;
            }

            foreach (var row in changes)
            {
                token.ThrowIfCancellationRequested();
                if (!Insert(connection, tx, owner, file, row))
                {
                    throw new InvalidOperationException("World changed during import.");
                }
                if (row.AnchorKind != null)
                {
                    // A placement is keyed to this revision, never to the source bookmark or its private note.
                    connection.Execute("""
                        INSERT INTO lens_marks(profile_id,asset_id,source_hash,sender,source_id,category,label,kind,seconds,locator)
                        VALUES(@owner,@Asset,@Hash,@owner,@Operation,'World','',@AnchorKind,@AnchorPosition,@AnchorLocator)
                        """, new { owner, file.Asset, file.Hash, row.Operation, row.AnchorKind, row.AnchorPosition, row.AnchorLocator }, tx);
                }
            }
            return true;
        }, ct);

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
