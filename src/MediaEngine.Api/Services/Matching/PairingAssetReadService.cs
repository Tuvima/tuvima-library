using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Matching;

namespace MediaEngine.Api.Services.Matching;

/// <summary>Loads only locally owned, normal files and their current identity context.</summary>
public sealed class PairingAssetReadService(IDatabaseConnection db)
{
    public IReadOnlyDictionary<Guid, PairingAssetRow> Load(IReadOnlyList<Guid> assetIds, CancellationToken ct)
    {
        using var connection = db.CreateConnection();
        var found = new Dictionary<Guid, PairingAssetRow>(assetIds.Count);
        foreach (var batch in assetIds.Chunk(400))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var row in PairingAssetReadRepository.QueryPairingAssets(connection, batch, ct))
            {
                found[row.AssetId] = row;
            }
        }
        return found;
    }
}
