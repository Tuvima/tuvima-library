using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Application.Reading;
using MediaEngine.Contracts.Reading;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Api.Endpoints;

/// <summary>Interactive Library sessions only. Every read, edit and export rechecks source visibility.</summary>
internal static class NotebookEndpoints
{
    public static void MapNotebookEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/notebook")
            .WithTags("Notebook").RequireAuthorization(AuthPolicies.DashboardInteractive)
            .AddEndpointFilter(new PlayerResourceFailureFilter());

        group.MapGet("", async (HttpContext http, PlayerCatalogueScope scope, IViewerAccessService viewer,
            NotebookService notebook, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(await ReadAsync(scope, viewer, notebook, ct));
        }).Produces<NotebookView>();

        group.MapPost("/{assetId:guid}", async (Guid assetId, NotebookBatch body, PlayerCatalogueScope scope,
            IViewerAccessService viewer, NotebookService notebook, CancellationToken ct) =>
        {
            var profile = await scope.RequireProfileAsync(null, ct);
            if (!(await viewer.GetCatalogueAsync(ct)).CanSeeAsset(assetId))
            {
                return ApiErrors.NotFound("Title unavailable.");
            }
            var write = await notebook.AddAsync(profile, assetId, body, ct);
            return write.Status switch
            {
                NotebookWriteStatus.Invalid => ApiErrors.BadRequest("Check the source references, positions and notes."),
                NotebookWriteStatus.Conflict => ApiErrors.Conflict("The file changed. Review the selected edition."),
                _ => Results.Ok(new NotebookResult(write.Count))
            };
        }).Produces<NotebookResult>().RequireCatalogueAssetAccess(ApplicationPermissionIds.ProgressWrite);

        group.MapPut("/{assetId:guid}/{id:guid}", async (Guid assetId, Guid id, NotebookChange body,
            PlayerCatalogueScope scope, IViewerAccessService viewer, NotebookService notebook, CancellationToken ct) =>
        {
            var profile = await scope.RequireProfileAsync(null, ct);
            var allowed = await viewer.GetCatalogueAsync(ct);
            if (!allowed.CanSeeAsset(assetId) ||
                body.Details?.Correction is { } target && !allowed.CanSeeAsset(target.AssetId))
            {
                return ApiErrors.NotFound("Title unavailable.");
            }
            var status = await notebook.EditAsync(profile, assetId, id, body, ct);
            return status switch
            {
                NotebookWriteStatus.Invalid => ApiErrors.BadRequest("Check the position, tags and note."),
                NotebookWriteStatus.Conflict => ApiErrors.Conflict("The entry or edition changed. Review it again."),
                _ => Results.Ok(new NotebookResult(1))
            };
        }).Produces<NotebookResult>().RequireCatalogueAssetAccess(ApplicationPermissionIds.ProgressWrite);

        group.MapPost("/{assetId:guid}/{id:guid}/decision", async (Guid assetId, Guid id, NotebookDecision body,
            PlayerCatalogueScope scope, IViewerAccessService viewer, NotebookService notebook, CancellationToken ct) =>
        {
            var profile = await scope.RequireProfileAsync(null, ct);
            if (!(await viewer.GetCatalogueAsync(ct)).CanSeeAsset(assetId))
            {
                return ApiErrors.NotFound("Title unavailable.");
            }
            if (!await notebook.DecideAsync(profile, assetId, id, body, ct))
            {
                return ApiErrors.Conflict("The entry or review changed. Reopen Notebook.");
            }
            return Results.Ok(new NotebookResult(1));
        }).Produces<NotebookResult>().RequireCatalogueAssetAccess(ApplicationPermissionIds.ProgressWrite);

        group.MapPost("/export", async (HttpContext http, NotebookExport body, PlayerCatalogueScope scope,
            IViewerAccessService viewer, NotebookService notebook, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            if (body.Format is not ("md" or "csv" or "json") || body.Ids is { Length: 0 })
            {
                return ApiErrors.BadRequest("Choose entries and an export format.");
            }
            var view = await ReadAsync(scope, viewer, notebook, ct);
            return Results.Ok(NotebookFile.Create(view, body));
        }).Produces<NotebookDownload>();

        group.MapGet("/{assetId:guid}/{id:guid}/equivalent/{target:guid}", async (Guid assetId, Guid id, Guid target,
            HttpContext http, PlayerCatalogueScope scope, IViewerAccessService viewer, NotebookService notebook,
            IMediaAssetRepository assets, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            var view = await ReadAsync(scope, viewer, notebook, ct);
            var item = view.Items.FirstOrDefault(row => row.AssetId == assetId && row.Id == id);
            var edition = view.Editions.FirstOrDefault(row => row.AssetId == target);
            if (item is null || edition is null ||
                await NotebookEquivalent.CheckAsync(assets, item, edition, ct) is not { } placement)
            {
                return ApiErrors.NotFound("No verified equivalent is available.");
            }
            return Results.Ok(placement);
        }).Produces<NotebookMatch>().RequireCatalogueAssetAccess(ApplicationPermissionIds.ProgressRead);
    }

    internal static async Task<NotebookView> ReadAsync(PlayerCatalogueScope scope, IViewerAccessService viewer,
        NotebookService notebook, CancellationToken ct)
    {
        var profile = await scope.RequireProfileAsync(null, ct);
        var allowed = await viewer.GetCatalogueAsync(ct);
        var works = (await viewer.GetVisibleWorksAsync(ct)).GroupBy(row => row.WorkId)
            .ToDictionary(group => group.Key, group => group.First());
        var files = (await scope.AssetsAsync(ct))
            .Where(row => allowed.CanSeeAsset(row.AssetId) && works.ContainsKey(row.WorkId))
            .Select(row =>
            {
                var work = works[row.WorkId];
                var terms = new[] { work.Author, work.Artist, work.Director, work.Narrator, work.Genre, work.CollectionTitle };
                return new NotebookSource(row.AssetId, row.WorkId, work.Title, row.MediaType, terms.OfType<string>().ToArray());
            }).ToArray();
        return await notebook.ReadAsync(profile, files, ct);
    }
}
