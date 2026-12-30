using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Application.Display;
using MediaEngine.Application.Reading;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Reading;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Ingestion;
using Microsoft.AspNetCore.Mvc;

namespace MediaEngine.Api.Endpoints;

internal static class OfflineReadingEndpoints
{
    public static void MapOfflineReading(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/offline-reading/{assetId:guid}").WithTags("Reader")
            .RequireAuthorization(AuthPolicies.Authenticated).RequireRateLimiting("reader_files");

        group.MapGet("", async (Guid assetId, HttpContext http, [FromServices] IConfigurationLoader settings,
            CancellationToken ct) =>
        {
            if (await FindAsync(http, assetId, ct) is not { } book)
            {
                return ApiErrors.NotFound("Title unavailable.");
            }

            if (book.Length == 0)
            {
                return Offline();
            }

            string digest;
            try
            {
                var hasher = new AssetHasher();
                var identity = (await hasher.ComputeAsync(book.Path, ct)).Hex;
                if (identity != book.Hash)
                {
                    return Offline();
                }

                digest = book.Length <= AssetHasher.FullReadLimitBytes ? identity :
                    (await hasher.ComputeFullAsync(book.Path, ct)).Hex;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Offline();
            }
            // Keep title and creator only. No plot, unfiltered guide, future encounter or shared annotation is cached.
            return Results.Ok(new OfflinePublication(book.Hash, book.Extension, book.Length, book.Title,
                book.Author, Math.Max(1, settings.LoadTranscoding().VariantRetentionDays), digest));
        }).WithName("GetOfflineReadingManifest")
            .Produces<OfflinePublication>().ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireProfileOperation(ApplicationPermissionIds.LibraryRead)
            .RequireCatalogueAssetAccess(ApplicationPermissionIds.LibraryRead)
            .RequireClientScope(ClientApiScopes.DownloadsRead);

        group.MapGet("/file", async (Guid assetId, string hash, HttpContext http, IMediaAssetRepository assets, CancellationToken ct) =>
        {
            if (await FindAsync(http, assetId, ct) is not { } book || book.Hash != hash)
            {
                return ApiErrors.NotFound("Title unavailable.");
            }

            if (book.Length == 0)
            {
                return Offline();
            }

            return await ReadEndpoints.ServeFileAsync(assetId, http, assets, ct, hash);
        }).WithName("GetOfflineReadingFile")
            .Produces<byte[]>(StatusCodes.Status200OK, "application/epub+zip", "application/pdf", "application/vnd.comicbook+zip")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireProfileOperation(ApplicationPermissionIds.LibraryRead)
            .RequireCatalogueAssetAccess(ApplicationPermissionIds.LibraryRead)
            .RequireClientScope(ClientApiScopes.DownloadsRead);

        // A paired app may append one private reading note with an idempotency key. This gives it
        // no access to the Dashboard Notebook list, corrections, sharing or export.
        group.MapPost("/notes", async (Guid assetId, OfflineReadingNote request, HttpContext http, [FromServices] NotebookService notebook, CancellationToken ct) =>
        {
            if (await FindAsync(http, assetId, ct) is not { } book)
            {
                return ApiErrors.NotFound("Title unavailable.");
            }

            if (book.Length == 0)
            {
                return Offline();
            }

            if (request.Id == Guid.Empty || string.IsNullOrWhiteSpace(request.Text) ||
                (book.Extension == "epub" ? request.Cfi is null : request.Page is null))
            {
                return ApiErrors.BadRequest("Supply a note and its reading position.");
            }

            if (book.Hash != request.Hash)
            {
                return ApiErrors.Conflict("The file changed.");
            }

            var save = new NotebookSave(request.Page is null ? "text" : "page",
                new NotebookPosition(Cfi: request.Cfi, Page: request.Page),
                Source: "Library", ExternalId: request.Id.ToString("D"), ContentHash: book.Hash,
                Details: new NotebookDetails(Note: request.Text));
            var write = await notebook.AddAsync(book.Profile, assetId,
                new NotebookBatch(book.Hash, [save]), ct);
            return write.Status switch
            {
                NotebookWriteStatus.Invalid => ApiErrors.BadRequest("Check the reading position or note."),
                NotebookWriteStatus.Conflict => ApiErrors.Conflict("The file changed."),
                _ => Results.Ok(new NotebookResult(write.Count))
            };
        }).WithName("SaveOfflineReadingNote")
            .Produces<NotebookResult>().ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireProfileOperation(ApplicationPermissionIds.LibraryRead)
            .RequireCatalogueAssetAccess(ApplicationPermissionIds.ProgressWrite)
            .RequireClientScope(ClientApiScopes.ProgressWrite);
    }

    private static IResult Offline() => ApiErrors.Problem(StatusCodes.Status503ServiceUnavailable,
        "Storage unavailable", "Keep unsent changes and try again later.");

    private sealed record Publication(Guid Profile, string Hash, string Extension, long Length, string Title, string? Author, string Path);

    private static async Task<Publication?> FindAsync(HttpContext http, Guid assetId, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        var services = http.RequestServices;
        var authority = await services.GetRequiredService<IRequestAuthorityResolver>().ResolveAsync(http, ct);
        if (authority.PrincipalKind != PrincipalKind.DelegatedUserClient ||
            authority.DeviceId is null || authority.ActiveProfileId is not { } profile)
        {
            return null;
        }

        var viewer = services.GetRequiredService<IViewerAccessService>();
        var row = (await viewer.GetVisibleWorksAsync(ct)).FirstOrDefault(r => r.AssetId == assetId);
        var auth = services.GetRequiredService<CatalogueResourceAuthorizationService>();
        if (row is null || !DisplayMediaRules.IsReadKind(row.MediaType) || await auth.IsVaultItemAsync(row.WorkId, ct) ||
            await auth.EvaluateAssetAsync(authority, assetId, ApplicationPermissionIds.LibraryRead, ct) != CatalogueResourceAccess.Allowed)
        {
            return null;
        }

        var file = await services.GetRequiredService<IMediaAssetRepository>().FindByIdAsync(assetId, ct);
        if (file is null || !Path.IsPathFullyQualified(file.FilePathRoot) || string.IsNullOrWhiteSpace(file.ContentHash))
        {
            return null;
        }

        var info = new FileInfo(file.FilePathRoot);
        var extension = info.Extension.TrimStart('.').ToLowerInvariant();
        return extension is "epub" or "cbz" or "pdf"
            ? new(profile, file.ContentHash, extension, info.Exists ? info.Length : 0, row.Title, row.Author, info.FullName) : null;
    }
}
