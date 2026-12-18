using System.Text;
using System.Xml;
using System.Xml.Linq;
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
        app.MapGet(Root, BrowseAsync)
            .WithTags("Reader")
            .WithName("GetOpdsCatalog")
            .WithSummary("Lists readable files for this profile in an OPDS acquisition feed.")
            .Produces<string>(StatusCodes.Status200OK, FeedType)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .RequireProfileOperation(ApplicationPermissionIds.LibraryRead)
            .RequireRateLimiting("reader_files");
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

        // Accept only the continuation we issue. Never copy arbitrary request parameters into links.
        var query = context.Request.Query;
        var after = Guid.Empty;
        if (query.Count != 0 && (query.Count != 1 || query["after"].Count != 1
            || !Guid.TryParseExact(query["after"][0], "D", out after) || after == Guid.Empty))
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid catalogue cursor.");
        }

        // ASP.NET also matches /read/opds/. Resolve links against the /read/ directory in either case.
        var prefix = context.Request.Path.Value!.EndsWith('/') ? "../" : "";
        var authority = await authorities.ResolveAsync(context, ct);
        // One primary file per visible work. The shared list excludes the Vault even for unlocked sessions.
        // A cursor is just an ordering key, never a lookup of an asset supplied by the caller.
        var candidates = (await viewer.GetVisibleWorksAsync(ct))
            .Where(row => DisplayMediaRules.IsReadKind(row.MediaType) && row.AssetId.CompareTo(after) > 0)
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
                    Link("http://opds-spec.org/acquisition", $"{prefix}{last:D}/file", type)));
            }

            if (more)
            {
                break;
            }
        }

        // Relative links keep the reader on the same origin and preserve a reverse proxy's path prefix.
        // Keep one opaque Atom feed ID across pages, distinct for each profile on a shared reader.
        var feedId = Hashing.DeterministicGuid($"opds:{authority.ActiveProfileId:D}");
        var feed = new XElement(Atom + "feed",
            new XElement(Atom + "id", $"urn:uuid:{feedId:D}"),
            new XElement(Atom + "title", "Tuvima Library"),
            new XElement(Atom + "updated", DateTime.UtcNow),
            Author("Tuvima Library"),
            Link("start", prefix + "opds"),
            Link("self", prefix + (after == Guid.Empty ? "opds" : $"opds?after={after:D}")),
            more ? Link("next", $"{prefix}opds?after={last:D}") : null,
            entries);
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
