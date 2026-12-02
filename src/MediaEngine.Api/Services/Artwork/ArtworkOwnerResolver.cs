using MediaEngine.Domain.Contracts;

namespace MediaEngine.Api.Services.Artwork;

/// <summary>Which item owns an asset's cover: a book, audiobook or comic owns its own, anything else uses its parent.</summary>
internal static class ArtworkOwnerResolver
{
    internal static async Task<Guid> ResolveArtworkOwnerEntityIdAsync(
        Guid assetId,
        IWorkRepository workRepo,
        CancellationToken ct,
        Guid? fallbackOwnerEntityId = null)
    {
        var lineage = await workRepo.GetLineageByAssetAsync(assetId, ct);
        if (lineage is null)
        {
            return fallbackOwnerEntityId ?? assetId;
        }

        return lineage.MediaType switch
        {
            MediaEngine.Domain.Enums.MediaType.Books
                or MediaEngine.Domain.Enums.MediaType.Audiobooks
                or MediaEngine.Domain.Enums.MediaType.Comics => lineage.TargetForSelfScope,
            _ => lineage.TargetForParentScope,
        };
    }
}
