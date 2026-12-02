using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.EditSession;
using MediaEngine.Api.Services.ItemCanonical;
using MediaEngine.Api.Services.ReadServices;
using MediaEngine.Contracts.Items;
using MediaEngine.Contracts.Matching;
using MediaEngine.Contracts.Paging;
using MediaEngine.Domain.Authorization;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Api.Services.Matching;

namespace MediaEngine.Api.Endpoints;

public static partial class ItemCanonicalEndpoints
{
    // The order, rename, series and identify actions of a video; the work is in ItemVideoOrderService and ItemVideoSeriesService.
    private static void MapItemVideoEndpoints(RouteGroupBuilder group)
    {
        group.MapGet("/{entityId:guid}/video-order", async (
            Guid entityId,
            ItemVideoOrderService videoOrder,
            CancellationToken ct) =>
            Results.Ok(await videoOrder.GetAsync(entityId, ct)))
        .WithName("GetVideoOrder")
        .WithSummary("The videos of a series (or each section of it) in their shown order.")
        .Produces<VideoOrderResponse>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataWrite);

        // The order is Tuvima's own: it is saved as the videos' positions and never renames a file.
        group.MapPut("/{entityId:guid}/video-order", async (
            Guid entityId,
            VideoOrderRequest request,
            ItemVideoOrderService videoOrder,
            CancellationToken ct) =>
            (await videoOrder.SaveAsync(entityId, request, ct)).ToNoContentResult())
        .WithName("SaveVideoOrder")
        .WithSummary("Put the videos of a series in a new order. Files are never renamed.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataWrite);

        // Renaming is optional and never part of saving an order. It reuses the organise job's file mover and its folder rules:
        // only Managed folders are touched, and a group with one video in an as-is or read-only folder is refused whole.
        group.MapPost("/{entityId:guid}/video-rename", async (
            Guid entityId,
            VideoRenameRequest request,
            ItemVideoOrderService videoOrder,
            CancellationToken ct) =>
            (await videoOrder.RenameAsync(entityId, request, ct)).ToResult())
        .WithName("RenameVideoFilesToOrder")
        .WithSummary("Rename the files of a series to match its order. Managed folders only; refused for read-only folders.")
        .Produces<VideoRenameResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataWrite);

        group.MapGet("/{entityId:guid}/video-series", async (
            Guid entityId,
            HttpContext httpContext,
            CatalogueResourceAuthorizationService resources,
            ItemVideoSeriesService videoSeries,
            CancellationToken ct) =>
            Results.Ok(await videoSeries.GetStateAsync(entityId, MayChangeSeries(httpContext, resources), ct)))
        .WithName("GetVideoSeries")
        .WithSummary("Whether a video stands alone or belongs to a series, and the series it could join.")
        .Produces<VideoSeriesStateResponse>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataWrite);

        // Joining or leaving a series changes how Library shows the video. Nothing on disk moves, and the choice is saved as
        // locked claims (in the same transaction as the move) so a re-scan does not undo it.
        group.MapPut("/{entityId:guid}/video-series", async (
            Guid entityId,
            VideoSeriesPromoteRequest request,
            HttpContext httpContext,
            CatalogueResourceAuthorizationService resources,
            ItemVideoSeriesService videoSeries,
            CancellationToken ct) =>
            (await videoSeries.PromoteAsync(entityId, request, MayChangeSeries(httpContext, resources), ct)).ToNoContentResult())
        .WithName("PromoteVideoToSeries")
        .WithSummary("Put a standalone video in a series, or start a new series for it. Files are never moved.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataWrite);

        group.MapPost("/{entityId:guid}/video-series/remove", async (
            Guid entityId,
            ItemVideoSeriesService videoSeries,
            CancellationToken ct) =>
            (await videoSeries.RemoveAsync(entityId, ct)).ToNoContentResult())
        .WithName("RemoveVideoFromSeries")
        .WithSummary("Take a video out of its series so it stands alone. Files are never moved.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataWrite);

        group.MapGet("/{entityId:guid}/video-identify", async (
            Guid entityId,
            ItemVideoSeriesService videoSeries,
            CancellationToken ct) =>
            Results.Ok(await videoSeries.GetIdentifyStateAsync(entityId, ct)))
        .WithName("GetVideoIdentifyState")
        .WithSummary("Whether a video has been matched online yet, and whether its library allows the lookup.")
        .Produces<VideoIdentifyStateResponse>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataWrite);

        // Identify for a normal video: look it up on YouTube from a pasted link. Only the video ID is sent, only when the
        // video's library has the lookup switched on, and the person's choice is saved as locked claims.
        group.MapPost("/{entityId:guid}/video-identify", async (
            Guid entityId,
            VideoIdentifyRequest request,
            IVideoIdentifyWriter writer,
            CancellationToken ct) =>
        {
            var outcome = await writer.ApplyAsync(entityId, request.Link, ct);
            return outcome.Status switch
            {
                VideoIdentifyStatus.Ok => Results.Ok(new VideoIdentifyResponse { Title = outcome.Info!.Title! }),
                VideoIdentifyStatus.NotAVideo or VideoIdentifyStatus.NotFound => ApiErrors.NotFound(outcome.Message!),
                VideoIdentifyStatus.BadLink => ApiErrors.BadRequest(outcome.Message!),
                _ => ApiErrors.Conflict(outcome.Message!),
            };
        })
        .WithName("IdentifyVideoFromLink")
        .WithSummary("Look a video up on YouTube from a pasted link or ID and save the match. Only the ID leaves the machine.")
        .Produces<VideoIdentifyResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataWrite);
    }

    // Whether the caller may change a series, asked only when the service needs the answer (the request's own rights check).
    private static ItemSeriesChangeCheck MayChangeSeries(HttpContext httpContext, CatalogueResourceAuthorizationService resources) =>
        async (seriesId, ct) => await resources.EvaluateAnyEntityAsync(
            httpContext, seriesId, ApplicationPermissionIds.MetadataWrite, ct) == CatalogueResourceAccess.Allowed;
}
