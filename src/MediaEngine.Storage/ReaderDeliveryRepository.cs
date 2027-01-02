using Dapper;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Storage.Contracts;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage;

public sealed record ReaderDelivery(Guid DeviceId, Guid ProfileId, string Document, Guid AssetId, string ContentHash, string FullHash)
{
    public const string EpubSameSpine = "epub-same-spine-v1";
    public string? SourceFullHash { get; init; }
    public string LocatorMapping { get; init; } = "original";
    public bool MatchesSource(string hash, string extension) => LocatorMapping switch
    {
        "original" => hash == FullHash,
        EpubSameSpine => hash == SourceFullHash && extension.Equals(".epub", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };
}

public sealed class ReaderDeliveryRepository(IDatabaseConnection database)
{
    public bool Active(Guid deviceId, Guid profileId)
    {
        using var conn = database.CreateConnection();
        return conn.ExecuteScalar<int>("""
            SELECT EXISTS(SELECT 1 FROM client_devices
                WHERE id=@deviceId AND profile_id=@profileId AND revoked_at IS NULL)
            """, new { deviceId, profileId }) == 1;
    }

    public Task<bool> EnableCopiesAsync(Guid deviceId, Guid profileId, CancellationToken ct) =>
        database.ExecuteWriteAsync((conn, tx, _) => conn.Execute("""
            UPDATE client_devices SET enriched_epub=1
            WHERE id=@deviceId AND profile_id=@profileId AND revoked_at IS NULL
            """, new { deviceId, profileId }, tx) == 1, ct);

    public bool PrefersCopies(Guid deviceId, Guid profileId)
    {
        using var conn = database.CreateConnection();
        return conn.ExecuteScalar<int>("""
            SELECT enriched_epub FROM client_devices
            WHERE id=@deviceId AND profile_id=@profileId AND revoked_at IS NULL
            """, new { deviceId, profileId }) == 1;
    }

    public Task RecordAsync(ReaderDelivery delivery, CancellationToken ct) =>
        database.ExecuteWriteAsync((conn, tx, _) =>
        {
            conn.Execute("""
                INSERT OR IGNORE INTO reader_deliveries(device_id,profile_id,document,asset_id,content_hash,full_hash,
                    source_full_hash,locator_mapping)
                SELECT @DeviceId,@ProfileId,@Document,@AssetId,@ContentHash,@FullHash,@SourceFullHash,@LocatorMapping
                WHERE EXISTS(SELECT 1 FROM client_devices WHERE id=@DeviceId AND profile_id=@ProfileId AND revoked_at IS NULL)
                  AND EXISTS(SELECT 1 FROM media_assets WHERE id=@AssetId AND content_hash=@ContentHash)
                """, delivery, tx);
        }, ct);

    public ReaderDelivery? Find(Guid deviceId, Guid profileId, string document)
    {
        using var conn = database.CreateConnection();
        var rows = conn.Query<(Guid Asset, string Content, string Full, string? Source, string Mapping)>("""
            SELECT asset_id,content_hash,full_hash,source_full_hash,locator_mapping FROM reader_deliveries
            WHERE device_id=@deviceId AND profile_id=@profileId AND document=@document LIMIT 2
            """, new { deviceId, profileId, document }).AsList();
        return rows.Count != 1 ? null : new ReaderDelivery(deviceId, profileId, document, rows[0].Asset, rows[0].Content, rows[0].Full)
        {
            SourceFullHash = rows[0].Source,
            LocatorMapping = rows[0].Mapping,
        };
    }

    public bool Pending(ReaderDelivery delivery)
    {
        using var conn = database.CreateConnection();
        return conn.ExecuteScalar<int>("""
            SELECT COUNT(*) FROM reader_deliveries WHERE device_id=@DeviceId AND profile_id=@ProfileId
                AND document=@Document AND pending_receipt IS NOT NULL
            """, delivery) != 0;
    }

    // Stock KOReader sends neither an event ID nor a base revision. A repeated push
    // of its last position is an acknowledgement, never an instruction to roll back
    // Library. A pull alone is not confirmation that the user accepted a jump.
    public Task<bool> PushAsync(ReaderDelivery delivery, string point, UserState candidate, CancellationToken ct) =>
        database.ExecuteWriteAsync((conn, tx, _) =>
        {
            if (delivery.AssetId != candidate.AssetId || delivery.ProfileId != candidate.UserId ||
                delivery.ContentHash != candidate.ContentHash || !StillValid(conn, tx, delivery))
            {
                return false;
            }

            var prior = conn.QuerySingle<(long Revision, string? Point)>("""
                SELECT confirmed_revision,last_point FROM reader_deliveries
                WHERE device_id=@DeviceId AND profile_id=@ProfileId AND document=@Document
                """, delivery, tx);
            if (prior.Point == point)
            {
                return true;
            }
            var receiptId = Guid.NewGuid();
            var result = UserStateRepository.Replay(conn, tx, candidate, delivery.DeviceId, candidate.LastAccessed, prior.Revision,
                receiptId: receiptId);
            conn.Execute("""
                UPDATE reader_deliveries SET confirmed_revision=@revision,last_point=@point,pending_receipt=@pending
                WHERE device_id=@DeviceId AND profile_id=@ProfileId AND document=@Document
                """, new
            {
                delivery.DeviceId,
                delivery.ProfileId,
                delivery.Document,
                point,
                pending = result.Pending ? receiptId : (Guid?)null,
                revision = result.Pending ? prior.Revision : result.Current?.Revision ?? prior.Revision,
            }, tx);
            return true;
        }, ct);

    private static bool StillValid(SqliteConnection conn, SqliteTransaction tx, ReaderDelivery delivery) =>
        conn.ExecuteScalar<int>("""
            SELECT COUNT(*)=1 AND MAX(asset_id)=@AssetId AND MAX(full_hash)=@FullHash AND MAX(content_hash)=@ContentHash
            FROM reader_deliveries WHERE device_id=@DeviceId AND profile_id=@ProfileId AND document=@Document
              AND EXISTS(SELECT 1 FROM media_assets WHERE id=@AssetId AND content_hash=@ContentHash)
              AND EXISTS(SELECT 1 FROM client_devices WHERE id=@DeviceId AND profile_id=@ProfileId AND revoked_at IS NULL)
            """, delivery, tx) == 1;
}
