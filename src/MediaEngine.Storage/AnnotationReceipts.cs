using Dapper;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage;

public sealed class AnnotationReceipts(IDatabaseConnection database, ReaderDelivery delivery)
{
    public sealed class Receipt
    {
        public long Id { get; init; }
        public Guid Item { get; init; }
        public string Key { get; init; } = "";
        public string? Baseline { get; init; }
        public string? Offered { get; init; }
        public long Version { get; init; }
        public string Disposition { get; init; } = "active";
        public string? Review { get; init; }
    }

    private const string Scope = """
        device_id=@DeviceId AND profile_id=@ProfileId AND asset_id=@AssetId AND full_hash=@FullHash
        """;

    public Receipt[] List()
    {
        using var connection = database.CreateConnection();
        return connection.Query<Receipt>(
            "SELECT id, item_id Item, identity_key Key, baseline, offered, version, disposition, review_json Review FROM readest_receipts WHERE " + Scope,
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
                    baseline=COALESCE(@baseline, baseline), offered=@offered, version=version+1,
                    disposition=CASE WHEN @baseline IS NULL THEN disposition ELSE 'active' END
                WHERE item_id=@item AND version=@expected AND review_json IS NULL AND disposition IN ('active','restore')
                RETURNING id, item_id Item, identity_key Key, baseline, offered, version
                """, args, tx);
        }, ct);

    public Task AcknowledgeRemovalAsync(long id, CancellationToken ct) =>
        database.ExecuteWriteAsync((connection, tx, _) => connection.Execute(
            "UPDATE readest_receipts SET disposition='removed', offered=NULL, version=version+1 " +
            "WHERE id=@id AND disposition='remove' AND review_json IS NULL AND " + Scope,
            new { delivery.DeviceId, delivery.ProfileId, delivery.AssetId, delivery.FullHash, id }, tx), ct);

    public Task<bool> ReviewAsync(Receipt receipt, AnnotationCandidate candidate, CancellationToken ct) =>
        database.ExecuteWriteAsync((connection, tx, _) => connection.Execute(
            "UPDATE readest_receipts SET review_json=@json, version=version+1 " +
            "WHERE id=@Id AND version=@Version AND review_json IS NOT @json AND " + Scope,
            new
            {
                delivery.DeviceId,
                delivery.ProfileId,
                delivery.AssetId,
                delivery.FullHash,
                receipt.Id,
                receipt.Version,
                json = System.Text.Json.JsonSerializer.Serialize(candidate),
            }, tx) == 1, ct);

    public Task AcknowledgeAsync(long id, long version, CancellationToken ct) =>
        database.ExecuteWriteAsync((connection, tx, _) => connection.Execute(
            "UPDATE readest_receipts SET baseline=offered, offered=NULL, disposition='active' WHERE id=@id AND version=@version AND offered IS NOT NULL AND disposition IN ('active','restore') AND review_json IS NULL AND " + Scope,
            new { delivery.DeviceId, delivery.ProfileId, delivery.AssetId, delivery.FullHash, id, version }, tx), ct);
}
