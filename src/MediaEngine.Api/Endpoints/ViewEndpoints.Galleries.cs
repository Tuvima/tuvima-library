using MediaEngine.Api.Http;
using MediaEngine.Api.Services.View;
using MediaEngine.Application.View;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Contracts.Paging;
using Microsoft.AspNetCore.Mvc;
using static MediaEngine.Api.Http.ViewOutcomeResults;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// The Gallery routes: a person's own Galleries, the items in them and who they are shared with. The item routes leave documents out for a
/// profile that may not use Documents (the page, the add, the remove and the reorder alike), so a Gallery never tells that profile a
/// document is in it; that narrowing is done by the Gallery service.
/// </summary>
public static partial class ViewEndpoints
{
    private static void MapGalleries(RouteGroupBuilder group)
    {
        group.MapGet("/galleries", async (ViewGalleryService galleries, CancellationToken ct) =>
            (await galleries.ListAsync(ct)).ToResult())
            .WithName("GetViewGalleries").Produces<ViewGalleryListResponse>();

        group.MapPost("/galleries/preview", async (ViewGalleryPreviewRequest request, ViewGalleryService galleries, CancellationToken ct) =>
            (await galleries.PreviewAsync(request, ct)).ToResult())
            .WithName("PreviewViewGallery").Produces<ViewGalleryPreviewDto>();

        group.MapPost("/galleries/order", async (ViewGalleryOrderRequest request, ViewGalleryService galleries, CancellationToken ct) =>
            (await galleries.ReorderAsync(request, ct)).ToResult())
            .WithName("ReorderViewGalleries").Produces<ViewGalleryOrderDto>().Produces(StatusCodes.Status409Conflict);

        group.MapPost("/galleries", async (ViewGalleryRequest request, ViewGalleryService galleries, CancellationToken ct) =>
            (await galleries.CreateAsync(request, ct)).ToResult())
            .WithName("CreateViewGallery").Produces<ViewGalleryDto>(StatusCodes.Status201Created);

        group.MapGet("/galleries/{id:guid}", async (Guid id, ViewGalleryService galleries, CancellationToken ct) =>
            (await galleries.GetAsync(id, ct)).ToResult())
            .WithName("GetViewGallery").Produces<ViewGalleryDto>();

        group.MapPut("/galleries/{id:guid}", async (Guid id, ViewGalleryRequest request, ViewGalleryService galleries, CancellationToken ct) =>
            (await galleries.UpdateAsync(id, request, ct)).ToResult())
            .WithName("UpdateViewGallery").Produces<ViewGalleryDto>();

        group.MapDelete("/galleries/{id:guid}", async (Guid id, ViewGalleryService galleries, CancellationToken ct) =>
            (await galleries.DeleteAsync(id, ct)).ToNoContentResult())
            .WithName("DeleteViewGallery")
            .Produces<Microsoft.AspNetCore.Http.HttpResults.NoContent>(StatusCodes.Status204NoContent);

        group.MapGet("/galleries/{id:guid}/items", async (Guid id,
            int? afterPosition, Guid? afterItemId, int? limit, ViewGalleryService galleries, CancellationToken ct) =>
            (await galleries.GetItemsAsync(id, afterPosition, afterItemId, PagedRequest.From(0, limit, 100, 500).Limit, ct)).ToResult())
            .WithName("GetViewGalleryItems").Produces<ViewGalleryItemPageDto>();

        group.MapPost("/galleries/{id:guid}/items", async (Guid id, ViewGalleryItemsRequest request,
            ViewGalleryService galleries, CancellationToken ct) =>
            (await galleries.AddItemsAsync(id, request, ct)).ToResult())
            .WithName("AddViewGalleryItems").Produces<AddViewGalleryItemsResponseDto>();

        group.MapDelete("/galleries/{id:guid}/items", async (Guid id, [FromBody] ViewGalleryItemsRequest request,
            ViewGalleryService galleries, CancellationToken ct) =>
            (await galleries.RemoveItemsAsync(id, request, ct)).ToResult())
            .WithName("RemoveViewGalleryItems").Produces<ViewItemsRemovedResponse>();

        group.MapGet("/galleries/{id:guid}/shares", async (Guid id, ViewGalleryService galleries, CancellationToken ct) =>
            (await galleries.GetSharesAsync(id, ct)).ToResult())
            .WithName("GetViewGalleryShares").Produces<IReadOnlyList<ViewGalleryShareDto>>();

        group.MapPut("/galleries/{id:guid}/shares", async (Guid id, ViewGallerySharesRequest request,
            ViewGalleryService galleries, CancellationToken ct) =>
            (await galleries.UpdateSharesAsync(id, request, ct)).ToNoContentResult())
            .WithName("UpdateViewGalleryShares")
            .Produces<Microsoft.AspNetCore.Http.HttpResults.NoContent>(StatusCodes.Status204NoContent);
    }
}
