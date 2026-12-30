using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;
using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Application.Display;
using MediaEngine.Application.Reading;
using MediaEngine.Contracts.Progress;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Ingestion;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Reading;
using UglyToad.PdfPig;

namespace MediaEngine.Api.Endpoints;

internal static class KoReaderEndpoints
{
    internal static void MapKoReaderEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/read/kosync").WithTags("Reader")
            .WithMetadata(new KoSyncEndpoint()).RequireRateLimiting("reader_files");

        group.MapGet("/users/auth", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "private, no-store";
            return context.User.HasClaim(TuvimaClaimTypes.AuthenticationMethod, "kosync")
                ? Results.Ok(new ReaderAuthorization("OK")) : Results.Unauthorized();
        }).Produces<ReaderAuthorization>().RequireProfileOperation(ApplicationPermissionIds.ProgressRead);

        group.MapGet("/syncs/progress/{document}", (string document, HttpContext context, CancellationToken ct) =>
            SyncAsync(context, document, null, ct))
            .Produces<ReaderPosition>().RequireProfileOperation(ApplicationPermissionIds.ProgressRead);

        group.MapPut("/syncs/progress", async (HttpContext context, CancellationToken ct) =>
        {
            if (context.Request.ContentLength is null or <= 0 or > 16384)
            {
                return ApiErrors.BadRequest("Invalid reader progress.");
            }
            try
            {
                var push = await JsonSerializer.DeserializeAsync<ReaderPush>(context.Request.Body, cancellationToken: ct);
                if (push?.Document is null || push.Progress is not { Length: > 0 and <= 2048 } ||
                    push.Percentage is not (>= 0 and <= 1))
                {
                    return ApiErrors.BadRequest("Invalid reader progress.");
                }
                return await SyncAsync(context, push.Document, push, ct);
            }
            catch (JsonException)
            {
                return ApiErrors.BadRequest("Invalid reader progress.");
            }
        }).Produces<ReaderReceipt>().RequireProfileOperation(ApplicationPermissionIds.ProgressWrite);
    }

    // The protocol's sparse file checksum is only a per-pairing lookup hint.
    // Compare the ingestion fingerprint and a full SHA-256 before translating a point.
    internal static async Task<string> DocumentAsync(Stream file, CancellationToken ct)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        var bytes = new byte[1024];
        for (long offset = 0; offset < file.Length && offset <= 1L << 30; offset = offset == 0 ? 1024 : offset * 4)
        {
            file.Position = offset;
            var length = (int)Math.Min(bytes.Length, file.Length - offset);
            await file.ReadExactlyAsync(bytes.AsMemory(0, length), ct);
            digest.AppendData(bytes, 0, length);
        }
        file.Position = 0;
        return Convert.ToHexStringLower(digest.GetHashAndReset());
    }

    internal static async Task<IResult> DeliverAsync(HttpContext context, Guid assetId, string contentHash,
        string path, string contentType, DateTimeOffset modified, Microsoft.Net.Http.Headers.EntityTagHeaderValue tag,
        CancellationToken ct)
    {
        var services = context.RequestServices;
        var authority = await services.GetRequiredService<IRequestAuthorityResolver>().ResolveAsync(context, ct);
        if (authority.DeviceId is not { } device || authority.ActiveProfileId is not { } profile)
        {
            return ApiErrors.NotFound("Publication unavailable.");
        }
        var file = File.OpenRead(path);
        context.Response.RegisterForDispose(file);
        if ((await new AssetHasher().ComputeAsync(path, ct)).Hex != contentHash)
        {
            return ApiErrors.Conflict("The delivery could not be verified.");
        }
        var document = await DocumentAsync(file, ct);
        var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct));
        file.Position = 0;
        var delivery = new ReaderDelivery(device, profile, document, assetId, contentHash, hash);
        var repo = new ReaderDeliveryRepository(services.GetRequiredService<IDatabaseConnection>());
        return new Acquisition(Results.File(file, contentType, lastModified: modified, entityTag: tag,
            enableRangeProcessing: true), repo, delivery);
    }

    internal sealed class Acquisition(IResult result, ReaderDeliveryRepository repo, ReaderDelivery delivery) : IResult
    {
        public async Task ExecuteAsync(HttpContext context)
        {
            await result.ExecuteAsync(context);
            if (HttpMethods.IsGet(context.Request.Method) && context.Response.StatusCode == StatusCodes.Status200OK &&
                !context.RequestAborted.IsCancellationRequested)
            {
                await repo.RecordAsync(delivery, context.RequestAborted);
            }
        }
    }

    private static async Task<IResult> SyncAsync(HttpContext context, string document, ReaderPush? push, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        var services = context.RequestServices;
        var authority = await services.GetRequiredService<IRequestAuthorityResolver>().ResolveAsync(context, ct);
        if (!context.User.HasClaim(TuvimaClaimTypes.AuthenticationMethod, "kosync") ||
            authority.DeviceId is not { } device || authority.ActiveProfileId is not { } profile ||
            document.Length != 32 || !document.All(Uri.IsHexDigit))
        {
            return ApiErrors.NotFound("Publication unavailable.");
        }

        var deliveries = new ReaderDeliveryRepository(services.GetRequiredService<IDatabaseConnection>());
        var delivery = deliveries.Find(device, profile, document);
        if (delivery is null)
        {
            return ApiErrors.NotFound("Publication unavailable.");
        }

        var assetId = delivery.AssetId;
        var authorization = services.GetRequiredService<CatalogueResourceAuthorizationService>();
        var viewer = services.GetRequiredService<IViewerAccessService>();
        var permission = push is null ? ApplicationPermissionIds.ProgressRead : ApplicationPermissionIds.ProgressWrite;
        if (await authorization.EvaluateAssetAsync(authority, assetId, permission, ct) != CatalogueResourceAccess.Allowed ||
            await authorization.EvaluateAssetAsync(authority, assetId, ApplicationPermissionIds.LibraryRead, ct) != CatalogueResourceAccess.Allowed ||
            await authorization.IsVaultItemAsync(assetId, ct) ||
            !(await viewer.GetVisibleWorksAsync(ct)).Any(row => row.AssetId == assetId && DisplayMediaRules.IsReadKind(row.MediaType)))
        {
            return ApiErrors.NotFound("Publication unavailable.");
        }

        var asset = await services.GetRequiredService<IMediaAssetRepository>().FindByIdAsync(assetId, ct);
        if (asset is null || delivery.ContentHash != asset.ContentHash || !Path.IsPathFullyQualified(asset.FilePathRoot)
            || !File.Exists(asset.FilePathRoot))
        {
            return ApiErrors.NotFound("Publication unavailable.");
        }

        try
        {
            using var file = File.OpenRead(asset.FilePathRoot);
            if (!delivery.MatchesSource(Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct)),
                Path.GetExtension(asset.FilePathRoot)))
            {
                return ApiErrors.Conflict("The delivery could not be verified.");
            }
            file.Position = 0;
            var state = await services.GetRequiredService<IUserStateStore>().GetAsync(profile, assetId, ct);
            if (state is not null && state.ContentHash != delivery.ContentHash)
            {
                return ApiErrors.Conflict("The delivery could not be verified.");
            }
            if (push is null && state is null)
            {
                return Results.Ok(new ReaderDocument(document));
            }
            var isBook = Path.GetExtension(asset.FilePathRoot).Equals(".epub", StringComparison.OrdinalIgnoreCase);
            var key = isBook ? "cfi" : "page";
            var location = push?.Progress ?? state?.ExtendedProperties.GetValueOrDefault(key);
            if (string.IsNullOrWhiteSpace(location))
            {
                return ApiErrors.Unprocessable("The reader position cannot be mapped.");
            }

            string point;
            string external;
            if (isBook)
            {
                var mapped = KoReaderEpubPoint.Map(file, location, push is not null);
                if (mapped is null)
                {
                    return ApiErrors.Unprocessable("The reader position cannot be mapped.");
                }
                point = mapped.Cfi;
                external = mapped.XPointer;
            }
            else
            {
                var extension = Path.GetExtension(asset.FilePathRoot);
                var count = PageCount(file, extension);
                if (!int.TryParse(location, NumberStyles.None, CultureInfo.InvariantCulture, out var page) ||
                    page < 1 || page > count ||
                    (extension.Equals(".cbz", StringComparison.OrdinalIgnoreCase) &&
                        (await services.GetRequiredService<IComicPageService>().GetPageListAsync(asset.FilePathRoot, ct)).PageCount != count))
                {
                    return ApiErrors.Unprocessable("The reader position cannot be mapped.");
                }
                point = external = page.ToString(CultureInfo.InvariantCulture);
            }

            if (push is null)
            {
                await services.GetRequiredService<ReaderShelfRepository>()
                    .MarkExchangeAsync(device, profile, true, DateTimeOffset.UtcNow, ct);
                return Results.Ok(new ReaderPosition(document, external, state!.ProgressPct / 100d,
                    state.LastAccessed.ToUnixTimeSeconds(), "Library", "library"));
            }

            var now = DateTimeOffset.UtcNow;
            var accepted = await deliveries.PushAsync(delivery, point, new UserState
            {
                UserId = profile,
                AssetId = assetId,
                ContentHash = delivery.ContentHash,
                ProgressPct = push.Percentage!.Value * 100,
                LastAccessed = now,
                ExtendedProperties = new()
                {
                    [key] = point,
                    ["reader"] = isBook ? "foliate" : "page",
                    ["media_kind"] = "reading",
                    ["reader_session_id"] = $"kosync:{device:N}:{now.UtcTicks}",
                    ["koreader_position"] = external,
                },
            }, ct);
            if (!accepted)
            {
                return ApiErrors.Conflict("The delivery could not be verified.");
            }
            await services.GetRequiredService<ReaderShelfRepository>().MarkExchangeAsync(device, profile, true, now, ct);
            return Results.Ok(new ReaderReceipt(document, now.ToUnixTimeSeconds()));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or XmlException or ArgumentException
            or InvalidOperationException or UnauthorizedAccessException or ComicPageException)
        {
            return ApiErrors.Unprocessable("The reader position cannot be mapped.");
        }
    }

    private static int PageCount(Stream file, string extension)
    {
        if (extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var pdf = PdfDocument.Open(file);
                return pdf.NumberOfPages;
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                return 0;
            }
        }
        if (!extension.Equals(".cbz", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        // Restrict comics to simple numbered pages already in archive order.
        // Lexical and numeric sort, and both readers' page sets, must agree.
        using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        var width = 0;
        string? prefix = null;
        var index = 0;
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName == "ComicInfo.xml")
            {
                continue;
            }
            var name = Path.GetFileNameWithoutExtension(entry.FullName);
            prefix ??= name.StartsWith("page_", StringComparison.Ordinal) ? "page_" : "";
            if (!name.StartsWith(prefix, StringComparison.Ordinal))
            {
                return 0;
            }
            name = name[prefix.Length..];
            if (index == 0)
            {
                width = name.Length;
            }
            if (entry.Name != entry.FullName || Path.GetExtension(entry.Name).ToLowerInvariant() is not (".jpg" or ".png")
                || name.Length != width || !int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                || number != ++index)
            {
                return 0;
            }
        }
        return index;
    }
}
