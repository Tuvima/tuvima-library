using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Collections;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Collections;
using MediaEngine.Domain.Authorization;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// The collection group reads (one collection's detail, an artist's detail, the by-show / by-artist / by-album views and the content
/// groups) of <see cref="CollectionEndpoints.MapCollectionEndpoints"/>; each reads the request and asks one service.
/// </summary>
public static class CollectionGroupEndpoints
{
    public static RouteGroupBuilder MapCollectionGroupEndpoints(this RouteGroupBuilder group)
    {
        // ── Group Detail ─────────────────────────────────────────────────────────

        // GET /collections/{collectionId}/group-detail — collection header + child works for sub-page rendering.
        group.MapGet("/{collectionId:guid}/group-detail", async (
            Guid collectionId,
            CollectionGroupDetailService groupDetail,
            CancellationToken ct) =>
        {
            return (await groupDetail.GetGroupDetailAsync(collectionId, ct)).ToResult();
        })
        .WithName("GetCollectionGroupDetail")
        .WithSummary("Returns collection header metadata and child works sorted by sequence for sub-page rendering. TV works are grouped by season.")
        .Produces<CollectionGroupDetailDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.LibraryRead)
            .RequireCatalogueEntityAccess(ApplicationPermissionIds.LibraryRead, "Collection", "collectionId");


        // GET /collections/artist-detail-by-name?artistName=X — Artist drill-down for system-view mode.
        // Queries works directly from canonical_values, grouped by album, returning the same CollectionGroupDetailDto shape.
        group.MapGet("/artist-detail-by-name", async (
            [Microsoft.AspNetCore.Mvc.FromQuery(Name = "artistName")] string? artistName,
            CollectionGroupDetailService groupDetail,
            CancellationToken ct) =>
        {
            return (await groupDetail.GetArtistDetailByNameAsync(artistName, ct)).ToResult();
        })
        .WithName("GetArtistDetailByName")
        .WithSummary("Returns artist drill-down detail by artist name, querying directly from canonical values. Used when system-view collections are active and ContentGroup collections are unavailable.")
        .Produces<CollectionGroupDetailDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireClientScope(ClientApiScopes.LibraryRead);

        // GET /collections/system-view-detail?groupField=album&groupValue=The%20Record&mediaType=Music
        // Generic grouped detail endpoint for non-routed system views such as music albums/artists.
        // TV shows use /details/tvshow/{id} and the unified detail composer instead of this endpoint.
        group.MapGet("/system-view-detail", async (
            [Microsoft.AspNetCore.Mvc.FromQuery(Name = "groupField")] string? groupField,
            [Microsoft.AspNetCore.Mvc.FromQuery(Name = "groupValue")] string? groupValue,
            [Microsoft.AspNetCore.Mvc.FromQuery(Name = "mediaType")] string? mediaType,
            [Microsoft.AspNetCore.Mvc.FromQuery(Name = "artistName")] string? artistName,
            CollectionSystemViewService systemViews,
            CancellationToken ct) =>
        {
            return (await systemViews.GetSystemViewDetailAsync(groupField, groupValue, mediaType, artistName, ct)).ToResult();
        })
        .WithName("GetSystemViewGroupDetail")
        .WithSummary("Generic system-view drill-down. Returns works grouped by a secondary field for any group field (show_name, series, album, artist).")
        .Produces<CollectionGroupDetailDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireClientScope(ClientApiScopes.LibraryRead);

        group.MapGet("/content-groups", async (
            Guid? libraryId,
            bool? unmatched,
            string? folder,
            CollectionContentGroupService contentGroups,
            CancellationToken ct) =>
        {
            return Results.Ok(await contentGroups.GetContentGroupsAsync(libraryId, unmatched, folder, ct));
        })
        .WithName("GetContentGroups")
        .WithSummary("Returns structural collections that contain works (albums, TV series, book series, movie series), grouped by primary media type.")
        .Produces<List<ContentGroupDto>>(StatusCodes.Status200OK)
        .RequireClientScope(ClientApiScopes.LibraryRead);


        // GET /collections/system-views?mediaType=&groupField= — System view collections resolved as content groups.
        // Used by library container views (By Show, By Artist, By Album) that are driven by System collections
        // rather than ContentGroup collections.
        group.MapGet("/system-views", async (
            string? mediaType,
            string? groupField,
            Guid? libraryId,
            bool? unmatched,
            string? folder,
            CollectionSystemViewService systemViews,
            CancellationToken ct) =>
        {
            return Results.Ok(await systemViews.GetSystemViewGroupsAsync(mediaType, groupField, libraryId, unmatched, folder, ct));
        })
        .WithName("GetSystemViewGroups")
        .WithSummary("Resolves built-in browse views (By Show, By Artist, By Album) as dynamic content groups for the library container views.")
        .Produces<List<ContentGroupDto>>(StatusCodes.Status200OK)
        .RequireClientScope(ClientApiScopes.LibraryRead);

        return group;
    }
}
