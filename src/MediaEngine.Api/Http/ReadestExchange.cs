using System.Security.Cryptography;
using System.Text.Json;
using System.Xml;
using MediaEngine.Api.Security;
using MediaEngine.Contracts.Progress;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Api.Http;

// Both annotation clients use KOSync credentials with separate, explicit device grants.
internal static partial class ReadestExchange
{
    private sealed record Request(Book[] Books);
    private sealed record Book(string Hash, Key[]? Keys, Mark[]? Changes, Ack[]? Applied, Ack[]? Deleted, bool KeysComplete, string[]? RemovedKeys);
    private sealed record Key(string K);
    private sealed record Ack(long ServerId, long Version, string Status);
    private sealed record Mark(string Datetime, string PosFormat, string Pos0, string? Pos1,
        string? Text, string? Note, string? Color, string? Drawer);

    private static bool Granted(HttpContext context)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        return context.User.HasClaim(TuvimaClaimTypes.AuthenticationMethod, "kosync") &&
            (context.User.HasClaim(TuvimaClaimTypes.ClientVersion, "readest-1") || KoNotes(context) || Deletions(context));
    }

    // The stock KOReader progress pairing never receives annotation capabilities.
    private static bool KoNotes(HttpContext context) =>
        context.User.HasClaim(TuvimaClaimTypes.ClientVersion, "koreader-1") ||
        context.User.HasClaim(TuvimaClaimTypes.ClientVersion, "koreader-2");

    private static bool Deletions(HttpContext context) =>
        context.User.HasClaim(TuvimaClaimTypes.ClientVersion, "readest-2") ||
        context.User.HasClaim(TuvimaClaimTypes.ClientVersion, "koreader-2");

    internal static IResult Version(HttpContext context) => Granted(context)
        ? Results.Ok(new ReadestVersionResponse("1", "1", KoNotes(context)
            ? (Deletions(context) ? ["tuvima-notes", "explicit-removals"] : ["tuvima-notes"]) : []))
        : Results.Forbid();

    internal static Task<IResult> MatchAsync(HttpContext context, CancellationToken ct) =>
        HandleAsync(context, "match", ct);

    internal static Task<IResult> ExchangeAsync(HttpContext context, CancellationToken ct) =>
        HandleAsync(context, "exchange", ct);

    internal static Task<IResult> AckAsync(HttpContext context, CancellationToken ct) =>
        HandleAsync(context, "ack", ct);

    private static async Task<IResult> HandleAsync(HttpContext context, string action, CancellationToken ct)
    {
        if (!Granted(context))
        {
            return Results.Forbid();
        }
        if (!context.Request.HasJsonContentType() || context.Request.ContentLength is null or <= 0 or > 1048576)
        {
            return ApiErrors.BadRequest("Invalid annotation exchange.");
        }
        try
        {
            var request = await context.Request.ReadFromJsonAsync<Request>(cancellationToken: ct);
            if (request?.Books is not [{ Hash: { Length: 32 } } book] || !book.Hash.All(Uri.IsHexDigit))
            {
                return ApiErrors.BadRequest("Choose one delivered EPUB.");
            }
            var services = context.RequestServices;
            var authority = await services.GetRequiredService<IRequestAuthorityResolver>().ResolveAsync(context, ct);
            var access = services.GetRequiredService<CatalogueResourceAuthorizationService>();
            if (authority.DeviceId is not { } device || authority.ActiveProfileId is not { } profile ||
                services.GetRequiredService<ReaderDeliveryRepository>().Find(device, profile, book.Hash) is not { } delivery ||
                (await services.GetRequiredService<ReaderShelfAccess>().SelectedAsync(authority, ct))?.Contains(delivery.AssetId) != true ||
                await access.IsVaultItemAsync(delivery.AssetId, ct) ||
                await access.EvaluateAssetAsync(authority, delivery.AssetId, ApplicationPermissionIds.LibraryRead, ct) != CatalogueResourceAccess.Allowed ||
                await access.EvaluateAssetAsync(authority, delivery.AssetId, ApplicationPermissionIds.ProgressRead, ct) != CatalogueResourceAccess.Allowed ||
                await access.EvaluateAssetAsync(authority, delivery.AssetId, ApplicationPermissionIds.ProgressWrite, ct) != CatalogueResourceAccess.Allowed ||
                await services.GetRequiredService<IMediaAssetRepository>().FindByIdAsync(delivery.AssetId, ct) is not { } asset ||
                asset.ContentHash != delivery.ContentHash || !Path.IsPathFullyQualified(asset.FilePathRoot) ||
                !Path.GetExtension(asset.FilePathRoot).Equals(".epub", StringComparison.OrdinalIgnoreCase))
            {
                return ApiErrors.NotFound("Publication unavailable.");
            }

            await using var file = File.OpenRead(asset.FilePathRoot);
            if (!delivery.MatchesSource(Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct)), ".epub"))
            {
                return ApiErrors.Conflict("The delivery could not be verified.");
            }
            if (action == "match")
            {
                return Results.Ok(new ReadestMatchResponse([new(book.Hash, 1, 1)], "1"));
            }
            var receipts = new AnnotationReceipts(services.GetRequiredService<IDatabaseConnection>(), delivery);
            if (action == "ack")
            {
                var applied = book.Applied ?? [];
                var deleted = book.Deleted ?? [];
                if (book.Applied == null && book.Deleted == null || applied.Length + deleted.Length > 500 ||
                    applied.Concat(deleted).Any(a => a == null) || deleted.Length > 0 && !Deletions(context))
                {
                    return ApiErrors.BadRequest("Invalid receipts.");
                }
                foreach (var ack in applied.Where(a => a.Status == "applied"))
                {
                    await receipts.AcknowledgeAsync(ack.ServerId, ack.Version, ct);
                }
                foreach (var ack in deleted.Where(a => a.Status == "applied"))
                {
                    await receipts.AcknowledgeRemovalAsync(ack.ServerId, ct);
                }
                return Results.Ok(new ReadestAcknowledgement(true));
            }
            return await SyncAsync(services, delivery, receipts, book, file, Deletions(context), KoNotes(context), ct);
        }
        catch (JsonException) { return ApiErrors.BadRequest("Invalid annotation exchange."); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or XmlException or ArgumentException
            or OverflowException or UnauthorizedAccessException or InvalidOperationException)
        {
            return ApiErrors.Unprocessable("Cannot verify this annotation exchange.");
        }
    }
}
