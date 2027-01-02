using System.Security.Cryptography;
using System.Text.Json;
using System.Xml;
using MediaEngine.Api.Security;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Api.Http;

// Readest's BookOrbit notes connector uses KOSync credentials but requires its own explicit grant.
internal static partial class ReadestExchange
{
    internal sealed record VersionResponse(string PluginVersion, string ServerVersion, string[] Capabilities);
    internal sealed record Match(string Hash, int BookId, int BookFileId);
    internal sealed record MatchResponse(Match[] Matches, string LibraryVersion);
    internal sealed record Acknowledgement(bool Accepted);
    internal sealed record Annotation(long ServerId, long Version, string Key, string Datetime, string DatetimeUpdated,
        string Drawer, string Color, string Text, string? Note, string PosFormat, string Pos0, string? Pos1);
    internal sealed record Changes(List<Annotation> Add, List<Annotation> Edit, Annotation[] Delete);
    internal sealed record BookResult(string Hash, int BookId, Changes ToApply, bool More, int SkippedNoPosition);
    internal sealed record Exchange(BookResult[] Results, string[] Unmatched);

    private sealed record Request(Book[] Books);
    private sealed record Book(string Hash, Key[]? Keys, Mark[]? Changes, Ack[]? Applied);
    private sealed record Key(string K);
    private sealed record Ack(long ServerId, long Version, string Status);
    private sealed record Mark(string Datetime, string PosFormat, string Pos0, string? Pos1,
        string? Text, string? Note, string? Color, string? Drawer);

    private static bool Granted(HttpContext context)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        return context.User.HasClaim(TuvimaClaimTypes.AuthenticationMethod, "kosync") &&
            context.User.HasClaim(TuvimaClaimTypes.ClientVersion, "readest-1");
    }

    internal static IResult Version(HttpContext context) => Granted(context)
        ? Results.Ok(new VersionResponse("1", "1", []))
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
                return Results.Ok(new MatchResponse([new(book.Hash, 1, 1)], "1"));
            }
            var receipts = new ReadestReceipts(services.GetRequiredService<IDatabaseConnection>(), delivery);
            if (action == "ack")
            {
                if (book.Applied is not { Length: <= 500 } applied || applied.Any(a => a is null))
                {
                    return ApiErrors.BadRequest("Invalid receipts.");
                }
                foreach (var ack in applied.Where(a => a.Status == "applied"))
                {
                    await receipts.AcknowledgeAsync(ack.ServerId, ack.Version, ct);
                }
                return Results.Ok(new Acknowledgement(true));
            }
            return await SyncAsync(services, delivery, receipts, book, file, ct);
        }
        catch (JsonException) { return ApiErrors.BadRequest("Invalid annotation exchange."); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or XmlException or ArgumentException
            or OverflowException or UnauthorizedAccessException or InvalidOperationException)
        {
            return ApiErrors.Unprocessable("Cannot verify this annotation exchange.");
        }
    }
}
