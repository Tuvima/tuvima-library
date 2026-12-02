using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Collections;
using MediaEngine.Application.Collections;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Collections;
using MediaEngine.Contracts.Paging;
using MediaEngine.Contracts.Search;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using CollectionCreateRequest = MediaEngine.Contracts.Collections.CollectionCreateRequest;
using CollectionDto = MediaEngine.Contracts.Collections.CollectionDto;
using CollectionItemAddRequest = MediaEngine.Contracts.Collections.CollectionItemAddRequest;
using CollectionPreviewRequest = MediaEngine.Contracts.Collections.CollectionPreviewRequest;
using CollectionPreviewResponse = MediaEngine.Contracts.Collections.CollectionPreviewResponse;
using CollectionUpdateRequest = MediaEngine.Contracts.Collections.CollectionUpdateRequest;
using ParentCollectionDto = MediaEngine.Contracts.Collections.ParentCollectionDto;
using PlacementRequest = MediaEngine.Contracts.Collections.CollectionPlacementRequest;
using RelatedCollectionsResponse = MediaEngine.Contracts.Collections.RelatedCollectionsResponse;

namespace MediaEngine.Api.Endpoints;

public static class CollectionEndpoints
{
    public static IEndpointRouteBuilder MapCollectionEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/collections")
                       .WithTags("Collections");

        group.MapCollectionPersonalMediaEndpoints();
        group.MapCollectionListEndpoints();
        group.MapCollectionPlaylistEndpoints();

        group.MapPut("/{id:guid}/display-overrides", async (
            Guid id,
            MediaEngine.Contracts.Items.ItemDisplayOverridesRequest body,
            CollectionManagementService management,
            IProfileRepository profiles,
            HttpContext httpContext,
            Guid? profileId,
            CancellationToken ct) =>
        {
            return (await management.SaveDisplayOverridesAsync(
                id, body, token => ResolveActiveProfileAsync(profileId, profiles, httpContext, token), ct)).ToEmptyResult();
        })
        .WithName("SaveCollectionDisplayOverrides")
        .Produces(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.CollectionsWrite)
        .RequireCatalogueEntityAccess(ApplicationPermissionIds.CollectionsWrite, "Collection", "id");

        group.MapGet("/", async (
            CollectionBrowseService browse,
            CancellationToken ct) =>
        {
            return Results.Ok(await browse.GetAllAsync(ct));
        })
        .WithName("GetAllCollections")
        .WithSummary("List all media collections with their works and canonical metadata values.")
        .Produces<List<CollectionDto>>(StatusCodes.Status200OK)
        .RequireClientScope(ClientApiScopes.LibraryRead);

        group.MapGet("/search", async (
            string? q,
            CollectionBrowseService browse,
            CancellationToken ct) =>
        {
            return Results.Ok(await browse.SearchAsync(q, ct));
        })
        .WithName("SearchCollections")
        .WithSummary("Full-text search across all works. Returns up to 20 matching results.")
        .Produces<List<SearchResultDto>>(StatusCodes.Status200OK)
        .RequireClientScope(ClientApiScopes.LibraryRead);

        // GET /collections/{id}/related?limit= — cascading related collections: series → author → genre → explore.
        // GET /collections/parents — list all Parent Collections for top-level franchise navigation.
        // IMPORTANT: registered before /{id:guid} routes to avoid route conflicts.
        group.MapGet("/parents", async (
            CollectionBrowseService browse,
            CancellationToken ct) =>
        {
            return Results.Ok(await browse.GetParentsAsync(ct));
        })
        .WithName("GetParentCollections")
        .WithSummary("Returns all Parent Collections (franchise-level groupings).")
        .Produces<List<ParentCollectionDto>>(StatusCodes.Status200OK)
        .RequireClientScope(ClientApiScopes.LibraryRead);

        // GET /collections/{id}/children — returns child Collections of a given parent.
        group.MapGet("/{id:guid}/children", async (
            Guid id,
            CollectionBrowseService browse,
            CancellationToken ct) =>
        {
            return Results.Ok(await browse.GetChildrenAsync(id, ct));
        })
        .WithName("GetCollectionChildren")
        .WithSummary("Returns child Collections of the given Parent Collection.")
        .Produces<List<CollectionChildSummary>>(StatusCodes.Status200OK)
        .RequireClientScope(ClientApiScopes.LibraryRead)
            .RequireCatalogueEntityAccess(ApplicationPermissionIds.LibraryRead, "Collection", "id");

        // GET /collections/{id}/parent — returns the parent Collection of a given Collection (if any).
        group.MapGet("/{id:guid}/parent", async (
            Guid id,
            CollectionBrowseService browse,
            CancellationToken ct) =>
        {
            return (await browse.GetParentAsync(id, ct)).ToResult();
        })
        .WithName("GetCollectionParent")
        .WithSummary("Returns the Parent Collection of the given Collection, if any.")
        .Produces<CollectionParentResponse>(StatusCodes.Status200OK)
        .RequireClientScope(ClientApiScopes.LibraryRead)
            .RequireCatalogueEntityAccess(ApplicationPermissionIds.LibraryRead, "Collection", "id");

        group.MapGet("/{id:guid}/related", async (
            Guid id,
            int? limit,
            CollectionBrowseService browse,
            CancellationToken ct) =>
        {
            var page = PagedRequest.From(null, limit, defaultLimit: 20);
            return (await browse.GetRelatedAsync(id, page, ct)).ToResult();
        })
        .WithName("GetRelatedCollections")
        .WithSummary("Related collections via cascade: series → author → genre → explore.")
        .Produces<RelatedCollectionsResponse>(StatusCodes.Status200OK)
        .RequireClientScope(ClientApiScopes.LibraryRead)
            .RequireCatalogueEntityAccess(ApplicationPermissionIds.LibraryRead, "Collection", "id");

        group.MapCollectionGroupEndpoints();
        group.MapCollectionCatalogEndpoints();

        group.MapPost("/{id:guid}/items", async (
            Guid id,
            CollectionItemAddRequest body,
            IProfileRepository profileRepo,
            HttpContext httpContext,
            Guid? profileId,
            CollectionItemService items,
            CancellationToken ct) =>
        {
            var caller = await CollectionCaller.ResolveAsync(httpContext, profileId, profileRepo, ct);
            return (await items.AddAsync(id, body, caller, ct)).ToResult();
        })
        .WithName("AddCollectionItem")
        .WithSummary("Adds one work (work_id) or several (work_ids) to a saved/manual collection and reports how many were added and how many were already there.")
        .Produces<CollectionItemsAddedResponse>(StatusCodes.Status200OK)
        .RequireAdministratorOrAdultProfile(ApplicationPermissionIds.CollectionsWrite)
        .RequireCatalogueEntityAccess(ApplicationPermissionIds.CollectionsWrite, "Collection", "id");

        group.MapDelete("/{id:guid}/items/{itemId:guid}", async (
            Guid id,
            Guid itemId,
            IProfileRepository profileRepo,
            HttpContext httpContext,
            Guid? profileId,
            CollectionItemService items,
            CancellationToken ct) =>
        {
            var caller = await CollectionCaller.ResolveAsync(httpContext, profileId, profileRepo, ct);
            return (await items.RemoveAsync(id, itemId, caller, ct)).ToEmptyResult();
        })
        .WithName("RemoveCollectionItem")
        .WithSummary("Removes a work from a saved/manual collection.")
        .Produces(StatusCodes.Status200OK)
        .RequireAdministratorOrAdultProfile(ApplicationPermissionIds.CollectionsWrite)
        .RequireCatalogueEntityAccess(ApplicationPermissionIds.CollectionsWrite, "Collection", "id");

        group.MapCollectionArtworkEndpoints();

        group.MapPut("/{id:guid}/enabled", async (
            Guid id,
            EnabledRequest body,
            IProfileRepository profileRepo,
            HttpContext httpContext,
            Guid? profileId,
            CollectionManagementService management,
            CancellationToken ct) =>
        {
            var caller = await CollectionCaller.ResolveAsync(httpContext, profileId, profileRepo, ct);
            return (await management.SetEnabledAsync(id, body.Enabled, caller, ct)).ToEmptyResult();
        })
        .WithName("UpdateCollectionEnabled")
        .WithSummary("Toggle a collection's enabled state.")
        .Produces(StatusCodes.Status200OK)
        .RequireAdministratorOrAdultProfile(ApplicationPermissionIds.CollectionsWrite)
        .RequireCatalogueEntityAccess(ApplicationPermissionIds.CollectionsWrite, "Collection", "id");

        group.MapPut("/{id:guid}/featured", async (
            Guid id,
            FeaturedRequest body,
            IProfileRepository profileRepo,
            HttpContext httpContext,
            Guid? profileId,
            CollectionManagementService management,
            CancellationToken ct) =>
        {
            var caller = await CollectionCaller.ResolveAsync(httpContext, profileId, profileRepo, ct);
            return (await management.SetFeaturedAsync(id, body.Featured, caller, ct)).ToEmptyResult();
        })
        .WithName("UpdateCollectionFeatured")
        .WithSummary("Toggle a collection's featured state.")
        .Produces(StatusCodes.Status200OK)
        .RequireAdministratorOrAdultProfile(ApplicationPermissionIds.CollectionsWrite)
        .RequireCatalogueEntityAccess(ApplicationPermissionIds.CollectionsWrite, "Collection", "id");


        // ── Parameterized Collection endpoints ─────────────────────────────────────────
        group.MapPost("/preview", async (
            CollectionPreviewRequest body,
            CollectionCatalogService catalog,
            HttpContext httpContext,
            CancellationToken ct) =>
        {
            return Results.Ok(await catalog.PreviewAsync(body, token => ResolveViewerProfileIdAsync(httpContext, token), ct));
        })
        .WithName("PreviewCollection")
        .WithSummary("Evaluate collection rules and return matching items without saving.")
        .Produces<CollectionPreviewResponse>(StatusCodes.Status200OK)
        .RequireAdministratorOrAdultProfile(ApplicationPermissionIds.CollectionsWrite);

        group.MapPost("/", async (
            CollectionCreateRequest body,
            Guid? profileId,
            IProfileRepository profileRepo,
            HttpContext httpContext,
            CollectionAuthoringService authoring,
            CancellationToken ct) =>
        {
            return (await authoring.CreateAsync(
                body, token => CollectionCaller.ResolveAsync(httpContext, profileId, profileRepo, token), ct)).ToCreatedResult();
        })
        .WithName("CreateCollection")
        .WithSummary("Create a new collection with rules and optional placements.")
        .Produces<CollectionCreatedResponse>(StatusCodes.Status201Created)
        .RequireAdministratorOrAdultProfile(ApplicationPermissionIds.CollectionsWrite);

        group.MapPut("/{id:guid}", async (
            Guid id,
            CollectionUpdateRequest body,
            IProfileRepository profileRepo,
            HttpContext httpContext,
            Guid? profileId,
            CollectionAuthoringService authoring,
            CancellationToken ct) =>
        {
            return (await authoring.UpdateAsync(
                id, body, token => CollectionCaller.ResolveAsync(httpContext, profileId, profileRepo, token), ct)).ToEmptyResult();
        })
        .WithName("UpdateCollection")
        .WithSummary("Update a collection's rules, settings, or metadata.")
        .Produces(StatusCodes.Status200OK)
        .RequireAdministratorOrAdultProfile(ApplicationPermissionIds.CollectionsWrite)
        .RequireCatalogueEntityAccess(ApplicationPermissionIds.CollectionsWrite, "Collection", "id");

        group.MapDelete("/{id:guid}", async (
            Guid id,
            IProfileRepository profileRepo,
            HttpContext httpContext,
            Guid? profileId,
            CollectionManagementService management,
            CancellationToken ct) =>
        {
            var caller = await CollectionCaller.ResolveAsync(httpContext, profileId, profileRepo, ct);
            return (await management.DeleteAsync(id, caller, ct)).ToEmptyResult();
        })
        .WithName("DeleteCollection")
        .WithSummary("Soft-delete a collection by disabling it.")
        .Produces(StatusCodes.Status200OK)
        .RequireAdministratorOrAdultProfile(ApplicationPermissionIds.CollectionsWrite)
        .RequireCatalogueEntityAccess(ApplicationPermissionIds.CollectionsWrite, "Collection", "id");

        group.MapGet("/field-values/{field}", async (
            string field,
            string? q,
            int? limit,
            string? mediaTypes,
            CollectionFieldValueService fieldValues,
            CancellationToken ct) =>
        {
            var page = PagedRequest.From(null, limit, defaultLimit: 50);
            return Results.Ok(await fieldValues.GetFieldValuesAsync(field, q, page, mediaTypes, ct));
        })
        .WithName("GetFieldValues")
        .WithSummary("Returns distinct values for a metadata field (used for collection builder autocomplete).")
        .Produces<IReadOnlyList<string>>(StatusCodes.Status200OK)
        .RequireAdministratorOrAdultProfile(ApplicationPermissionIds.CollectionsWrite);

        group.MapGet("/entity-field-values/{field}", async (
            string field,
            string? q,
            int? limit,
            string? mediaTypes,
            CollectionFieldValueService fieldValues,
            CancellationToken ct) =>
        {
            var page = PagedRequest.From(null, limit, defaultLimit: 100);
            return (await fieldValues.GetEntityFieldValuesAsync(field, q, page, mediaTypes, ct)).ToResult();
        })
        .WithName("GetEntityFieldValues")
        .WithSummary("Returns local QID-backed values and labels for the collection rule editor.")
        .Produces<IReadOnlyList<CollectionRuleValueDto>>(StatusCodes.Status200OK)
        .RequireAdministratorOrAdultProfile(ApplicationPermissionIds.CollectionsWrite);

        group.MapGet("/{id:guid}/placements", async (
            Guid id,
            CollectionManagementService management,
            CancellationToken ct) =>
        {
            return Results.Ok(await management.GetPlacementsAsync(id, ct));
        })
        .WithName("GetCollectionPlacements")
        .WithSummary("Returns placements for a collection.")
        .Produces<IEnumerable<CollectionPlacementSummary>>(StatusCodes.Status200OK)
        .RequireClientScope(ClientApiScopes.LibraryRead)
            .RequireCatalogueEntityAccess(ApplicationPermissionIds.LibraryRead, "Collection", "id");

        group.MapPut("/{id:guid}/placements", async (
            Guid id,
            List<PlacementRequest> body,
            IProfileRepository profileRepo,
            HttpContext httpContext,
            Guid? profileId,
            CollectionManagementService management,
            CancellationToken ct) =>
        {
            var caller = await CollectionCaller.ResolveAsync(httpContext, profileId, profileRepo, ct);
            return (await management.ReplacePlacementsAsync(id, body, caller, ct)).ToEmptyResult();
        })
        .WithName("UpdateCollectionPlacements")
        .WithSummary("Replace all placements for a collection.")
        .Produces(StatusCodes.Status200OK)
        .RequireAdministratorOrAdultProfile(ApplicationPermissionIds.CollectionsWrite)
        .RequireCatalogueEntityAccess(ApplicationPermissionIds.CollectionsWrite, "Collection", "id");

        group.MapCollectionPackEndpoints();

        return app;
    }

    // ── Request bodies ────────────────────────────────────────────────────────

    public sealed record EnabledRequest(bool Enabled);
    public sealed record FeaturedRequest(bool Featured);

    /// <summary>
    /// The profile whose activity a rule collection is evaluated for: the person (or the app acting for a person) making the
    /// request. A service application acts for nobody, so it gets none and per-profile conditions match nothing.
    /// </summary>
    internal static async Task<Guid?> ResolveViewerProfileIdAsync(HttpContext httpContext, CancellationToken ct)
    {
        var authority = await httpContext.RequestServices
            .GetRequiredService<IRequestAuthorityResolver>()
            .ResolveAsync(httpContext, ct);
        return authority.PrincipalKind is PrincipalKind.Human or PrincipalKind.DelegatedUserClient
            && authority.ActiveProfileId is { } profileId && profileId != Guid.Empty
                ? profileId
                : null;
    }

    internal static async Task<Profile?> ResolveActiveProfileAsync(
        Guid? profileId,
        IProfileRepository profileRepo,
        HttpContext httpContext,
        CancellationToken ct)
    {
        var authority = await httpContext.RequestServices
            .GetRequiredService<IRequestAuthorityResolver>()
            .ResolveAsync(httpContext, ct);
        if (authority.ActiveProfileId is not { } activeProfileId
            || (profileId.HasValue && profileId.Value != activeProfileId))
        {
            return null;
        }

        return await profileRepo.GetByIdAsync(activeProfileId, ct);
    }
}
