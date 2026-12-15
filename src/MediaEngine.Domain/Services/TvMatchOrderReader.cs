using MediaEngine.Domain.Contracts;

namespace MediaEngine.Domain.Services;

/// <summary>Read the saved show order on the server at both preview and save time.</summary>
public static class TvMatchOrderReader
{
    public static async Task<string> ReadAsync(
        ICanonicalValueRepository canonicals, Guid root, string seriesId, CancellationToken ct)
    {
        var values = await canonicals.GetByEntityAsync(root, ct).ConfigureAwait(false);
        string? Value(string key) => values.FirstOrDefault(entry => entry.Key == key)?.Value;
        var order = Value(MetadataFieldConstants.TvdbSeasonType);
        // The order belongs to this series. A new target must prove its own identity.
        if (Value(BridgeIdKeys.TvdbId) is { Length: > 0 } current && current != seriesId)
        {
            return "default";
        }

        return order is not null && TvOrderSelectors.TvdbTypes.Contains(order) ? order : "default";
    }

    public static async Task<string> ForItemAsync(
        IItemCanonicalRepository items, IWorkRepository works, ICanonicalValueRepository canonicals,
        Guid entityId, string seriesId, CancellationToken ct)
    {
        var item = await items.ResolveWorkAssetContextAsync(entityId, ct).ConfigureAwait(false);
        var lineage = item is null ? null : await works.GetLineageByAssetAsync(item.AssetId, ct).ConfigureAwait(false);
        return lineage is null ? "default" : await ReadAsync(canonicals, lineage.RootParentWorkId, seriesId, ct).ConfigureAwait(false);
    }
}
