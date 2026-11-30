using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.ReadServices;

namespace MediaEngine.Api.Services.ReadServices;

public sealed record MediaEditorSelectionHistoryEntry(
    string Id, Guid EntityId, DateTimeOffset OccurredAt, string EventType,
    string Label, string? Detail, string Category, string ActorLabel,
    string Scope, IReadOnlyList<Guid> SelectedAssetIds);

public sealed record MediaEditorSelectionHistoryResult(
    Guid ParentEntityId, IReadOnlyList<Guid> SelectedAssetIds,
    IReadOnlyList<MediaEditorSelectionHistoryEntry> Items);

/// <summary>
/// Reads events for a caller-authorized, bounded set of actual owned files.
/// This service performs membership checks; the HTTP boundary must authorize
/// each selected asset before and after this read.
/// </summary>
public sealed class MediaEditorSelectionHistoryReadService(IDatabaseConnection database)
{
    public Task<MediaEditorSelectionHistoryResult?> ReadAsync(Guid parentEntityId,
        IReadOnlyList<Guid> selectedAssetIds, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(selectedAssetIds);
        if (selectedAssetIds.Count is < 1 or > 1000
            || selectedAssetIds.Any(id => id == Guid.Empty)
            || selectedAssetIds.Distinct().Count() != selectedAssetIds.Count)
        {
            throw new ArgumentException("History requires 1 to 1,000 distinct owned files.", nameof(selectedAssetIds));
        }

        return database.ExecuteReadAsync<MediaEditorSelectionHistoryResult?>(
            (connection, transaction, token) =>
        {
            var routeWorkId = MediaEditorSelectionHistoryReadRepository.FindRouteWorkId(connection, transaction, parentEntityId);
            var routeCollection = MediaEditorSelectionHistoryReadRepository.IsCollection(connection, transaction, parentEntityId);
            if (routeWorkId is null && !routeCollection)
            {
                return null;
            }

            var lineage = new List<EditorHistoryLineageRow>(selectedAssetIds.Count * 3);
            foreach (var batch in selectedAssetIds.Chunk(350))
            {
                ct.ThrowIfCancellationRequested();
                lineage.AddRange(MediaEditorSelectionHistoryReadRepository.ReadLineage(connection, transaction, batch, ct));
            }
            var byAsset = lineage.GroupBy(row => row.AssetId).ToDictionary(group => group.Key);
            if (byAsset.Count != selectedAssetIds.Count
                || selectedAssetIds.Any(id => !byAsset.TryGetValue(id, out var rows)
                    || !rows.Any(row => routeWorkId.HasValue
                        ? row.WorkId == routeWorkId.Value
                        : row.CollectionId == parentEntityId)))
            {
                return null;
            }

            var related = new Dictionary<Guid, RelatedEntity>();
            foreach (var assetId in selectedAssetIds)
            {
                var rows = byAsset[assetId];
                var first = rows.First(row => row.Depth == 0);
                AddRelated(related, assetId, "file", assetId);
                AddRelated(related, first.EditionId, "edition", assetId);
                foreach (var row in rows)
                {
                    AddRelated(related, row.WorkId, row.Depth == 0 ? "work" : "parent", assetId);
                }
            }

            var activity = new List<EditorHistoryActivityRow>();
            foreach (var batch in related.Keys.Chunk(350))
            {
                ct.ThrowIfCancellationRequested();
                activity.AddRange(MediaEditorSelectionHistoryReadRepository.ReadActivity(connection, transaction, batch, ct));
            }
            var events = activity.DistinctBy(row => row.Id)
                .Where(row => row.EntityId is { } entityId && related.ContainsKey(entityId))
                .Select(row =>
                {
                    var entity = related[row.EntityId!.Value];
                    return new MediaEditorSelectionHistoryEntry(
                        row.Id.ToString(), row.EntityId.Value, row.OccurredAt,
                        row.EventType, Humanize(row.EventType),
                        // A shared Work/Edition event can mention an unselected
                        // sibling in its free-form detail; expose its occurrence
                        // without copying that text into a file-scoped review.
                        entity.Scope == "file" ? row.Detail : null,
                        Category(row.EventType), row.ProfileId.HasValue ? "Profile" : "System",
                        entity.Scope, entity.AssetIds.Order().ToArray());
                }).ToList();

            // TV pairing is a durable editor action even when no system_activity
            // event has yet been emitted for the file.
            foreach (var batch in selectedAssetIds.Chunk(350))
            {
                ct.ThrowIfCancellationRequested();
                var receipts = MediaEditorSelectionHistoryReadRepository.ReadPairingReceipts(connection, transaction, batch, ct);
                events.AddRange(receipts.Select(row => new MediaEditorSelectionHistoryEntry(
                    $"pairing:{row.OperationToken}:{row.AssetId:D}", row.AssetId, row.CommittedAt,
                    "MediaEditorPairingCommitted", "Episode match saved",
                    "A reviewed episode match was saved. File synchronization may still be pending.",
                    "match", "Editor", "file", [row.AssetId])));
            }

            return new(parentEntityId, selectedAssetIds.Order().ToArray(),
                events.OrderByDescending(row => row.OccurredAt).ThenBy(row => row.Id)
                    .Take(200).ToArray());
        }, ct);
    }

    private static void AddRelated(Dictionary<Guid, RelatedEntity> related,
        Guid entityId, string scope, Guid assetId)
    {
        if (!related.TryGetValue(entityId, out var entry))
        {
            related[entityId] = entry = new(scope, []);
        }
        entry.AssetIds.Add(assetId);
    }

    private static string Humanize(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "Activity";
        }
        var text = value.Replace('_', ' ').Replace('-', ' ');
        return System.Text.RegularExpressions.Regex.Replace(text, "(?<=[a-z])(?=[A-Z])", " ").Trim();
    }

    private static string Category(string value) => value.ToLowerInvariant() switch
    {
        var text when text.Contains("artwork") || text.Contains("cover") => "artwork",
        var text when text.Contains("match") || text.Contains("identif") => "match",
        var text when text.Contains("ingest") || text.Contains("scan") => "ingestion",
        _ => "metadata",
    };

    private sealed record RelatedEntity(string Scope, HashSet<Guid> AssetIds);
}
