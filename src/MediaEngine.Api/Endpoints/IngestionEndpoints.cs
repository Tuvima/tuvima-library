using Dapper;
using MediaEngine.Api.Http;
using MediaEngine.Api.Models;
using MediaEngine.Api.Realtime;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services;
using MediaEngine.Api.Services.Unmatched;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Ingestion;
using MediaEngine.Contracts.Paging;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Services;
using MediaEngine.Storage.Contracts;
using Microsoft.Extensions.Options;

namespace MediaEngine.Api.Endpoints;

public static class IngestionEndpoints
{
    private const string MissingAssetMessage = "The library asset could not be found.";

    /// <summary>The configured folders that are not part of a Vault library, in their configured order.</summary>
    internal static async Task<IReadOnlyList<string>> NonVaultDirectoriesAsync(
        IEnumerable<string> directories,
        IVaultPathClassifier vaultPaths,
        CancellationToken ct)
    {
        var kept = new List<string>();
        foreach (var directory in directories)
        {
            if (!await vaultPaths.IsVaultPathAsync(directory, ct).ConfigureAwait(false))
            {
                kept.Add(directory);
            }
        }

        return kept;
    }

    public static IEndpointRouteBuilder MapIngestionEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/ingestion")
                       .WithTags("Ingestion");

        group.MapGet("/presentation", async (
            HttpContext http,
            IRequestAuthorityResolver authorities,
            IIngestionPresentationReadService readService,
            int? currentLimit,
            int? recentDayLimit,
            int? recentItemsPerDay,
            CancellationToken ct) =>
        {
            // The one "need review" number counts what the Needs Review list holds for this caller, files included for an administrator.
            var includeFiles = UnmatchedScope.For(await authorities.ResolveAsync(http, ct)).AllLibraries;
            return Results.Ok(await readService.GetSnapshotAsync(
                currentLimit ?? MediaEngine.Api.Services.ReadServices.IngestionPresentationReadService.DefaultCurrentLimit,
                recentDayLimit ?? 3,
                recentItemsPerDay ?? 9,
                includeFiles,
                ct));
        })
        .WithName("GetIngestionPresentation")
        .WithSummary("Returns the bounded media-centric Ingestion page projection.")
        .Produces<IngestionPresentationSnapshotDto>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.IngestionStatusRead);

        group.MapGet("/queue-progress", (IIngestionQueueProgressService progress) => Results.Ok(progress.Current))
        .WithName("GetIngestionQueueProgress")
        .WithSummary("Returns the live ingestion numbers: files found, tally by type, the bar, and the run state.")
        .Produces<IngestionQueueProgressDto>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.IngestionStatusRead);

        group.MapGet("/media-groups", async (
            IIngestionPresentationReadService readService,
            int? offset,
            int? limit,
            CancellationToken ct) =>
        {
            var page = PagedRequest.From(offset, limit, 50, 100);
            return Results.Ok(await readService.GetCurrentMediaAsync(page.Offset, page.Limit, ct));
        })
        .WithName("GetCurrentIngestionMediaGroups")
        .WithSummary("Returns paged media groups currently entering the library.")
        .Produces<PagedResponse<IngestionMediaGroupDto>>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.IngestionStatusRead);

        group.MapGet("/recent-additions", async (
            IIngestionPresentationReadService readService,
            string? search,
            string? lane,
            DateTimeOffset? start,
            DateTimeOffset? end,
            string? sort,
            string? status,
            int? offset,
            int? limit,
            CancellationToken ct) =>
        {
            var page = PagedRequest.From(offset, limit, 50, 100);
            return Results.Ok(await readService.GetRecentAdditionsAsync(search, lane, start, end, page.Offset, page.Limit, sort, status, ct));
        })
        .WithName("GetRecentIngestionAdditions")
        .WithSummary("Returns paged media additions, one row per group, by when each first became Ready.")
        .Produces<PagedResponse<IngestionMediaGroupDto>>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.IngestionHistoryRead);

        group.MapGet("/media-groups/{groupId:guid}", async (
            Guid groupId,
            IIngestionPresentationReadService readService,
            CancellationToken ct) =>
        {
            var item = await readService.GetMediaGroupAsync(groupId, ct);
            return item is null ? ApiErrors.NotFound("That ingestion media group was not found.") : Results.Ok(item);
        })
        .WithName("GetIngestionMediaGroup")
        .WithSummary("Returns one pinned ingestion media group.")
        .Produces<IngestionMediaGroupDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.IngestionHistoryRead);

        group.MapGet("/media-groups/{groupId:guid}/children", async (
            Guid groupId,
            IIngestionPresentationReadService readService,
            int? offset,
            int? limit,
            CancellationToken ct) =>
        {
            var page = PagedRequest.From(offset, limit, 50, 250);
            return Results.Ok(await readService.GetChildrenAsync(groupId, page.Offset, page.Limit, ct));
        })
        .WithName("GetIngestionMediaGroupChildren")
        .WithSummary("Returns lazy, paged tracks, episodes, issues, or parts for an ingestion group.")
        .Produces<PagedResponse<IngestionMediaChildDto>>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.IngestionHistoryRead);

        group.MapPost("/assets/{assetId:guid}/reread-metadata", async (
            Guid assetId,
            IIngestionEngine engine,
            [Microsoft.AspNetCore.Mvc.FromServices] IVaultLibraryRepository vaultLibraries,
            CancellationToken ct) =>
        {
            // A Vault file answers exactly as a file that does not exist (Videos spec D17).
            var result = await vaultLibraries.IsInVaultAsync(assetId, ct)
                ? new FileMetadataRereadResult(assetId, "AssetMissing", false, false, MissingAssetMessage)
                : await engine.RereadAssetMetadataAsync(assetId, ct);
            var response = new FileMetadataRereadResponse
            {
                AssetId = result.AssetId,
                Status = result.Status,
                Refreshed = result.Refreshed,
                ContentHashChanged = result.ContentHashChanged,
                Message = result.Message,
            };
            return result.Status == "AssetMissing"
                ? ApiErrors.NotFound(result.Message)
                : Results.Ok(response);
        })
        .WithName("RereadAssetMetadata")
        .WithSummary("Re-read local tags and technical metadata without identity matching or file moves.")
        .Produces<FileMetadataRereadResponse>()
        .Produces(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.IngestionRetry)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.IngestionRetry);

        // ── GET /ingestion/watch-folder ─────────────────────────────────────────

        group.MapGet("/watch-folder", async (
            IOptions<IngestionOptions> opts,
            IVaultPathClassifier vaultPaths,
            int? offset,
            int? limit,
            CancellationToken ct) =>
        {
            var page = PagedRequest.From(offset, limit, defaultLimit: 100, maxLimit: 500);
            var watchDir = (await NonVaultDirectoriesAsync(opts.Value.EffectiveWatchDirectories, vaultPaths, ct)).FirstOrDefault();

            if (string.IsNullOrWhiteSpace(watchDir))
            {
                return Results.Ok(new WatchFolderPageResponse
                {
                    Offset = page.Offset,
                    Limit = page.Limit,
                });
            }

            if (!Directory.Exists(watchDir))
            {
                return Results.Ok(new WatchFolderPageResponse
                {
                    WatchDirectory = watchDir,
                    Offset = page.Offset,
                    Limit = page.Limit,
                });
            }

            var searchOption = opts.Value.IncludeSubdirectories
                ? SearchOption.AllDirectories
                : SearchOption.TopDirectoryOnly;

            var files = GetNewestWatchFiles(watchDir, searchOption, page.Offset + page.Limit + 1, ct);
            var response = PagedResponse<WatchFolderFileDto>.FromPage(
                files.Skip(page.Offset).ToList(),
                page);

            return Results.Ok(new WatchFolderPageResponse
            {
                WatchDirectory = watchDir,
                Files = response.Items,
                Offset = response.Offset,
                Limit = response.Limit,
                HasMore = response.HasMore,
                NextCursor = response.NextCursor,
            });
        })
        .WithName("ListWatchFolder")
        .WithSummary("List files currently sitting in the Watch Folder.")
        .Produces<WatchFolderPageResponse>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.IngestionStatusRead);

        // ── GET /ingestion/import-folder/waiting ────────────────────────────────

        group.MapGet("/import-folder/waiting", async (
            IImportFolderService importFolders,
            IImportFolderWaitingReader waitingReader,
            CancellationToken ct) =>
        {
            var waiting = await waitingReader.GetWaitingAsync(ct);
            return Results.Ok(new ImportFolderWaitingResponse
            {
                Configured = importFolders.GetImportPath() is not null,
                Waiting = waiting
                    .Select(entry => new ImportFolderWaitingDto
                    {
                        MediaType = entry.MediaType,
                        Folder = entry.Folder,
                        FileCount = entry.FileCount,
                        Reason = entry.Reason == ImportDestinationState.NoManagedFolder
                            ? "no_managed_folder"
                            : "folder_unavailable",
                        Message = entry.Message,
                    })
                    .ToList(),
            });
        })
        .WithName("GetImportFolderWaiting")
        .WithSummary(
            "Describes the files left untouched in the Import folder because their media type has no managed folder " +
            "(or its New media folder is unavailable). Empty when nothing is waiting.")
        .Produces<ImportFolderWaitingResponse>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.IngestionStatusRead);

        // ── POST /ingestion/rescan ──────────────────────────────────────────────

        group.MapPost("/rescan", async (
            RescanRequest? request,
            IIngestionEngine engine,
            IOptions<IngestionOptions> opts,
            IVaultPathClassifier vaultPaths,
            MediaEngine.Api.Services.LocalAssets.ViewSourceIndexingHostedService viewFolders,
            CancellationToken ct) =>
        {
            var includeSubdirectories = request?.IncludeSubdirectories ?? opts.Value.IncludeSubdirectories;
            var requestedRoot = request?.RootPath;

            // "Check folders for changes" also looks at the View folders again (personal and Shared), in the background.
            if (string.IsNullOrWhiteSpace(requestedRoot))
            {
                viewFolders.RequestReconcileAll();
            }

            // Also looks at the Import folder (even one set after startup) and files anything that was waiting in it.
            await engine.RefreshImportFolderAsync(ct);

            if (!string.IsNullOrWhiteSpace(requestedRoot))
            {
                // A Vault folder answers exactly as a folder that does not exist (Videos spec D17).
                if (!Directory.Exists(requestedRoot) || await vaultPaths.IsVaultPathAsync(requestedRoot, ct))
                {
                    return ApiErrors.BadRequest($"Watch directory does not exist: {requestedRoot}");
                }

                await engine.ScanDirectory(requestedRoot, includeSubdirectories, ct);

                return Results.Accepted(value: new RescanAcceptedResponse(
                    "Rescan triggered. Files will be processed shortly.",
                    1));
            }

            var allWatchDirs = opts.Value.EffectiveWatchDirectories;
            var watchDirs = await NonVaultDirectoriesAsync(allWatchDirs, vaultPaths, ct);
            if (watchDirs.Count == 0 && allWatchDirs.Count == 0)
            {
                return ApiErrors.BadRequest(
                    "No library source paths are configured.");
            }

            // Vault folders are scanned too, but they are neither counted nor named in the answer.
            var scanTargets = allWatchDirs
                .Where(Directory.Exists)
                .Select(watchDir => new IngestionScanTarget(watchDir, includeSubdirectories))
                .ToList();
            var reportedTargets = watchDirs.Count(Directory.Exists);

            if (scanTargets.Count == 0)
            {
                return ApiErrors.BadRequest("No configured watch directories exist on disk.");
            }

            await engine.ScanDirectories(scanTargets, ct);

            return Results.Accepted(value: new RescanAcceptedResponse(
                "Rescan triggered. Files will be processed shortly.",
                reportedTargets));
        })
        .WithName("TriggerRescan")
        .WithSummary(
            "Re-scan the Watch Folder for new or unprocessed files. " +
            "Files are fed into the ingestion pipeline for processing.")
        .Produces<RescanAcceptedResponse>(StatusCodes.Status202Accepted)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.IngestionRun);

        // ── POST /ingestion/reconcile ─────────────────────────────────────────

        group.MapPost("/reconcile", async (
            LibraryReconciliationService reconciler,
            CancellationToken ct) =>
        {
            var result = await reconciler.ReconcileAsync(ct);
            return Results.Ok(new ReconciliationResultResponse
            {
                TotalScanned = result.TotalScanned,
                MissingCount = result.MissingCount,
                ElapsedMs = result.ElapsedMs,
                DuplicateReadWorksMerged = result.DuplicateReadWorksMerged,
                AudiobookAuthorsAligned = result.AudiobookAuthorsAligned,
            });
        })
        .WithName("TriggerReconciliation")
        .WithSummary(
            "Scan all Normal-status assets and clean up any whose files " +
            "are missing from disk.")
        .Produces<ReconciliationResultResponse>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.IngestionRun);

        return app;
    }

    private static List<WatchFolderFileDto> GetNewestWatchFiles(
        string watchDir,
        SearchOption searchOption,
        int limit,
        CancellationToken ct)
    {
        var bounded = new List<WatchFolderFileDto>(Math.Max(1, limit));
        foreach (var fullPath in Directory.EnumerateFiles(watchDir, "*", searchOption))
        {
            ct.ThrowIfCancellationRequested();

            var info = new FileInfo(fullPath);
            bounded.Add(new WatchFolderFileDto
            {
                FileName = info.Name,
                RelativePath = Path.GetRelativePath(watchDir, fullPath),
                FileSizeBytes = info.Length,
                LastModified = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero),
            });

            if (bounded.Count <= limit)
            {
                continue;
            }

            bounded.Sort(static (left, right) => right.LastModified.CompareTo(left.LastModified));
            bounded.RemoveRange(limit, bounded.Count - limit);
        }

        bounded.Sort(static (left, right) => right.LastModified.CompareTo(left.LastModified));
        return bounded;
    }
}
