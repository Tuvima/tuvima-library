using System.Security.Claims;
using System.Security.Cryptography;
using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Reading;
using MediaEngine.Application.Reading;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Reading;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using Microsoft.Net.Http.Headers;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// Reader endpoints — serves the book file with byte ranges (the browser reader opens it and
/// unpacks pictures, styles and fonts itself), plus TOC, search results and metadata from
/// EPUB files in the library.
/// </summary>
public static class ReadEndpoints
{
    public static IEndpointRouteBuilder MapReadEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/read")
                       .WithTags("Reader");

        // ── Book metadata ────────────────────────────────────────────────

        group.MapGet("/{assetId:guid}/metadata", async (
            Guid assetId,
            IMediaAssetRepository assetRepo,
            IEpubContentService epubService,
            CancellationToken ct) =>
        {
            var asset = await assetRepo.FindByIdAsync(assetId, ct);
            if (asset is null)
            {
                return ApiErrors.NotFound($"Asset '{assetId}' not found.");
            }

            if (!File.Exists(asset.FilePathRoot))
            {
                return Results.Problem(
                    detail: "File not found on disk.",
                    statusCode: StatusCodes.Status500InternalServerError);
            }

            var metadata = await epubService.GetBookMetadataAsync(asset.FilePathRoot, ct);
            return Results.Ok(new EpubBookMetadataDto(
                metadata.Title,
                metadata.Author,
                metadata.ChapterCount,
                metadata.WordCount,
                metadata.Language,
                metadata.HasCoverImage)
            { ChapterWordCounts = metadata.ChapterWordCounts });
        })
        .WithName("GetBookMetadata")
        .WithSummary("Returns EPUB book metadata (title, author, chapter count, word count).")
        .Produces<EpubBookMetadataDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.LibraryRead)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.LibraryRead);

        // ── Table of Contents ────────────────────────────────────────────

        group.MapGet("/{assetId:guid}/toc", async (
            Guid assetId,
            IMediaAssetRepository assetRepo,
            IEpubContentService epubService,
            CancellationToken ct) =>
        {
            var asset = await assetRepo.FindByIdAsync(assetId, ct);
            if (asset is null)
            {
                return ApiErrors.NotFound($"Asset '{assetId}' not found.");
            }

            if (!File.Exists(asset.FilePathRoot))
            {
                return Results.Problem(
                    detail: "File not found on disk.",
                    statusCode: StatusCodes.Status500InternalServerError);
            }

            var toc = await epubService.GetTableOfContentsAsync(asset.FilePathRoot, ct);
            return Results.Ok(toc.Select(MapTocEntry).ToList());
        })
        .WithName("GetTableOfContents")
        .WithSummary("Returns the EPUB Table of Contents as a hierarchical tree.")
        .Produces<List<EpubTocEntryDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.LibraryRead)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.LibraryRead);

        // ── The book file itself, with byte ranges ───────────────────────

        // A browser reader opens the book (or comic) file directly and reads only the parts it
        // needs, so this serves the file with HTTP range support (and counts it against its own,
        // per-session "reader_files" limit, not the shared per-address streaming one). Access is the same asset gate
        // as every other reader call; a different kind of file (video, audio, ...) is never
        // served from here, even to someone who may read the library.
        group.MapMethods("/{assetId:guid}/file", [HttpMethods.Get, HttpMethods.Head], ServeFileAsync)
        .WithName("GetBookFile")
        .WithSummary("Serves the book or comic file itself with HTTP byte-range support.")
        .Produces(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status206PartialContent)
        .Produces(StatusCodes.Status304NotModified)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status416RangeNotSatisfiable)
        .RequireClientScope(ClientApiScopes.LibraryRead)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.LibraryRead)
        .RequireRateLimiting("reader_files");

        // ── Which reader opens this title ────────────────────────────────

        group.MapGet("/{assetId:guid}/format", async (
            Guid assetId,
            IMediaAssetRepository assetRepo,
            IReaderTitleService titles,
            CancellationToken ct) =>
        {
            var asset = await assetRepo.FindByIdAsync(assetId, ct);
            if (asset is null)
            {
                return ApiErrors.NotFound($"Asset '{assetId}' not found.");
            }

            var format = ReaderFormats.ReaderFormatOf(asset.FilePathRoot);
            var title = await titles.GetAsync(assetId, format == "comic", ct);
            return Results.Ok(new ReaderFormatDto { Format = format, Title = title.Title, Subtitle = title.Subtitle, Series = title.Series });
        })
        .WithName("GetReaderFormat")
        .WithSummary("Says which reader opens the title: epub, comic, pdf or unsupported.")
        .Produces<ReaderFormatDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.LibraryRead)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.LibraryRead);

        // ── Next issue (PDF and comic reader spec D13) ───────────────────

        group.MapGet("/{assetId:guid}/next", async (
            Guid assetId,
            ClaimsPrincipal user,
            HttpContext context,
            IReaderNextIssueService nextIssues,
            CancellationToken ct) =>
        {
            Guid? profileId = Guid.TryParse(user.FindFirstValue(TuvimaClaimTypes.ActiveProfileId), out var profile) ? profile : null;
            var next = await nextIssues.FindAsync(context, assetId, profileId, ct);
            return next is null
                ? ApiErrors.NotFound("There is no next issue.")
                : Results.Ok(new ReaderNextIssueDto
                {
                    AssetId = next.AssetId,
                    WorkId = next.WorkId,
                    CollectionId = next.CollectionId,
                    Series = next.Series,
                    Title = next.Title,
                });
        })
        .WithName("GetReaderNextIssue")
        .WithSummary("Returns the next owned issue in the comic's Series, or 404 when there is none.")
        .Produces<ReaderNextIssueDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.LibraryRead)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.LibraryRead);

        // ── Comic pages (PDF and comic reader spec D2, D16, D18) ─────────

        // The page list and one page picture at a time, for CBZ, CBR and CB7 alike. Same asset gate as the file itself.
        group.MapGet("/{assetId:guid}/pages", async (
            Guid assetId,
            IMediaAssetRepository assetRepo,
            IComicPageService pages,
            CancellationToken ct) =>
        {
            var asset = await assetRepo.FindByIdAsync(assetId, ct);
            if (asset is null || !ReaderFormats.IsComic(asset.FilePathRoot))
            {
                return ApiErrors.NotFound($"Asset '{assetId}' not found.");
            }

            try
            {
                return Results.Ok(await pages.GetPageListAsync(asset.FilePathRoot, ct));
            }
            catch (ComicPageException ex)
            {
                return ComicFailure(ex);
            }
        })
        .WithName("GetComicPages")
        .WithSummary("Returns a comic's pages in reading order (number and picture size).")
        .Produces<ComicPageListDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .RequireClientScope(ClientApiScopes.LibraryRead)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.LibraryRead)
        .RequireRateLimiting("reader_files");

        group.MapGet("/{assetId:guid}/pages/{page:int}", async (
            Guid assetId,
            int page,
            int? width,
            HttpContext ctx,
            IMediaAssetRepository assetRepo,
            IComicPageService pages,
            CancellationToken ct) =>
        {
            var asset = await assetRepo.FindByIdAsync(assetId, ct);
            if (asset is null || !ReaderFormats.IsComic(asset.FilePathRoot))
            {
                return ApiErrors.NotFound($"Asset '{assetId}' not found.");
            }

            try
            {
                var image = await pages.GetPageAsync(asset.FilePathRoot, page, width ?? 0, ct);
                ctx.Response.Headers.CacheControl = "private, max-age=3600";
                ctx.Response.Headers[HeaderNames.XContentTypeOptions] = "nosniff";
                ctx.Response.Headers[HeaderNames.ContentSecurityPolicy] = "default-src 'none'; sandbox";
                return Results.File(image.Bytes, image.ContentType);
            }
            catch (ComicPageException ex)
            {
                return ComicFailure(ex);
            }
        })
        .WithName("GetComicPage")
        .WithSummary("Returns one comic page as a picture, at one of the allowed widths (0 or none for the original).")
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .RequireClientScope(ClientApiScopes.LibraryRead)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.LibraryRead)
        .RequireRateLimiting("reader_files");

        // ── Full-text search ─────────────────────────────────────────────

        group.MapGet("/{assetId:guid}/search", async (
            Guid assetId,
            string? q,
            IMediaAssetRepository assetRepo,
            IEpubContentService epubService,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(q) || q.Length < 2)
            {
                return ApiErrors.BadRequest("Search query must be at least 2 characters.");
            }

            var asset = await assetRepo.FindByIdAsync(assetId, ct);
            if (asset is null)
            {
                return ApiErrors.NotFound($"Asset '{assetId}' not found.");
            }

            if (!File.Exists(asset.FilePathRoot))
            {
                return Results.Problem(
                    detail: "File not found on disk.",
                    statusCode: StatusCodes.Status500InternalServerError);
            }

            var hits = await epubService.SearchAsync(asset.FilePathRoot, q, ct);
            return Results.Ok(hits.Select(hit => new EpubSearchHitDto(
                hit.ChapterIndex,
                hit.ChapterTitle,
                hit.ContextSnippet,
                hit.MatchOffset)).ToList());
        })
        .WithName("SearchEpub")
        .WithSummary("Full-text search across all chapters (case-insensitive, min 2 chars).")
        .Produces<List<EpubSearchHitDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.LibraryRead)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.LibraryRead);

        // ── Resolve Work ID to Asset ID ──────────────────────────────────

        group.MapGet("/resolve/{workId:guid}", async (
            Guid workId,
            ClaimsPrincipal user,
            HttpContext context,
            CatalogueResourceAuthorizationService authorization,
            CancellationToken ct) =>
        {
            Guid? profileId = Guid.TryParse(user.FindFirstValue(TuvimaClaimTypes.ActiveProfileId), out var profile) ? profile : null;
            var assetId = await authorization.FindAuthorizedAssetForWorkAsync(
                context, workId, profileId, ApplicationPermissionIds.LibraryRead, ct);
            if (assetId is null)
            {
                return ApiErrors.NotFound($"No readable asset found for Work '{workId}'.");
            }

            return Results.Ok(new ResolveWorkToAssetResponse(assetId: assetId.Value));
        })
        .WithName("ResolveWorkToAsset")
        .WithSummary("Resolves a Work ID to its primary MediaAsset ID for reading.")
        .Produces<ResolveWorkToAssetResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.LibraryRead);

        return app;
    }

    internal static async Task<IResult> ServeFileAsync(
        Guid assetId, HttpContext ctx, IMediaAssetRepository assetRepo, CancellationToken ct, string? expectedHash = null)
    {
        var asset = await assetRepo.FindByIdAsync(assetId, ct);
        if (asset is null
            || (expectedHash is not null && asset.ContentHash != expectedHash)
            || !TryGetReadableContentType(asset.FilePathRoot, out var contentType)
            || !Path.IsPathRooted(asset.FilePathRoot)
            || (ctx.Request.RouteValues["format"] is string format
                && !Path.GetExtension(asset.FilePathRoot).Equals("." + format, StringComparison.OrdinalIgnoreCase)))
        {
            return ApiErrors.NotFound($"Asset '{assetId}' not found.");
        }

        var file = new FileInfo(asset.FilePathRoot);
        if (!file.Exists)
        {
            return ApiErrors.NotFound($"Asset '{assetId}' not found.");
        }

        // Strong validator: changes whenever the file's size or write time changes, so a
        // resumed range request (If-Range) can never splice bytes from two versions.
        var lastModified = new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero);
        var entityTag = new EntityTagHeaderValue(
            $"\"{file.Length:x}-{file.LastWriteTimeUtc.Ticks:x}\"");

        // Every request is authorised again; a cached copy may be reused only after that.
        ctx.Response.Headers.CacheControl = "private, no-cache";
        ctx.Response.Headers[HeaderNames.XContentTypeOptions] = "nosniff";
        ctx.Response.Headers[HeaderNames.ContentSecurityPolicy] = "default-src 'none'; sandbox";

        if (HttpMethods.IsGet(ctx.Request.Method) && ctx.User.HasClaim(TuvimaClaimTypes.AuthenticationMethod, "opds") &&
            ctx.User.HasClaim(TuvimaClaimTypes.Scope, ClientApiScopes.ProgressWrite) && !ctx.Request.Headers.ContainsKey("Range"))
        {
            return await KoReaderHttpHandler.DeliverAsync(ctx, assetId, asset.ContentHash, file.FullName,
                contentType, lastModified, entityTag, ct);
        }

        if (ctx.User.HasClaim(TuvimaClaimTypes.AuthenticationMethod, "opds"))
        {
            var authority = await ctx.RequestServices.GetRequiredService<IRequestAuthorityResolver>().ResolveAsync(ctx, ct);
            if (authority.DeviceId is not { } device || authority.ActiveProfileId is not { } profile)
            {
                return ApiErrors.NotFound("Publication unavailable.");
            }

            var guarded = PairedReaderStream.Open(ctx, file, device, profile);
            // A read-only shelf client can offer the SHA-256 of its local
            // copy. Compare actual bytes under the same revocation checks.
            // Keep ordinary range and time-based validators unchanged.
            if (HttpMethods.IsGet(ctx.Request.Method) && !ctx.Request.Headers.ContainsKey("Range") &&
                ctx.Request.Headers.IfNoneMatch.ToString() is { Length: 66 } candidate &&
                candidate[0] == '"' && candidate[^1] == '"' && candidate[1..^1].All(Uri.IsHexDigit))
            {
                var digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(guarded, ct));
                guarded.Position = 0;
                entityTag = new EntityTagHeaderValue($"\"{digest}\"");
            }
            return Results.File(guarded, contentType, lastModified: lastModified, entityTag: entityTag, enableRangeProcessing: true);
        }
        return Results.File(
            file.FullName,
            contentType,
            fileDownloadName: null,
            lastModified: lastModified,
            entityTag: entityTag,
            enableRangeProcessing: true);
    }

    // Only reading formats are served by /file. The list is deliberately short: adding a type
    // here is a decision to let a browser reader open it.
    private static readonly Dictionary<string, string> ReadableContentTypes =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [".epub"] = "application/epub+zip",
            [".cbz"] = "application/vnd.comicbook+zip",
            [".cbr"] = "application/vnd.comicbook-rar",
            [".cb7"] = "application/x-cb7",
            [".pdf"] = "application/pdf",
        };

    private static IResult ComicFailure(ComicPageException ex) => ex.Failure switch
    {
        ComicPageFailure.NoSuchPage => ApiErrors.NotFound(ex.Message),
        ComicPageFailure.BadWidth => ApiErrors.BadRequest(ex.Message),
        _ => Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status422UnprocessableEntity),
    };

    internal static bool TryGetReadableContentType(string? filePath, out string contentType)
    {
        contentType = string.Empty;
        if (string.IsNullOrEmpty(filePath)
            || !ReadableContentTypes.TryGetValue(Path.GetExtension(filePath), out var found))
        {
            return false;
        }

        contentType = found;
        return true;
    }

    private static EpubTocEntryDto MapTocEntry(MediaEngine.Domain.Models.EpubTocEntry entry) => new()
    {
        Title = entry.Title,
        ChapterIndex = entry.ChapterIndex,
        FragmentId = entry.FragmentId,
        Children = entry.Children.Select(MapTocEntry).ToList(),
    };
}
