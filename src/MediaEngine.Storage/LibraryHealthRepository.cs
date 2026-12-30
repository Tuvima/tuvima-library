using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using MediaEngine.Contracts.Review;
using MediaEngine.Domain;
using MediaEngine.Domain.Entities;
using MediaEngine.Storage.Contracts;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage;

/// <summary>Review current provider evidence in place. No identity, placement, artwork or file writes.</summary>
public sealed class LibraryHealthRepository(IDatabaseConnection database) : ILibraryHealthRepository
{
    private const int PageSize = 20;
    private const int HistorySize = 5;
    private static readonly string[] Fields =
    [
        "title", "subtitle", "description", "short_description", "original_title", "tagline",
        "year", "publication_date", "edition_release_date", "original_publication_date",
        "page_count", "issue_description", "synopsis",
    ];

    // Each candidate stays on its original record. Check the entire work even for a single file
    // so a second, private edition cannot be exposed through the work title or a shared decision.
    private const string Targets = """
        -- readiness: administrators repair missing or conflicting data before a work is ready
        WITH targets AS (
            SELECT a.id entity, e.work_id work, e.format_label edition, a.content_hash version
            FROM media_assets a JOIN editions e ON e.id=a.edition_id WHERE a.is_orphaned=0
            UNION ALL
            SELECT e.id, e.work_id, e.format_label, NULL FROM editions e
            WHERE EXISTS (SELECT 1 FROM media_assets a WHERE a.edition_id=e.id AND a.is_orphaned=0)
            UNION ALL
            SELECT w.id, w.id, NULL, NULL FROM works w WHERE EXISTS (
                SELECT 1 FROM editions e JOIN media_assets a ON a.edition_id=e.id
                WHERE e.work_id=w.id AND a.is_orphaned=0)
        )

        """;

    private sealed record Target(Guid EntityId, Guid WorkId, string MediaType, string? Edition,
        string? Version, string? Title, string? Overrides)
    {
        public Target() : this(default, default, "", null, null, null, null) { }
    }

    private sealed record Winner(string Value, string Scored, long Conflicted, Guid? Provider, long Review, string? Source)
    {
        public Winner() : this("", "", 0, null, 0, null) { }
    }

    private sealed record Claim(Guid Id, Guid Provider, string Source, string Value, long Locked)
    {
        public Claim() : this(default, default, "", "", 0) { }
    }
    private sealed record Snapshot(HealthField Field, Winner? Winner, Claim[] Claims);

    public Task<HealthReview> ReviewAsync(int page, int historyPage, CancellationToken ct) =>
        database.ExecuteReadAsync((conn, tx, token) =>
        {
            var rows = conn.Query<(Guid EntityId, string Key)>(Targets + $$"""
                SELECT DISTINCT c.entity_id, c.claim_key
                FROM metadata_claims c
                JOIN targets t ON t.entity=c.entity_id
                LEFT JOIN canonical_values v ON v.entity_id=c.entity_id AND v.key=c.claim_key
                WHERE c.is_current=1 AND c.is_user_locked=0 AND c.provider_id<>@manual
                  AND c.claim_key IN @fields AND length(trim(c.claim_value)) BETWEEN 1 AND 16384
                  AND (v.value IS NULL OR v.value<>c.claim_value)
                  AND {{VaultSql.NotVaultEntity("t.work")}}
                ORDER BY c.entity_id, c.claim_key
                LIMIT @limit OFFSET @offset
                """, new
            {
                manual = WellKnownProviders.UserManual,
                fields = Fields,
                limit = PageSize + 1,
                offset = PageSize * (long)page
            }, tx).AsList();
            var fields = new List<HealthField>();
            foreach (var row in rows.Take(PageSize))
            {
                token.ThrowIfCancellationRequested();
                var snapshot = Read(conn, tx, row.EntityId, row.Key);
                if (snapshot.Field.Alternatives.Length > 0)
                {
                    fields.Add(snapshot.Field);
                }
            }
            var batches = conn.Query<Guid>(Targets + $$"""
                SELECT h.repair_id FROM library_health_changes h
                JOIN metadata_claims c ON c.id=h.claim_id
                JOIN targets t ON t.entity=c.entity_id
                WHERE {{VaultSql.NotVaultEntity("t.work")}}
                GROUP BY h.repair_id ORDER BY MAX(h.rowid) DESC
                LIMIT @limit OFFSET @offset
                """, new { limit = HistorySize + 1, offset = HistorySize * (long)historyPage }, tx).AsList();
            var history = new List<HealthReceipt>();
            foreach (var batch in batches.Take(HistorySize))
            {
                token.ThrowIfCancellationRequested();
                history.AddRange(Receipts(conn, tx, batch).Select(r => r.Display));
            }
            return new HealthReview(fields.ToArray(), rows.Count > PageSize, history.ToArray(), batches.Count > HistorySize);
        }, ct);

    private static Snapshot Read(SqliteConnection conn, SqliteTransaction tx, Guid entityId, string key)
    {
        if (!Fields.Contains(key) || MetadataFieldConstants.IsMultiValued(key))
        {
            throw new HealthConflictException();
        }
        var target = conn.QuerySingleOrDefault<Target>(Targets + $$"""
            -- readiness: administrator repair preview of those same targets, including incomplete works
            SELECT t.entity EntityId, w.id WorkId, w.media_type MediaType, t.edition Edition, t.version Version,
                coalesce(title.value,workTitle.value) Title, w.display_overrides_json Overrides
            FROM targets t JOIN works w ON w.id=t.work
            LEFT JOIN canonical_values title ON title.entity_id=t.entity AND title.key='title'
            LEFT JOIN canonical_values workTitle ON workTitle.entity_id=w.id AND workTitle.key='title'
            WHERE t.entity=@entityId AND {{VaultSql.NotVaultEntity("t.work")}}
            """, new { entityId }, tx) ?? throw new HealthConflictException();
        var winner = conn.QuerySingleOrDefault<Winner>("""
            SELECT v.value Value, v.last_scored_at Scored, v.is_conflicted Conflicted,
                v.winning_provider_id Provider, v.needs_review Review, p.name Source
            FROM canonical_values v LEFT JOIN metadata_providers p ON p.id=v.winning_provider_id
            WHERE v.entity_id=@entityId AND v.key=@key
            """, new { entityId, key }, tx);
        var claims = conn.Query<Claim>("""
            SELECT c.id Id, c.provider_id Provider, p.name Source, c.claim_value Value, c.is_user_locked Locked
            FROM metadata_claims c JOIN metadata_providers p ON p.id=c.provider_id
            WHERE c.entity_id=@entityId AND c.claim_key=@key AND c.is_current=1
            ORDER BY c.id
            """, new { entityId, key }, tx).ToArray();
        var manual = WellKnownProviders.UserManual;
        var hasOverride = Override(target.Overrides, key, out var display);
        var locked = hasOverride || winner?.Provider == manual || claims.Any(c => c.Locked != 0 || c.Provider == manual);
        string Preview(Claim claim)
        {
            var text = claim.Value;
            if (target.MediaType is "Books" or "Audiobooks" && key is "description" or "short_description" or "synopsis"
                && !WellKnownProviders.IsFileSource(claim.Provider) && !WellKnownProviders.IsUserSource(claim.Provider))
            {
                text = BookSynopsisText.Clean(text) ?? "";
            }
            return DescriptionText.IsDescription(key) ? DescriptionText.Normalize(text) : text.Trim();
        }
        var alternatives = claims.Where(c => c.Provider != manual && c.Locked == 0 && c.Value.Length <= 16384)
            .Select(c => new HealthEvidence(c.Id, c.Source, Preview(c)))
            .Where(c => !string.IsNullOrWhiteSpace(c.Value) && c.Value != (display ?? winner?.Value))
            .DistinctBy(c => (c.Source, c.Value)).ToArray();
        // Title may be a sibling change in this batch. Only the edited field and its provenance
        // participate in its revision, never the transient name of the containing record.
        var revision = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            entityId,
            target.WorkId,
            target.Version,
            target.Edition,
            key,
            winner,
            claims,
            display,
            hasOverride,
        })));
        return new Snapshot(new HealthField(entityId, target.Title ?? entityId.ToString(), target.MediaType, target.Edition,
            key, display ?? winner?.Value, hasOverride ? null : winner?.Source, locked, revision, alternatives), winner, claims);
    }

    private static bool Override(string? json, string key, out string? display)
    {
        display = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return true;
            }

            foreach (var field in document.RootElement.EnumerateObject())
            {
                if (field.Name.Equals(key, StringComparison.OrdinalIgnoreCase))
                {
                    display = field.Value.ToString();
                    return true;
                }
            }
            return false;
        }
        catch (JsonException)
        {
            return true;
        }
    }

    public Task<IReadOnlyList<HealthReceipt>> ApplyAsync(HealthBatch batch, CancellationToken ct) =>
        database.ExecuteWriteAsync<IReadOnlyList<HealthReceipt>>((conn, tx, token) =>
        {
            if (batch.Changes is not { Length: > 0 and <= PageSize } ||
                batch.Changes.Any(c => c is null) ||
                batch.Changes.DistinctBy(c => (c.EntityId, c.Key)).Count() != batch.Changes.Length)
            {
                throw new HealthConflictException();
            }
            var repairId = Guid.NewGuid();
            var receipts = new List<HealthReceipt>();
            foreach (var change in batch.Changes)
            {
                token.ThrowIfCancellationRequested();
                var before = Read(conn, tx, change.EntityId, change.Key);
                var field = before.Field;
                var evidence = field.Alternatives.FirstOrDefault(a => a.ClaimId == change.ClaimId);
                if (field.Protected || field.Revision != change.Revision || evidence is null ||
                    (!change.Replace && !string.IsNullOrWhiteSpace(field.Current)))
                {
                    throw new HealthConflictException();
                }
                var now = DateTimeOffset.UtcNow;
                var decision = new MetadataClaim
                {
                    Id = Guid.NewGuid(),
                    EntityId = field.EntityId,
                    ProviderId = WellKnownProviders.UserManual,
                    DecisionSourceProviderId = before.Claims.Single(c => c.Id == evidence.ClaimId).Provider,
                    ClaimKey = field.Key,
                    ClaimValue = evidence.Value,
                    ClaimedAt = now,
                    IsUserLocked = true,
                };
                MetadataClaimRepository.InsertBatchInTransaction(conn, tx, [decision]);
                CanonicalValueRepository.UpsertBatchInTransaction(conn, tx, [new CanonicalValue
                {
                    EntityId = field.EntityId, Key = field.Key, Value = evidence.Value, LastScoredAt = now,
                    WinningProviderId = WellKnownProviders.UserManual,
                }]);
                var applied = Read(conn, tx, field.EntityId, field.Key);
                conn.Execute("""
                    INSERT INTO library_health_changes(claim_id, repair_id, before_json, applied_revision)
                    VALUES(@Id, @repairId, @previous, @Revision)
                    """, new
                {
                    decision.Id,
                    repairId,
                    previous = JsonSerializer.Serialize(before.Winner),
                    applied.Field.Revision
                }, tx);
                receipts.Add(new(repairId, field.EntityId, field.Title, field.Key, field.Current, evidence.Value));
            }
            token.ThrowIfCancellationRequested();
            return receipts;
        }, ct);

    private sealed record Change(Guid ClaimId, Guid EntityId, string Title, string Key, string After,
        string BeforeJson, string Revision, Guid RepairId)
    {
        public Change() : this(default, default, "", "", "", "", "", default) { }

        public Winner? Before => JsonSerializer.Deserialize<Winner>(BeforeJson);
        public HealthReceipt Display => new(RepairId, EntityId, Title, Key, Before?.Value, After);
    }

    private static List<Change> Receipts(SqliteConnection conn, SqliteTransaction tx, Guid repairId) =>
        conn.Query<Change>(Targets + $$"""
            SELECT h.claim_id ClaimId, c.entity_id EntityId,
                coalesce(title.value,workTitle.value,hex(c.entity_id)) Title, c.claim_key Key, c.claim_value After,
                h.before_json BeforeJson, h.applied_revision Revision, h.repair_id RepairId
            FROM library_health_changes h JOIN metadata_claims c ON c.id=h.claim_id
            JOIN targets t ON t.entity=c.entity_id
            LEFT JOIN canonical_values title ON title.entity_id=t.entity AND title.key='title'
            LEFT JOIN canonical_values workTitle ON workTitle.entity_id=t.work AND workTitle.key='title'
            WHERE h.repair_id=@repairId AND {{VaultSql.NotVaultEntity("t.work")}}
            ORDER BY h.rowid
            """, new { repairId }, tx).AsList();

    public Task<IReadOnlyList<HealthReceipt>> UndoAsync(HealthUndo undo, CancellationToken ct) =>
        database.ExecuteWriteAsync<IReadOnlyList<HealthReceipt>>((conn, tx, token) =>
        {
            var changes = Receipts(conn, tx, undo.RepairId)
                .Where(c => undo.EntityId is null || c.EntityId == undo.EntityId).ToList();
            var expected = conn.ExecuteScalar<int>("""
                SELECT count(*) FROM library_health_changes h JOIN metadata_claims c ON c.id=h.claim_id
                WHERE h.repair_id=@RepairId AND (@EntityId IS NULL OR c.entity_id=@EntityId)
                """, undo, tx);
            if (changes.Count == 0 || changes.Count != expected)
            {
                throw new HealthConflictException();
            }

            foreach (var change in changes)
            {
                token.ThrowIfCancellationRequested();
                var current = Read(conn, tx, change.EntityId, change.Key);
                if (change.Revision != current.Field.Revision)
                {
                    throw new HealthConflictException();
                }

                conn.Execute("""
                    UPDATE metadata_claims SET is_current=0, superseded_at=@now WHERE id=@ClaimId;
                    DELETE FROM library_health_changes WHERE claim_id=@ClaimId;
                    """, new { change.ClaimId, now = DateTimeOffset.UtcNow.ToString("O") }, tx);
                if (change.Before is { } before)
                {
                    conn.Execute("""
                        UPDATE canonical_values SET value=@Value, last_scored_at=@Scored, is_conflicted=@Conflicted,
                            winning_provider_id=@Provider, needs_review=@Review
                        WHERE entity_id=@EntityId AND key=@Key
                        """, new
                    {
                        before.Value,
                        before.Scored,
                        before.Conflicted,
                        before.Provider,
                        before.Review,
                        change.EntityId,
                        change.Key
                    }, tx);
                }
                else
                {
                    conn.Execute("DELETE FROM canonical_values WHERE entity_id=@EntityId AND key=@Key",
                        new { change.EntityId, change.Key }, tx);
                }
            }
            token.ThrowIfCancellationRequested();
            return changes.Select(c => c.Display).ToArray();
        }, ct);
}
