using System.Globalization;
using Dapper;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Reading;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage;

public sealed record ReaderShelfOwner(Guid Device, Guid Account, Guid Profile);
public sealed record ReaderPreferences(bool Progress, bool Copies, bool Next, DateTimeOffset? CatalogAt,
    DateTimeOffset? ProgressAt, HashSet<Guid> Assets, HashSet<Guid> Collections);

public sealed class ReaderShelfRepository(IDatabaseConnection database)
{
    private const string Device = """
        SELECT d.scopes, d.enriched_epub, d.reader_next, d.reader_catalog_at, d.reader_progress_at
        FROM client_devices d
        WHERE d.id=@Device AND d.account_id=@Account AND d.profile_id=@Profile AND d.revoked_at IS NULL
          AND d.client_id='tuvima-mobile' AND d.client_name IN ('OPDS','KOReader','Kobo','Readest')
          AND EXISTS (SELECT 1 FROM client_tokens t WHERE t.device_id=d.id AND t.profile_id=d.profile_id
              AND t.application_id=d.application_id AND t.account_id=d.account_id AND t.token_kind='access'
              AND t.revoked_at IS NULL AND t.expires_at>@now)
        """;

    private static (string Scopes, int Copies, int Next, string? CatalogAt, string? ProgressAt)? Live(
        SqliteConnection conn, SqliteTransaction? tx, ReaderShelfOwner owner, DateTimeOffset now) =>
        conn.QuerySingleOrDefault<(string, int, int, string?, string?)?>(Device,
            new { owner.Device, owner.Account, owner.Profile, now = now.ToString("O", CultureInfo.InvariantCulture) }, tx);

    public ReaderPreferences? Read(ReaderShelfOwner owner, DateTimeOffset now)
    {
        using var conn = database.CreateConnection();
        var live = Live(conn, null, owner, now);
        if (live is not { } d)
        {
            return null;
        }

        var scopes = d.Scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!scopes.Contains(ClientApiScopes.LibraryRead))
        {
            return null;
        }

        var assets = conn.Query<Guid>("""
            SELECT s.asset_id FROM reader_shelf_assets s
            JOIN media_assets a ON a.id=s.asset_id AND a.content_hash=s.content_hash
            WHERE s.device_id=@Device AND s.profile_id=@Profile
            """, owner).ToHashSet();
        var collections = conn.Query<Guid>("""
            SELECT collection_id FROM reader_shelf_collections WHERE device_id=@Device AND profile_id=@Profile
            """, owner).ToHashSet();
        return new ReaderPreferences(scopes.Contains(ClientApiScopes.ProgressRead) && scopes.Contains(ClientApiScopes.ProgressWrite),
            d.Copies == 1, d.Next == 1, Parse(d.CatalogAt), Parse(d.ProgressAt), assets, collections);
    }

    private static DateTimeOffset? Parse(string? value) =>
        value is null ? null : DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);

    // Each toggle is independent and idempotent. A stale browser cannot overwrite other selections.
    public Task<bool> SetAsync(ReaderShelfOwner owner, ReaderShelfChange change, string? hash,
        DateTimeOffset now, CancellationToken ct) => database.ExecuteWriteAsync((conn, tx, _) =>
    {
        ct.ThrowIfCancellationRequested();
        if (Live(conn, tx, owner, now) is null || change is { AssetId: not null, CollectionId: not null })
        {
            return false;
        }

        var values = new { owner.Device, owner.Profile, change.AssetId, change.CollectionId, change.Selected, hash };
        if (change.AssetId is not null)
        {
            if (change.Selected)
            {
                return conn.Execute("""
                    INSERT INTO reader_shelf_assets(device_id, profile_id, asset_id, content_hash)
                    SELECT @Device, @Profile, id, content_hash FROM media_assets WHERE id=@AssetId AND content_hash=@hash
                    ON CONFLICT(device_id,profile_id,asset_id) DO UPDATE SET content_hash=excluded.content_hash
                    """, values, tx) == 1;
            }
            conn.Execute("DELETE FROM reader_shelf_assets WHERE device_id=@Device AND profile_id=@Profile AND asset_id=@AssetId",
                values, tx);
        }
        else if (change.CollectionId is not null)
        {
            conn.Execute(change.Selected
                ? "INSERT OR IGNORE INTO reader_shelf_collections(device_id, profile_id, collection_id) VALUES(@Device,@Profile,@CollectionId)"
                : "DELETE FROM reader_shelf_collections WHERE device_id=@Device AND profile_id=@Profile AND collection_id=@CollectionId",
                values, tx);
        }
        else
        {
            conn.Execute("UPDATE client_devices SET reader_next=@Selected WHERE id=@Device AND profile_id=@Profile", values, tx);
        }
        return true;
    }, ct);

    public Task MarkExchangeAsync(Guid device, Guid profile, bool progress, DateTimeOffset now, CancellationToken ct) =>
        database.ExecuteWriteAsync((conn, tx, _) =>
        {
            ct.ThrowIfCancellationRequested();
            conn.Execute(progress
                ? "UPDATE client_devices SET reader_progress_at=@at WHERE id=@device AND profile_id=@profile AND revoked_at IS NULL"
                : "UPDATE client_devices SET reader_catalog_at=@at WHERE id=@device AND profile_id=@profile AND revoked_at IS NULL",
                new { device, profile, at = now.ToString("O", CultureInfo.InvariantCulture) }, tx);
        }, ct);

    public Dictionary<Guid, List<Guid>> Memberships(IEnumerable<Guid> collections, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = database.CreateConnection();
        var members = new Dictionary<Guid, List<Guid>>();
        foreach (var ids in collections.Chunk(300))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var group in conn.Query<(Guid Collection, Guid Work)>("""
                SELECT collection_id,work_id FROM collection_items WHERE collection_id IN @ids
                """, new { ids = ids.Select(GuidSql.ToBlob).ToArray() }).GroupBy(r => r.Collection))
            {
                members[group.Key] = group.Select(r => r.Work).ToList();
            }
        }
        return members;
    }

    public HashSet<Guid> FinishedAssets(Guid profile)
    {
        using var conn = database.CreateConnection();
        return conn.Query<Guid>("""
            SELECT s.asset_id FROM user_states s JOIN media_assets a ON a.id=s.asset_id AND a.content_hash=s.content_hash
            WHERE s.user_id=@profile AND s.progress_pct>=100
              AND NOT EXISTS (SELECT 1 FROM offline_progress p
                  WHERE p.profile_id=@profile AND p.asset_id=s.asset_id AND p.candidate IS NOT NULL)
            """, new { profile }).ToHashSet();
    }

    public List<ReaderNextIssueMember> OwnedMembers(Guid collection, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = database.CreateConnection();
        return ReaderNextIssueReadRepository.QueryOwnedMembers(conn, collection, ct);
    }
}
