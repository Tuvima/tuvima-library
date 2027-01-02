using System.Text;
using System.Xml;
using System.Xml.Linq;
using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Application.Display;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Services;
using Microsoft.Net.Http.Headers;

namespace MediaEngine.Api.Endpoints;

/// <summary>OPDS 1.2 acquisition feed for the active profile. An acquisition URL carries no authority.</summary>
internal static class OpdsEndpoints
{
    private const string Root = "/read/opds";
    private const string FeedType = "application/atom+xml;profile=opds-catalog;kind=acquisition";
    private const int PageSize = 20;
    private static readonly XNamespace Atom = "http://www.w3.org/2005/Atom";

    public static void MapOpdsEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapKoReaderEndpoints();
        foreach (var write in new[] { false, true })
        {
            var permission = write ? ApplicationPermissionIds.ProgressWrite : ApplicationPermissionIds.ProgressRead;
            app.MapMethods("/read/{assetId:guid}/kobo/{digest}", [write ? HttpMethods.Put : HttpMethods.Get],
                (Guid assetId, string digest, HttpContext context, CancellationToken ct) =>
                    KoboExchange.SyncAsync(assetId, digest, context, ct))
                .WithMetadata(new ReaderPasswordEndpoint()).WithTags("Reader")
                .RequireProfileOperation(permission).RequireCatalogueAssetAccess(permission)
                .RequireRateLimiting("reader_files");
        }
        app.MapMethods(Root, [HttpMethods.Get, HttpMethods.Head], BrowseAsync)
            .WithMetadata(new ReaderPasswordEndpoint())
            .WithTags("Reader")
            .WithName("GetOpdsCatalog")
            .WithSummary("Lists readable files for this profile in an OPDS acquisition feed.")
            .Produces<string>(StatusCodes.Status200OK, FeedType)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .RequireProfileOperation(ApplicationPermissionIds.LibraryRead)
            .RequireRateLimiting("reader_files");

        // Some OPDS clients infer the format from the URL. Require the actual extension and primary
        // visible copy on every request, including range requests and HEAD probes.
        app.MapMethods("/read/{assetId:guid}/file.{format}", [HttpMethods.Get, HttpMethods.Head], async (
            Guid assetId, HttpContext context, IViewerAccessService viewer,
            CatalogueResourceAuthorizationService authorization, IMediaAssetRepository assets, CancellationToken ct) =>
        {
            var row = (await viewer.GetVisibleWorksAsync(ct)).FirstOrDefault(item => item.AssetId == assetId);
            if (row is null || !DisplayMediaRules.IsReadKind(row.MediaType)
                || await authorization.IsVaultItemAsync(row.WorkId, ct))
            {
                return ApiErrors.NotFound("Catalogue unavailable.");
            }

            if (KoboExchange.Paired(context) && context.Request.RouteValues["format"] is string format &&
                format.Equals("epub", StringComparison.OrdinalIgnoreCase))
            {
                return await KoboExchange.DeliverAsync(context, row, assets, ct);
            }
            return await ReaderCopyDelivery.TryServeAsync(context, row, assets, ct)
                ?? await ReadEndpoints.ServeFileAsync(assetId, context, assets, ct);
        })
        .WithTags("Reader")
        .WithName("GetOpdsPublication")
        .WithSummary("Serves a visible publication in the format advertised by the OPDS catalog.")
        .WithMetadata(new ReaderPasswordEndpoint())
        .RequireProfileOperation(ApplicationPermissionIds.LibraryRead)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.LibraryRead)
        .RequireRateLimiting("reader_files");
    }

    private static (Guid After, string Search, bool Selected)? ParseQuery(IQueryCollection query)
    {
        var after = Guid.Empty;
        var search = query["q"].ToString().Trim();
        var selected = query.ContainsKey("shelf");
        if (query.Keys.Any(key => !key.Equals("q", StringComparison.OrdinalIgnoreCase)
            && !key.Equals("shelf", StringComparison.OrdinalIgnoreCase)
            && !key.Equals("after", StringComparison.OrdinalIgnoreCase))
            || selected && (query["shelf"].Count != 1 || query["shelf"] != "selected")
            || query["q"].Count > 1 || search.Length > 120 || search.Any(char.IsControl)
            || (query.TryGetValue("after", out var cursor) && (cursor.Count != 1
                || !Guid.TryParseExact(cursor[0], "D", out after) || after == Guid.Empty)))
        {
            return null;
        }

        return (after, search, selected);
    }

    private static async Task<IResult> BrowseAsync(
        HttpContext context,
        IRequestAuthorityResolver authorities,
        IViewerAccessService viewer,
        CatalogueResourceAuthorizationService authorization,
        IMediaAssetRepository assets,
        CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        context.Response.Headers[HeaderNames.XContentTypeOptions] = "nosniff";
        context.Response.Headers[HeaderNames.ContentSecurityPolicy] = "default-src 'none'; sandbox";

        var authority = await authorities.ResolveAsync(context, ct);
        if (ParseQuery(context.Request.Query) is not { } parsed)
        {
            return ApiErrors.BadRequest("Invalid catalogue search or cursor.");
        }
        var (after, search, selected) = parsed;

        // ASP.NET also matches /read/opds/. Resolve links against the /read/ directory in either case.
        var prefix = context.Request.Path.Value!.EndsWith('/') ? "../" : "";
        string Page(Guid cursor)
        {
            var url = prefix + (selected ? "opds?shelf=selected" : "opds");
            if (search.Length > 0)
            {
                url += (selected ? "&q=" : "?q=") + Uri.EscapeDataString(search);
            }

            return cursor == Guid.Empty ? url : url + (selected || search.Length > 0 ? "&" : "?") + $"after={cursor:D}";
        }

        var reader = context.User.HasClaim(TuvimaClaimTypes.AuthenticationMethod, "opds");
        HashSet<Guid>? shelf = null;
        if (selected)
        {
            if (!reader)
            {
                return ApiErrors.NotFound("Reader shelf unavailable.");
            }

            shelf = await context.RequestServices.GetRequiredService<ReaderShelfAccess>().SelectedAsync(authority, ct);
            if (shelf is null)
            {
                return ApiErrors.NotFound("Reader shelf unavailable.");
            }
        }
        // One primary file per visible work. The shared list excludes the Vault even for unlocked sessions.
        // A cursor is just an ordering key, never a lookup of an asset supplied by the caller.
        var candidates = (await viewer.GetVisibleWorksAsync(ct))
            .Where(row => DisplayMediaRules.IsReadKind(row.MediaType) && row.AssetId.CompareTo(after) > 0)
            .Where(row => shelf is null || shelf.Contains(row.AssetId))
            .DistinctBy(row => row.AssetId)
            .Where(row => search.Length == 0 || row.Title.Contains(search, StringComparison.OrdinalIgnoreCase)
                || row.Author?.Contains(search, StringComparison.OrdinalIgnoreCase) == true)
            .OrderBy(row => row.AssetId);
        var entries = new List<XElement>(PageSize);
        var last = Guid.Empty;
        var more = false;
        foreach (var batch in candidates.Chunk(PageSize + 1))
        {
            var paths = await assets.GetFilePathsAsync(batch.Select(row => row.AssetId).ToArray(), ct);
            foreach (var row in batch)
            {
                ct.ThrowIfCancellationRequested();
                if (!paths.TryGetValue(row.AssetId, out var path) || !Path.IsPathFullyQualified(path)
                    || !ReadEndpoints.TryGetReadableContentType(path, out var type)
                    || await authorization.EvaluateAssetAsync(authority, row.AssetId, ApplicationPermissionIds.LibraryRead, ct)
                        != CatalogueResourceAccess.Allowed
                    || await authorization.IsVaultItemAsync(row.WorkId, ct))
                {
                    continue;
                }

                var file = new FileInfo(path);
                if (!file.Exists)
                {
                    continue;
                }

                // Look ahead by one *eligible* file only, so a hidden title never causes a next link.
                if (entries.Count == PageSize)
                {
                    more = true;
                    break;
                }

                last = row.AssetId;
                entries.Add(new XElement(Atom + "entry",
                    new XElement(Atom + "id", $"urn:uuid:{last:D}"),
                    new XElement(Atom + "title", Text(row.Title)),
                    new XElement(Atom + "updated", file.LastWriteTimeUtc),
                    string.IsNullOrWhiteSpace(row.Author) ? null : Author(Text(row.Author)),
                    new XElement(Atom + "content", Path.GetExtension(path).TrimStart('.').ToUpperInvariant()),
                    Link("http://opds-spec.org/acquisition", $"{prefix}{last:D}/file"
                        + (reader ? Path.GetExtension(path).ToLowerInvariant() : string.Empty), type)));
            }

            if (more)
            {
                break;
            }
        }

        // Relative links keep the reader on the same origin and preserve a reverse proxy's path prefix.
        // Keep one opaque Atom feed ID across pages, distinct for each profile on a shared reader.
        var feedId = Hashing.DeterministicGuid(selected
            ? $"opds:{authority.ActiveProfileId:D}:shelf:{authority.DeviceId:D}" : $"opds:{authority.ActiveProfileId:D}");
        var feed = new XElement(Atom + "feed",
            new XElement(Atom + "id", $"urn:uuid:{feedId:D}"),
            new XElement(Atom + "title", selected ? "Reader shelf" : "Library"),
            new XElement(Atom + "updated", DateTime.UtcNow),
            Author("Library"),
            Link("start", prefix + (selected ? "opds?shelf=selected" : "opds")),
            Link("search", prefix + (selected ? "opds?shelf=selected&q={searchTerms}" : "opds?q={searchTerms}"), "application/atom+xml"),
            Link("self", Page(after)),
            more ? Link("next", Page(last)) : null,
            entries);
        if (reader && HttpMethods.IsGet(context.Request.Method) &&
            authority.DeviceId is { } device && authority.ActiveProfileId is { } profile)
        {
            await context.RequestServices.GetRequiredService<ReaderShelfAccess>().MarkCatalogAsync(device, profile, ct);
        }
        return Results.Text(feed.ToString(SaveOptions.DisableFormatting), FeedType, Encoding.UTF8);
    }

    private static XElement Author(string name) => new(Atom + "author", new XElement(Atom + "name", name));

    private static XElement Link(string rel, string href, string type = FeedType) =>
        new(Atom + "link", new XAttribute("rel", rel), new XAttribute("href", href), new XAttribute("type", type));

    // Metadata can contain control characters forbidden by XML 1.0. Preserve non-BMP characters.
    private static string Text(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            result.Append(!rune.IsBmp || XmlConvert.IsXmlChar((char)rune.Value) ? rune.ToString() : "\uFFFD");
        }

        return result.ToString();
    }
}
