using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Collections;
using MediaEngine.Application.ReadServices;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Collections;
using MediaEngine.Contracts.Paging;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// The collection catalogue reads (the managed list, the hub catalogue, one summary, one collection's items and the media lookup) of
/// <see cref="CollectionEndpoints.MapCollectionEndpoints"/>; each reads the request and asks one service.
/// </summary>
public static class CollectionCatalogEndpoints
{
    public static RouteGroupBuilder MapCollectionCatalogEndpoints(this RouteGroupBuilder group)
    {

        // ── Managed Collection endpoints (managed collections surface) ──────────────────────────────

        // GET /collections/managed — all non-Universe collections for the managed collections surface.
        group.MapGet("/managed", async (
            Guid? profileId,
            IProfileRepository profileRepo,
            HttpContext httpContext,
            CollectionCatalogService catalog,
            CancellationToken ct) =>
        {
            var caller = await CollectionCaller.ResolveAsync(httpContext, profileId, profileRepo, ct);
            return Results.Ok(await catalog.GetManagedAsync(caller, ct));
        })
        .WithName("GetManagedCollections")
        .WithSummary("List authored collections accessible to the active profile.")
        .Produces<List<ManagedCollectionDto>>(StatusCodes.Status200OK)
        .RequireClientScope(ClientApiScopes.LibraryRead);

        group.MapPut("/{id:guid}/presentation", async Task<IResult> (
            Guid id, CollectionPresentationChange change, HttpContext http, IRequestAuthorityResolver resolver,
            IProfileRepository profiles, CollectionCatalogService catalog, [Microsoft.AspNetCore.Mvc.FromServices] MediaEngine.Storage.CollectionPresentationRepository store, CancellationToken ct) =>
        {
            var actor = await resolver.ResolveAsync(http, ct);
            if (!actor.IsEffectiveAdministrator || actor.ActiveProfileId is not { } viewer)
            {
                return Results.Forbid();
            }

            var profile = await profiles.GetByIdAsync(viewer, ct);
            if (profile is not { IsServerAdministrator: true })
            {
                return Results.Forbid();
            }

            var entry = (await catalog.GetCatalogAsync(profile, ct, includeHidden: true)).FirstOrDefault(c => c.Id == id);
            if (entry is null || !CanManage(entry))
            {
                return ApiErrors.NotFound("Collection unavailable.");
            }

            var name = change.DisplayName?.Trim();
            if (change.Operation is "rename" or "reset" && !IsAutomatic(entry))
            {
                return ApiErrors.BadRequest("Invalid collection presentation change.");
            }

            if (change.Operation == "rename" && (string.IsNullOrEmpty(name) || name.Length > 200 || name.Any(char.IsControl)))
            {
                return ApiErrors.BadRequest("Invalid collection presentation change.");
            }

            if (change.Operation is not ("rename" or "reset" or "hide" or "restore"))
            {
                return ApiErrors.BadRequest("Invalid collection presentation change.");
            }

            bool? hidden = change.Operation switch { "hide" => true, "restore" => false, _ => null };
            await store.SetAsync(entry.PresentationKey, change.Operation == "rename" ? name : null, hidden, ct);
            MediaEngine.Application.Collections.CollectionLanePolicy.MarkChanged();
            http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("CollectionPresentation")
                .LogInformation("Profile {ProfileId} applied {Operation} to collection {CollectionId}", viewer, change.Operation, id);
            return Results.NoContent();
        }).WithName("SetCollectionPresentation").Produces(StatusCodes.Status204NoContent).RequireAdministratorOrApplication(ApplicationPermissionIds.CollectionsWrite)
          .RequireCatalogueEntityAccess(ApplicationPermissionIds.CollectionsWrite, "Collection", "id");

        group.MapGet("/home/exclusions", async Task<IResult> (HttpContext http,
            [Microsoft.AspNetCore.Mvc.FromServices] MediaEngine.Storage.CollectionPresentationRepository store, CancellationToken ct) =>
        {
            if (await CollectionEndpoints.ResolveViewerProfileIdAsync(http, ct) is not { } profile)
            {
                return Results.Unauthorized();
            }

            return Results.Ok(await store.HomeExclusionsAsync(profile, ct));
        }).WithName("GetPersonalHomeExclusions").Produces<HashSet<Guid>>().RequireClientScope(ClientApiScopes.ProgressRead);

        group.MapPut("/home/{id:guid}", async Task<IResult> (Guid id, bool remove, HttpContext http,
            [Microsoft.AspNetCore.Mvc.FromServices] MediaEngine.Storage.CollectionPresentationRepository store, CancellationToken ct) =>
        {
            if (await CollectionEndpoints.ResolveViewerProfileIdAsync(http, ct) is not { } profile)
            {
                return Results.Unauthorized();
            }

            if (id == Guid.Empty)
            {
                return ApiErrors.BadRequest("Invalid collection presentation change.");
            }

            await store.SetHomeAsync(profile, id, remove, ct);
            return Results.NoContent();
        }).WithName("SetPersonalHomeExclusion").Produces(StatusCodes.Status204NoContent).RequireClientScope(ClientApiScopes.ProgressWrite);

        static bool IsAutomatic(CollectionManagementCatalogDto item) => !item.IsSystem && item.CollectionType is "Series" or "ContentGroup" or "Universe";
        static bool CanManage(CollectionManagementCatalogDto item) => IsAutomatic(item) || !item.IsSystem && item.CollectionType is "Custom" or "Set";

        // GET /collections/catalog — classified collection catalog for the Collections hub.
        group.MapGet("/catalog", async (
            Guid? profileId,
            IProfileRepository profileRepo,
            HttpContext httpContext,
            CollectionCatalogService catalog,
            CancellationToken ct) =>
        {
            var activeProfile = await CollectionEndpoints.ResolveActiveProfileAsync(profileId, profileRepo, httpContext, ct);
            var authority = await httpContext.RequestServices.GetRequiredService<IRequestAuthorityResolver>().ResolveAsync(httpContext, ct);
            var includeHidden = httpContext.Request.Query["includeHidden"] == "true";
            var items = await catalog.GetCatalogAsync(activeProfile, ct, includeHidden);
            foreach (var item in items)
            {
                item.CanManageVisibility = authority.IsEffectiveAdministrator && activeProfile is { IsServerAdministrator: true } && authority.ActiveProfileId == activeProfile.Id && CanManage(item);
            }

            return Results.Ok(items);
        })
        .WithName("GetCollectionCatalog")
        .WithSummary("Returns all collections visible to the active profile with server-side family and lane classification for the Collections hub.")
        .Produces<List<CollectionManagementCatalogDto>>(StatusCodes.Status200OK)
        .RequireClientScope(ClientApiScopes.LibraryRead);

        // GET /collections/{id}/items?limit=20 — curated item preview.
        group.MapGet("/media-lookup", async (
            string? q,
            string? mediaTypes,
            Guid? collectionId,
            int? offset,
            int? limit,
            Guid? profileId,
            IProfileRepository profileRepo,
            HttpContext httpContext,
            CollectionCatalogService catalog,
            CancellationToken ct) =>
        {
            var page = PagedRequest.From(offset, limit, defaultLimit: 24);
            var activeProfile = await CollectionEndpoints.ResolveActiveProfileAsync(profileId, profileRepo, httpContext, ct);
            return (await catalog.LookupMediaAsync(q, mediaTypes, collectionId, page, activeProfile, ct)).ToResult();
        })
        .WithName("LookupCollectionMedia")
        .WithSummary("Searches local owned media for curated collection membership.")
        .Produces<List<CollectionMediaLookupDto>>(StatusCodes.Status200OK)
        .RequireClientScope(ClientApiScopes.LibraryRead);

        group.MapGet("/{id:guid}/summary", async (
            Guid id,
            Guid? profileId,
            IProfileRepository profileRepo,
            HttpContext httpContext,
            CollectionCatalogService catalog,
            CancellationToken ct) =>
        {
            var activeProfile = await CollectionEndpoints.ResolveActiveProfileAsync(profileId, profileRepo, httpContext, ct);
            return (await catalog.GetSummaryAsync(id, activeProfile, ct)).ToResult();
        })
        .WithName("GetCollectionSummary")
        .WithSummary("Returns the Collections hub summary for one visible collection.")
        .Produces<CollectionManagementCatalogDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.LibraryRead)
            .RequireCatalogueEntityAccess(ApplicationPermissionIds.LibraryRead, "Collection", "id");

        group.MapGet("/{id:guid}/items", async (
            Guid id,
            int? limit,
            IProfileRepository profileRepo,
            HttpContext httpContext,
            Guid? profileId,
            CollectionCatalogService catalog,
            CancellationToken ct) =>
        {
            // A playlist page asks for the whole list (a long playlist is thousands of songs), so this read may go up to the most one list holds.
            var page = PagedRequest.From(null, limit, defaultLimit: 20, maxLimit: CollectionCatalogReadService.MaxPagedItems);
            var activeProfile = await CollectionEndpoints.ResolveActiveProfileAsync(profileId, profileRepo, httpContext, ct);
            return (await catalog.GetItemsAsync(id, page, activeProfile, ct)).ToResult();
        })
        .WithName("GetCollectionItems")
        .WithSummary("Returns curated items for a collection with resolved work metadata.")
        .Produces<List<CollectionItemDto>>(StatusCodes.Status200OK)
        .RequireClientScope(ClientApiScopes.LibraryRead)
            .RequireCatalogueEntityAccess(ApplicationPermissionIds.LibraryRead, "Collection", "id");

        return group;
    }
}
