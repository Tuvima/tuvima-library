using Dapper;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage;

public sealed class ReadestReceipts(IDatabaseConnection database, ReaderDelivery delivery)
{
    public sealed class Receipt
    {
        public long Id { get; init; }
        public Guid Item { get; init; }
        public string Key { get; init; } = "";
        public string? Baseline { get; init; }
        public string? Offered { get; init; }
        public long Version { get; init; }
    }

    private const string Scope = """
        device_id=@DeviceId AND profile_id=@ProfileId AND asset_id=@AssetId AND full_hash=@FullHash
        """;

    public Receipt[] List()
    {
        using var connection = database.CreateConnection();
        return connection.Query<Receipt>(
            "SELECT id, item_id Item, identity_key Key, baseline, offered, version FROM readest_receipts WHERE " + Scope,
            delivery).ToArray();
    }

    public Task<Receipt?> RecordAsync(Guid item, string key, string digest, bool offer, long expected, CancellationToken ct) =>
        database.ExecuteWriteAsync((connection, tx, _) =>
        {
            var args = new
            {
                delivery.DeviceId,
                delivery.ProfileId,
                delivery.AssetId,
                delivery.FullHash,
                item,
                key,
                expected,
                baseline = offer ? null : digest,
                offered = offer ? digest : null,
            };
            return connection.QuerySingleOrDefault<Receipt>("""
                INSERT INTO readest_receipts(device_id, profile_id, asset_id, full_hash, item_id, identity_key, baseline, offered, version)
                VALUES(@DeviceId, @ProfileId, @AssetId, @FullHash, @item, @key, @baseline, @offered, 1)
                ON CONFLICT(device_id, profile_id, asset_id, full_hash, identity_key) DO UPDATE SET
                    baseline=COALESCE(@baseline, baseline), offered=@offered, version=version+1
                WHERE item_id=@item AND version=@expected
                RETURNING id, item_id Item, identity_key Key, baseline, offered, version
                """, args, tx);
        }, ct);

    public Task AcknowledgeAsync(long id, long version, CancellationToken ct) =>
        database.ExecuteWriteAsync((connection, tx, _) => connection.Execute(
            "UPDATE readest_receipts SET baseline=offered, offered=NULL WHERE id=@id AND version=@version AND offered IS NOT NULL AND " + Scope,
            new { delivery.DeviceId, delivery.ProfileId, delivery.AssetId, delivery.FullHash, id, version }, tx), ct);
}
