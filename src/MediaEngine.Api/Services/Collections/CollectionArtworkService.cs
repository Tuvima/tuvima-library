using MediaEngine.Application.Artwork;
using MediaEngine.Application.Collections;
using MediaEngine.Contracts.Artwork;
using MediaEngine.Contracts.Collections;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Contracts;
using static MediaEngine.Application.Collections.CollectionResponseFormatting;

namespace MediaEngine.Api.Services.Collections;

/// <summary>One artwork file of a collection, ready to send.</summary>
internal sealed record CollectionArtworkFile(byte[] Bytes, string ContentType, string FileName);

/// <summary>The picture a person uploaded, as the artwork service reads it.</summary>
internal sealed record CollectionArtworkUploadFile(long Length, string FileName, string ContentType, Func<Stream> OpenReadStream);

/// <summary>
/// The request's form as the artwork service reads it: whether the request is a form, and the uploaded file when asked for (read
/// only after the earlier checks pass, as the connection point always did).
/// </summary>
internal sealed record CollectionArtworkUploadSource(bool HasForm, Func<CancellationToken, Task<CollectionArtworkUploadFile?>> ReadFileAsync);

/// <summary>
/// Serves, replaces and clears the custom artwork of a collection (poster, background and logo). Moved out of
/// <c>CollectionEndpoints</c> unchanged (health pass WP19).
/// </summary>
internal sealed class CollectionArtworkService(
    ICollectionRepository collectionRepo,
    ArtworkAssetService artworkAssets)
{
    public async Task<CollectionOutcome<CollectionArtworkFile>> ReadAsync(Guid id, string slot, Profile? activeProfile, CancellationToken ct)
    {
        var collection = await collectionRepo.GetByIdAsync(id, ct);
        if (collection is null)
        {
            return CollectionOutcome.NotFound($"Collection '{id}' not found.");
        }

        if (!CollectionAccessPolicy.CanAccess(collection, activeProfile))
        {
            return CollectionOutcome.Forbid();
        }

        if (!TryGetCollectionArtwork(collection, slot, out var artworkPath, out var artworkMimeType))
        {
            return CollectionOutcome.BadRequest("Artwork slot must be poster, background, or logo.");
        }

        if (string.IsNullOrWhiteSpace(artworkPath) || !File.Exists(artworkPath))
        {
            return CollectionOutcome.NotFound($"Collection '{id}' has no {slot} artwork.");
        }

        var bytes = await File.ReadAllBytesAsync(artworkPath, ct);
        return new CollectionArtworkFile(
            bytes,
            string.IsNullOrWhiteSpace(artworkMimeType) ? GetCollectionArtworkMimeType(artworkPath) : artworkMimeType,
            Path.GetFileName(artworkPath));
    }

    public async Task<CollectionOutcome<CollectionArtworkUploadResponse>> UploadAsync(
        Guid id,
        string slot,
        CollectionCaller caller,
        CollectionArtworkUploadSource source,
        CancellationToken ct)
    {
        var activeProfile = caller.Profile;
        var collection = await collectionRepo.GetByIdAsync(id, ct);
        if (collection is null)
        {
            return CollectionOutcome.NotFound($"Collection '{id}' not found.");
        }

        // A Series' own cover, background and logo are the owner's to choose (universal editor v8 D5); the permission check below still decides who may.
        if (!CollectionAccessPolicy.CanEdit(collection, activeProfile, caller.IsAdministrator))
        {
            return CollectionOutcome.Forbid();
        }

        if (!TryGetCollectionArtwork(collection, slot, out var currentPath, out _))
        {
            return CollectionOutcome.BadRequest("Artwork slot must be poster, background, or logo.");
        }

        if (!source.HasForm)
        {
            return CollectionOutcome.BadRequest("Expected multipart form data.");
        }

        var file = await source.ReadFileAsync(ct);
        if (file is null || file.Length == 0)
        {
            return CollectionOutcome.BadRequest("No file uploaded.");
        }

        if (file.Length > 5 * 1024 * 1024)
        {
            return CollectionOutcome.BadRequest("Artwork must be 5 MB or smaller.");
        }

        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        var mimeType = NormalizeCollectionArtworkMimeType(file.ContentType, extension);
        if (mimeType is null)
        {
            return CollectionOutcome.BadRequest("Artwork must be a JPEG or PNG image.");
        }

        if (slot.Equals("logo", StringComparison.OrdinalIgnoreCase) && mimeType != "image/png")
        {
            return CollectionOutcome.BadRequest("Collection logos must be transparent PNG images.");
        }

        var normalizedSlot = slot.ToLowerInvariant();
        var role = normalizedSlot switch
        {
            "background" => "Background",
            "logo" => "Logo",
            _ => "Primary",
        };
        await using var upload = file.OpenReadStream();
        var canonical = await artworkAssets.UploadAsync(
            upload,
            extension,
            "Collection",
            id,
            new ArtworkLinkRequest(Guid.Empty, role, Preferred: true, EntityLabel: collection.DisplayName),
            "user_upload",
            null,
            ct);
        var targetPath = artworkAssets.ResolveContentPath(canonical.Id, null)
            ?? throw new InvalidOperationException("Canonical artwork was stored without readable content.");

        await collectionRepo.UpdateCollectionArtworkAsync(id, normalizedSlot, targetPath, mimeType, ct);
        return new CollectionArtworkUploadResponse($"/collections/{id}/artwork/{normalizedSlot}", normalizedSlot);
    }

    public async Task<CollectionOutcome<CollectionDone>> DeleteAsync(Guid id, string slot, CollectionCaller caller, CancellationToken ct)
    {
        var activeProfile = caller.Profile;
        var collection = await collectionRepo.GetByIdAsync(id, ct);
        if (collection is null)
        {
            return CollectionOutcome.NotFound($"Collection '{id}' not found.");
        }

        // A Series' own cover, background and logo are the owner's to choose (universal editor v8 D5); the permission check below still decides who may.
        if (!CollectionAccessPolicy.CanEdit(collection, activeProfile, caller.IsAdministrator))
        {
            return CollectionOutcome.Forbid();
        }

        if (!TryGetCollectionArtwork(collection, slot, out var artworkPath, out _))
        {
            return CollectionOutcome.BadRequest("Artwork slot must be poster, background, or logo.");
        }

        var role = slot.ToLowerInvariant() switch
        {
            "background" => "Background",
            "logo" => "Logo",
            _ => "Primary",
        };
        var workspace = await artworkAssets.GetEntityAsync("Collection", id, ct);
        foreach (var link in workspace.Variants.Where(variant =>
                     string.Equals(variant.Role, role, StringComparison.OrdinalIgnoreCase)
                     && variant.IsPreferred))
        {
            await artworkAssets.RemoveLinkAsync(link.LinkId, ct);
        }

        await collectionRepo.UpdateCollectionArtworkAsync(id, slot, null, null, ct);
        return new CollectionDone();
    }

    private static bool TryGetCollectionArtwork(Collection collection, string slot, out string? path, out string? mimeType)
    {
        (path, mimeType) = slot.ToLowerInvariant() switch
        {
            "poster" => (collection.CoverArtworkPath, collection.CoverArtworkMimeType),
            "background" => (collection.BackgroundArtworkPath, collection.BackgroundArtworkMimeType),
            "logo" => (collection.LogoArtworkPath, collection.LogoArtworkMimeType),
            _ => (null, null),
        };
        return slot.Equals("poster", StringComparison.OrdinalIgnoreCase)
            || slot.Equals("background", StringComparison.OrdinalIgnoreCase)
            || slot.Equals("logo", StringComparison.OrdinalIgnoreCase);
    }
}
