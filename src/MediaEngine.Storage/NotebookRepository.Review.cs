using System.Text.Json;
using Dapper;
using MediaEngine.Contracts.Reading;

namespace MediaEngine.Storage;

public sealed record AnnotationCandidate(string Hash, NotebookSave? Save, string? Digest);

public sealed partial class NotebookRepository
{
    private sealed class Pending
    {
        public long Id { get; init; }
        public long Version { get; init; }
        public Guid Asset { get; init; }
        public Guid Item { get; init; }
        public string Device { get; init; } = "";
        public string Reader { get; init; } = "";
        public string Json { get; init; } = "";
        public string Disposition { get; init; } = "";
    }

    private const string Reviews = """
        SELECT r.id,r.version,r.asset_id Asset,r.item_id Item,d.device_name Device,d.client_name Reader,r.review_json Json,r.disposition
        FROM readest_receipts r JOIN client_devices d ON d.id=r.device_id AND d.profile_id=r.profile_id
        WHERE r.profile_id=@profile AND d.revoked_at IS NULL AND r.review_json IS NOT NULL
        """;

    public NotebookReview[] ReviewsFor(Guid profile, IReadOnlyDictionary<Guid, NotebookEdition> editions,
        IReadOnlyList<NotebookItem> items)
    {
        using var connection = database.CreateConnection();
        var results = new List<NotebookReview>();
        foreach (var row in connection.Query<Pending>(Reviews, new { profile }))
        {
            var pending = JsonSerializer.Deserialize<AnnotationCandidate>(row.Json)!;
            if (!editions.TryGetValue(row.Asset, out var edition) || edition.ContentHash != pending.Hash)
            {
                continue;
            }
            var local = items.FirstOrDefault(i => i.AssetId == row.Asset && i.Id == row.Item);
            if (local == null && (row.Disposition is not ("remove" or "removed") || pending.Save == null) ||
                local != null && (local.OriginalHash != pending.Hash || local.Details.Correction != null))
            {
                continue;
            }
            results.Add(new(row.Id, row.Version, row.Asset, row.Item, edition.Title, row.Device,
                local?.Original.Excerpt ?? pending.Save?.Excerpt, local == null, local?.Details.Note, local?.Details.Color,
                pending.Save == null, pending.Save?.Details?.Note, pending.Save?.Details?.Color, local?.Revision, row.Reader));
        }
        return results.ToArray();
    }

    public Task<bool> DecideAsync(Guid profile, Guid assetId, Guid id, NotebookDecision decision, CancellationToken ct) =>
        database.ExecuteWriteAsync((connection, tx, _) =>
        {
            var user = profile.ToString("D");
            var current = connection.Query<Row>(PersonalSources, new { profile, id, user }, tx)
                .SingleOrDefault(row => row.AssetId == assetId);
            if (current == null ? decision.Revision != null : Digest(current) != decision.Revision ||
                current.Origin is not ("highlight" or "annotation") || current.Hash != current.OriginalHash)
            {
                return false;
            }

            bool Delete()
            {
                var args = new { id, profile, user, assetId };
                if (current == null || connection.Execute(current.Origin == "highlight"
                    ? "DELETE FROM reader_highlights WHERE id=@id AND user_id=@user AND asset_id=@assetId"
                    : "DELETE FROM notebook_annotations WHERE id=@id AND profile_id=@profile AND asset_id=@assetId",
                    args, tx) != 1)
                {
                    return false;
                }
                // Kobo annotations are private Notebook imports, never native reader rows.
                connection.Execute("""
                    UPDATE readest_receipts SET disposition='remove', version=version+1
                    WHERE item_id=@id AND asset_id=@assetId AND profile_id=@profile AND disposition!='removed'
                        AND device_id IN (SELECT id FROM client_devices WHERE client_version='kobo-2')
                    """, args, tx);
                return true;
            }

            if (decision.Choice == "delete")
            {
                return current != null && (current.Origin == "highlight" ||
                    JsonSerializer.Deserialize<NotebookSave>(current.Original!)?.Source is "Readest" or "Kobo") && Delete();
            }
            var row = connection.QuerySingleOrDefault<Pending>(Reviews +
                " AND r.id=@Receipt AND r.version=@Version AND r.asset_id=@assetId AND r.item_id=@id",
                new { profile, decision.Receipt, decision.Version, assetId, id }, tx);
            if (row == null || decision.Choice != "library" && decision.Choice != (row.Reader == "Kobo" ? "kobo" : "readest"))
            {
                return false;
            }
            var pending = JsonSerializer.Deserialize<AnnotationCandidate>(row.Json)!;
            if (!Matches(connection, tx, assetId, pending.Hash) ||
                current == null && (row.Disposition is not ("remove" or "removed") || pending.Save == null))
            {
                return false;
            }

            var details = current?.Overlay == null ? new NotebookDetails() : JsonSerializer.Deserialize<NotebookDetails>(current.Overlay)!;
            if (details.Correction != null)
            {
                return false;
            }
            var disposition = "active";
            if (decision.Choice == "library")
            {
                disposition = current == null ? "remove" : pending.Save == null ? "restore" : "active";
            }
            else if (pending.Save == null)
            {
                if (!Delete())
                {
                    return false;
                }
                disposition = "removed";
            }
            else if (current == null)
            {
                // A local delete raced an edit. Restore only what the device actually supplied.
                connection.Execute("""
                    INSERT INTO notebook_annotations(id,profile_id,asset_id,original_hash,source_json,notebook,created_at)
                    VALUES(@id,@profile,@assetId,@hash,@source,@overlay,@created)
                    """, new
                {
                    id,
                    profile,
                    assetId,
                    hash = pending.Hash,
                    source = JsonSerializer.Serialize(pending.Save with { Details = null }),
                    overlay = JsonSerializer.Serialize(pending.Save.Details),
                    created = DateTimeOffset.UtcNow.ToString("O"),
                }, tx);
            }
            else if (!StoreDetails(connection, tx, profile, id, current.Origin, details with
            {
                Note = pending.Save.Details?.Note,
                Color = pending.Save.Details?.Color,
            }))
            {
                return false;
            }

            // Delete triggers also queue other pairings. Only this device has confirmed its side.
            return connection.Execute("""
                UPDATE readest_receipts SET disposition=@disposition, review_json=NULL, version=version+1,
                    baseline=@baseline, offered=NULL WHERE id=@Receipt AND profile_id=@profile
                """, new { disposition, baseline = pending.Digest, decision.Receipt, profile }, tx) == 1;
        }, ct);
}
