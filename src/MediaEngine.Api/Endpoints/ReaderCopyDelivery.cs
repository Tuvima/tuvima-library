using System.Security.Cryptography;
using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Domain.Contracts;
using MediaEngine.Ingestion;
using MediaEngine.Storage;
using MediaEngine.Storage.Artwork;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Display;
using Microsoft.Net.Http.Headers;

namespace MediaEngine.Api.Endpoints;

/// <summary>Called only after the acquisition route checks profile, application, visibility and Vault.</summary>
internal static class ReaderCopyDelivery
{
    internal static async Task<IResult?> TryServeAsync(HttpContext context, DisplayWorkRow row,
        IMediaAssetRepository assets, CancellationToken ct)
    {
        if (!context.User.HasClaim(TuvimaClaimTypes.AuthenticationMethod, "opds") ||
            context.Request.RouteValues["format"] is not string format ||
            !format.Equals("epub", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var services = context.RequestServices;
        var authority = await services.GetRequiredService<IRequestAuthorityResolver>().ResolveAsync(context, ct);
        if (authority.DeviceId is not { } device || authority.ActiveProfileId is not { } profile)
        {
            return null;
        }
        var database = services.GetRequiredService<IDatabaseConnection>();
        var deliveries = new ReaderDeliveryRepository(database);
        if (!deliveries.PrefersCopies(device, profile))
        {
            return null;
        }

        var asset = await assets.FindByIdAsync(row.AssetId, ct);
        if (asset is null || !Path.IsPathFullyQualified(asset.FilePathRoot) ||
            !Path.GetExtension(asset.FilePathRoot).Equals(".epub", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(asset.FilePathRoot) || new FileInfo(asset.FilePathRoot).Length > EpubMetadataTagger.DeliveryLimit)
        {
            return null;
        }

        var owners = new[] { row.AssetId, asset.EditionId, row.WorkId };
        var canonical = await new CanonicalValueRepository(database).GetByEntitiesAsync(owners, ct);
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in new[] { "title", "author", "publisher" })
        {
            var chosen = owners.SelectMany(owner => canonical.GetValueOrDefault(owner) ?? [])
                .FirstOrDefault(field => field.Key == key);
            if (chosen is { IsConflicted: false, NeedsReview: false } && !string.IsNullOrWhiteSpace(chosen.Value))
            {
                fields.Add(key, chosen.Value);
            }
        }

        // Limit embedded art to the actual edition or the visible work. A fallback
        // from a different title is not a verified cover of this publication.
        string? cover = null;
        var selection = await new MediaEditorEditionArtworkRepository(database).GetEffectiveAssetCoverAsync(row.AssetId, ct);
        if (selection?.Variant is { SourceProvider: "user_upload" } image && string.IsNullOrWhiteSpace(image.SourceUrl) &&
            (selection.SourceEntityId == asset.EditionId || selection.SourceEntityId == row.WorkId))
        {
            using var connection = database.CreateConnection();
            var paths = ArtworkAssetRepository.QueryContentPaths(connection, image.ArtworkAssetId);
            cover = paths?.OriginalPath ?? paths?.LargePath;
        }

        if (fields.Count == 0 && cover is null)
        {
            return null;
        }

        await using var source = File.OpenRead(asset.FilePathRoot);
        if ((await new AssetHasher().ComputeAsync(asset.FilePathRoot, ct)).Hex != asset.ContentHash)
        {
            return ApiErrors.Conflict("The publication changed. Refresh the catalog and try again.");
        }

        var originalHash = Convert.ToHexStringLower(await SHA256.HashDataAsync(source, ct));
        source.Position = 0;
        // Never put a generated copy in the source folder, the scanner or a shared cache.
        var copy = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        context.Response.RegisterForDispose(copy);
        if (!await EpubMetadataTagger.TryWriteDeliveryCopyAsync(source, copy, fields, cover, ct))
        {
            await copy.DisposeAsync();
            return null;
        }

        if (originalHash != Convert.ToHexStringLower(await SHA256.HashDataAsync(source, ct)) ||
            !deliveries.PrefersCopies(device, profile))
        {
            return ApiErrors.Conflict("Refresh the catalog before downloading this publication.");
        }
        var document = await KoReaderEndpoints.DocumentAsync(copy, ct);
        var deliveredHash = Convert.ToHexStringLower(await SHA256.HashDataAsync(copy, ct));
        copy.Position = 0;
        var delivery = new ReaderDelivery(device, profile, document, row.AssetId, asset.ContentHash, deliveredHash)
        {
            SourceFullHash = originalHash,
            LocatorMapping = ReaderDelivery.EpubSameSpine,
        };

        // A changed cover can change the delivered bytes without touching the source mtime.
        var tag = new EntityTagHeaderValue($"\"{deliveredHash}\"");
        context.Response.Headers.CacheControl = "private, no-cache";
        context.Response.Headers[HeaderNames.XContentTypeOptions] = "nosniff";
        context.Response.Headers[HeaderNames.ContentSecurityPolicy] = "default-src 'none'; sandbox";
        var result = Results.File(copy, "application/epub+zip", entityTag: tag, enableRangeProcessing: true);
        return new KoReaderEndpoints.Acquisition(result, deliveries, delivery);
    }
}
