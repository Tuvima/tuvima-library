using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Collections;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Collections;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// The custom artwork routes of a collection (read, upload and clear one slot) of
/// <see cref="CollectionEndpoints.MapCollectionEndpoints"/>; each reads the request and asks one service.
/// </summary>
public static class CollectionArtworkEndpoints
{
    public static RouteGroupBuilder MapCollectionArtworkEndpoints(this RouteGroupBuilder group)
    {
        // Collection artwork slots mirror the shared editor: poster, background, and transparent logo.
        group.MapGet("/{id:guid}/artwork/{slot}", async (
            Guid id,
            string slot,
            IProfileRepository profileRepo,
            HttpContext httpContext,
            Guid? profileId,
            CollectionArtworkService artwork,
            CancellationToken ct) =>
        {
            var activeProfile = await CollectionEndpoints.ResolveActiveProfileAsync(profileId, profileRepo, httpContext, ct);
            return (await artwork.ReadAsync(id, slot, activeProfile, ct)).ToFileResult();
        })
        .WithName("GetCollectionArtwork")
        .WithSummary("Serves one custom collection artwork slot.")
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.LibraryRead)
            .RequireCatalogueEntityAccess(ApplicationPermissionIds.LibraryRead, "Collection", "id");

        group.MapPost("/{id:guid}/artwork/{slot}", async (
            Guid id,
            string slot,
            HttpRequest request,
            IProfileRepository profileRepo,
            HttpContext httpContext,
            Guid? profileId,
            CollectionArtworkService artwork,
            CancellationToken ct) =>
        {
            var caller = await CollectionCaller.ResolveAsync(httpContext, profileId, profileRepo, ct);
            return (await artwork.UploadAsync(id, slot, caller, request.ToCollectionUploadSource(), ct)).ToResult();
        })
        .WithName("UploadCollectionArtwork")
        .WithSummary("Uploads one explicit artwork slot for a managed or structural collection.")
        .Produces<CollectionArtworkUploadResponse>(StatusCodes.Status200OK)
        .DisableAntiforgery()
        .RequireAdministratorOrAdultProfile(ApplicationPermissionIds.CollectionsWrite)
        .RequireCatalogueEntityAccess(ApplicationPermissionIds.CollectionsWrite, "Collection", "id");

        group.MapDelete("/{id:guid}/artwork/{slot}", async (
            Guid id,
            string slot,
            IProfileRepository profileRepo,
            HttpContext httpContext,
            Guid? profileId,
            CollectionArtworkService artwork,
            CancellationToken ct) =>
        {
            var caller = await CollectionCaller.ResolveAsync(httpContext, profileId, profileRepo, ct);
            return (await artwork.DeleteAsync(id, slot, caller, ct)).ToEmptyResult();
        })
        .WithName("DeleteCollectionArtwork")
        .WithSummary("Clears one explicit collection artwork slot and restores any derived fallback.")
        .Produces(StatusCodes.Status200OK)
        .RequireAdministratorOrAdultProfile(ApplicationPermissionIds.CollectionsWrite)
        .RequireCatalogueEntityAccess(ApplicationPermissionIds.CollectionsWrite, "Collection", "id");

        return group;
    }
}
