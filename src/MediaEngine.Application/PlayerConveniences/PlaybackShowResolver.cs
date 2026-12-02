using MediaEngine.Application.Services;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.PlayerConveniences;

/// <summary>Resolves a file to its root Work through the canonical and browse read services.</summary>
public sealed class PlaybackShowResolver(IItemCanonicalRepository items, ICollectionBrowseReadService browse) : IPlaybackShowResolver
{
    public async Task<Guid?> ResolveShowIdAsync(Guid assetId, CancellationToken ct)
    {
        var workId = await items.ResolveWorkIdForAssetAsync(assetId, ct).ConfigureAwait(false);
        return workId is { } id ? await browse.GetRootWorkIdAsync(id, ct).ConfigureAwait(false) : null;
    }
}
