using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using MediaEngine.Api.Http;
using MediaEngine.Api.Models;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services;
using MediaEngine.Api.Services.Details.Internals;
using MediaEngine.Api.Services.EditSession;
using MediaEngine.Api.Services.Metadata;
using MediaEngine.Api.Services.ReadServices;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Collections;
using MediaEngine.Contracts.Metadata;
using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Services;
using MediaEngine.Providers.Workers;
using MediaEngine.Storage.Contracts;
using ArtworkEditorEnvelope = MediaEngine.Contracts.Metadata.ArtworkEditorDto;
using ArtworkResolutionContext = MediaEngine.Domain.Models.MetadataArtworkResolutionContext;
using ArtworkSlotEnvelope = MediaEngine.Contracts.Metadata.ArtworkSlotDto;
using ArtworkVariantEnvelope = MediaEngine.Contracts.Metadata.ArtworkVariantDto;
using ClaimDto = MediaEngine.Contracts.Metadata.ClaimDto;
using ConflictDto = MediaEngine.Contracts.Metadata.ConflictDto;
using EditorLaunchContext = MediaEngine.Domain.Models.MetadataEditorLaunchContext;
using HydrateResponse = MediaEngine.Contracts.Metadata.HydrateResponse;
using LockClaimRequest = MediaEngine.Contracts.Metadata.LockClaimRequest;
using LockClaimResponse = MediaEngine.Contracts.Metadata.LockClaimResponse;
using ProviderArtworkRefreshEnvelope = MediaEngine.Contracts.Metadata.ProviderArtworkRefreshDto;
using ReclassifyRequest = MediaEngine.Contracts.Metadata.ReclassifyRequest;
using ReclassifyResponse = MediaEngine.Contracts.Metadata.ReclassifyResponse;

namespace MediaEngine.Api.Endpoints;

public static partial class MetadataEndpoints
{

    public static IEndpointRouteBuilder MapMetadataEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/metadata")
                       .WithTags("Metadata");

        // -- GET /metadata/claims/{entityId} ----------------------------------
        group.MapGet("/claims/{entityId:guid}", async (
            Guid entityId,
            IMetadataClaimHistoryReadService claimHistoryReadService,
            CancellationToken ct) =>
        {
            var claims = await claimHistoryReadService.GetClaimHistoryAsync(entityId, ct);
            return Results.Ok(claims);
        })
        .WithName("GetClaimHistory")
        .WithSummary("Returns all metadata claims for a Work or Edition, ordered by claimed_at.")
        .Produces<List<ClaimDto>>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataRead)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataRead);

        // -- GET /metadata/conflicts -----------------------------------------
        group.MapGet("/conflicts", async (
            ICanonicalValueRepository canonicalRepo,
            CancellationToken ct) =>
        {
            var conflicted = await canonicalRepo.GetConflictedAsync(ct);
            var dtos = conflicted.Select(value => new ConflictDto
            {
                EntityId = value.EntityId,
                Key = value.Key,
                Value = value.Value,
                LastScoredAt = value.LastScoredAt,
            }).ToList();
            return Results.Ok(dtos);
        })
        .WithName("GetConflicts")
        .WithSummary("Returns all canonical values with unresolved metadata conflicts.")
        .Produces<List<ConflictDto>>(StatusCodes.Status200OK)
        .RequireEffectiveAdministrator();

        // -- PATCH /metadata/lock-claim ---------------------------------------
        group.MapMethods("/lock-claim", ["PATCH"], async (
            LockClaimRequest request,
            HttpContext httpContext,
            CatalogueResourceAuthorizationService resources,
            MetadataClaimLockService claimLock,
            CancellationToken ct) =>
        {
            ct.ThrowIfCancellationRequested();

            if (await resources.EvaluateAnyEntityAsync(
                    httpContext,
                    request.EntityId,
                    ApplicationPermissionIds.MetadataWrite,
                    ct).ConfigureAwait(false) != CatalogueResourceAccess.Allowed)
            {
                return ApiErrors.NotFound("Metadata entity was not found.");
            }

            return (await claimLock.LockAsync(request, ct)).ToResult();
        })
        .WithName("LockClaim")
        .WithSummary("Create a user-locked metadata claim and update the canonical value. Used by the Curator's Drawer.")
        .Produces<LockClaimResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite);

        // -- POST /metadata/hydrate/{entityId} -----------------------------
        group.MapPost("/hydrate/{entityId:guid}", async (
            Guid entityId,
            MetadataHydrationService hydration,
            CancellationToken ct) =>
            Results.Ok(await hydration.HydrateAsync(entityId, ct)))
        .WithName("HydrateEntity")
        .WithSummary("Run the two-stage hydration pipeline for a Work or Edition entity. Admin or Curator.")
        .Produces<HydrateResponse>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataEnrichmentRun)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataEnrichmentRun);

        // -- POST /metadata/search -----------------------------------------
        group.MapPost("/search", async (
            MetadataSearchRequest request,
            MetadataProviderSearchService providerSearch,
            CancellationToken ct) =>
            (await providerSearch.SearchAsync(request, ct)).ToResult())
        .WithName("SearchMetadata")
        .WithSummary("Search an external metadata provider for multiple result candidates. Admin or Curator.")
        .Produces<MetadataSearchResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataMatch);

        // -- POST /metadata/{entityId}/reclassify ------------------------------
        group.MapPost("/{entityId:guid}/reclassify", async (
            Guid entityId,
            ReclassifyRequest request,
            MediaTypeReclassifyService reclassifier,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.MediaType))
            {
                return ApiErrors.BadRequest("media_type is required.");
            }

            // Validate the media type string parses to a known MediaType enum value.
            if (!Enum.TryParse<Domain.Enums.MediaType>(request.MediaType, ignoreCase: true, out var newMediaType)
                || newMediaType == Domain.Enums.MediaType.Unknown)
            {
                return ApiErrors.BadRequest($"Invalid media type: {request.MediaType}");
            }

            var response = await reclassifier.ReclassifyAsync(entityId, newMediaType, ct);
            return Results.Ok(response);
        })
        .WithName("ReclassifyMediaType")
        .WithSummary("Reclassify a media asset to a different media type. Creates a user-locked claim and re-triggers hydration.")
        .Produces<ReclassifyResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataWrite);

        // -- GET /metadata/{entityId}/editor-context -------------------------
        group.MapGet("/{entityId:guid}/editor-context", async (
            Guid entityId,
            EditorContextService editorContext,
            HttpContext http,
            CancellationToken ct) =>
            (await editorContext.GetAsync(
                entityId, token => CollectionEndpoints.ResolveViewerProfileIdAsync(http, token), ct)).ToResult())
        .WithName("GetMediaEditorContext")
        .WithSummary("Resolve scope-aware edit panel context for a launch entity.")
        .Produces<MediaEditorContextDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataRead)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataRead);

        MapMediaEditorNavigatorEndpoints(group);
        MapSeriesPlacementEndpoints(group);
        MapMediaEditorSelectionHistoryEndpoints(group);
        MapParentFirstPairingPreviewEndpoints(group);
        MapParentFirstArtworkEndpoints(group);
        MapEditionCoverEndpoints(group);
        MapFileCoverageEndpoints(group);
        MapProviderArtworkPickerEndpoints(group);
        MapVideoFrameEndpoints(group);

        // -- GET /metadata/{entityId}/artwork/{scopeId} ---------------------
        group.MapGet("/{entityId:guid}/artwork/{scopeId}", async (
            Guid entityId,
            string scopeId,
            ArtworkEditorService artwork,
            HttpContext httpContext,
            CatalogueResourceAuthorizationService resources,
            CancellationToken ct) =>
            (await artwork.GetScopedAsync(entityId, scopeId, new RequestResourceAccess(httpContext, resources), ct)).ToResult())
        .WithName("GetScopedArtworkEditor")
        .WithSummary("Return grouped artwork variants for one editor scope.")
        .Produces<ArtworkEditorEnvelope>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataRead)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataRead);

        // -- POST /metadata/{entityId}/artwork/{scopeId}/refresh-provider ---
        group.MapPost("/{entityId:guid}/artwork/{scopeId}/refresh-provider", async (
            Guid entityId,
            string scopeId,
            ProviderArtworkRefreshService refresh,
            ICanonicalValueRepository canonicalRepo,
            ProviderApiClient tvdb,
            ImageEnrichmentService images,
            HttpContext httpContext,
            CatalogueResourceAuthorizationService resources,
            CancellationToken ct) =>
            (await refresh.RefreshAsync(
                entityId,
                scopeId,
                new RequestResourceAccess(httpContext, resources),
                (context, scope, token) => RefreshTvdbScopeAsync(context, scope, canonicalRepo, tvdb, images, token),
                ct)).ToResult())
        .WithName("RefreshScopedProviderArtwork")
        .WithSummary("Refresh provider artwork for one editor scope without rerunning full identity matching.")
        .Produces<ProviderArtworkRefreshEnvelope>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataEnrichmentRun)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataEnrichmentRun);

        // -- GET /metadata/{entityId}/artwork --------------------------------
        group.MapGet("/{entityId:guid}/artwork", async (
            Guid entityId,
            ArtworkEditorService artwork,
            CancellationToken ct) =>
            Results.Ok(await artwork.GetAsync(entityId, ct)))
        .WithName("GetArtworkEditor")
        .WithSummary("Return grouped artwork variants for the editor.")
        .Produces<ArtworkEditorEnvelope>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataRead)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataRead);

        // -- POST /metadata/{entityId}/cover ---------------------------------
        group.MapPost("/{entityId:guid}/cover", async (
            Guid entityId,
            ArtworkUploadService uploads,
            HttpRequest httpRequest,
            CancellationToken ct) =>
            (await uploads.UploadCoverAsync(entityId, httpRequest.ToUploadSource(), ct)).ToResult())
        .WithName("UploadCover")
        .WithSummary("Upload cover art for a media asset.")
        .Produces<ArtworkUploadResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataWrite)
        .DisableAntiforgery();

        // -- POST /metadata/{entityId}/artwork/{scopeId}/{assetType} --------
        group.MapPost("/{entityId:guid}/artwork/{scopeId}/{assetType}", async (
            Guid entityId,
            string scopeId,
            string assetType,
            ArtworkUploadService uploads,
            HttpRequest httpRequest,
            CatalogueResourceAuthorizationService resources,
            CancellationToken ct) =>
            (await uploads.UploadScopedArtworkAsync(
                entityId,
                scopeId,
                assetType,
                httpRequest.ToUploadSource(),
                new RequestResourceAccess(httpRequest.HttpContext, resources),
                ct)).ToResult())
        .WithName("UploadScopedArtwork")
        .WithSummary("Upload a new artwork variant for a specific editor scope owner.")
        .Produces<ScopedArtworkUploadResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataWrite)
        .DisableAntiforgery();

        // -- POST /metadata/{entityId}/artwork/{scopeId}/{assetType}/from-url -
        group.MapPost("/{entityId:guid}/artwork/{scopeId}/{assetType}/from-url", async (
            Guid entityId,
            string scopeId,
            string assetType,
            CoverFromUrlRequest request,
            ArtworkUploadService uploads,
            HttpContext httpContext,
            CatalogueResourceAuthorizationService resources,
            CancellationToken ct) =>
            (await uploads.DownloadScopedArtworkAsync(
                entityId,
                scopeId,
                assetType,
                request,
                new RequestResourceAccess(httpContext, resources),
                ct)).ToResult())
        .WithName("UploadScopedArtworkFromUrl")
        .WithSummary("Download a new artwork variant from a URL for a specific editor scope owner.")
        .Produces<ScopedArtworkUploadResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataWrite);

        // -- POST /metadata/{entityId}/artwork/{assetType} -------------------
        group.MapPost("/{entityId:guid}/artwork/{assetType}", async (
            Guid entityId,
            string assetType,
            ArtworkUploadService uploads,
            HttpRequest httpRequest,
            CancellationToken ct) =>
            (await uploads.UploadEntityArtworkAsync(entityId, assetType, httpRequest.ToUploadSource(), ct)).ToResult())
        .WithName("UploadEntityArtwork")
        .WithSummary("Upload a new artwork variant for a media asset.")
        .Produces<ArtworkUploadResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataWrite)
        .DisableAntiforgery();

        // -- PUT /metadata/artwork/{variantId}/preferred ---------------------
        group.MapPut("/artwork/{variantId:guid}/preferred", async (
            Guid variantId,
            ArtworkVariantService variants,
            CancellationToken ct) =>
            (await variants.SetPreferredAsync(variantId, ct)).ToResult())
        .WithName("SetPreferredArtwork")
        .WithSummary("Mark an artwork variant as preferred for its slot.")
        .Produces<ArtworkVariantPreferredResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite)
        .RequireCatalogueArtworkAccess(ApplicationPermissionIds.MetadataWrite);

        // -- DELETE /metadata/artwork/{variantId} ----------------------------
        group.MapDelete("/artwork/{variantId:guid}", async (
            Guid variantId,
            ArtworkVariantService variants,
            CancellationToken ct) =>
            (await variants.DeleteAsync(variantId, ct)).ToResult())
        .WithName("DeleteArtworkVariant")
        .WithSummary("Delete an artwork variant from the item.")
        .Produces<ArtworkVariantDeletedResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite)
        .RequireCatalogueArtworkAccess(ApplicationPermissionIds.MetadataWrite);

        // POST /metadata/search-all
        //
        // Fan-out search: queries ALL eligible providers concurrently and returns
        // merged results grouped by provider. Powers the shared media editor search flow.

        group.MapPost("/search-all", async (
            FanOutSearchRequest request,
            MetadataProviderSearchService providerSearch,
            CancellationToken ct) =>
            (await providerSearch.FanOutSearchAsync(request, ct)).ToResult())
        .WithName("SearchMetadataFanOut")
        .WithSummary("Fan-out search across all eligible providers. Admin or Curator.")
        .Produces<FanOutSearchResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataMatch);

        // -- GET /metadata/{entityId}/search-cache -------------------------
        group.MapGet("/{entityId:guid}/search-cache", async (
            Guid entityId,
            ISearchResultsCacheRepository cache) =>
        {
            var json = await cache.FindAsync(entityId, maxAgeDays: 30);
            return json is not null
                ? Results.Ok(new SearchResultsCacheResponse(json))
                : ApiErrors.NotFound($"No cached search results found for entity {entityId}.");
        })
        .WithName("GetSearchResultsCache")
        .WithSummary("Retrieve cached fan-out search results for an entity (30-day TTL)")
        .Produces<SearchResultsCacheResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataRead)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataRead);

        // -- PUT /metadata/{entityId}/search-cache -------------------------
        group.MapPut("/{entityId:guid}/search-cache", async (
            Guid entityId,
            SearchCacheUpsertRequest body,
            ISearchResultsCacheRepository cache) =>
        {
            if (string.IsNullOrEmpty(body.ResultsJson))
            {
                return ApiErrors.BadRequest("results_json is required");
            }

            await cache.UpsertAsync(entityId, body.ResultsJson);
            return Results.NoContent();
        })
        .WithName("PutSearchResultsCache")
        .WithSummary("Cache fan-out search results for an entity")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataMatch)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataMatch);

        // GET /metadata/canonical/{entityId}
        //
        // Returns all current canonical values for an entity with confidence,
        // provider attribution, and user-lock status.

        group.MapGet("/canonical/{entityId:guid}", async (
            Guid entityId,
            MetadataCanonicalReadService canonical,
            CancellationToken ct) =>
            (await canonical.GetAsync(entityId, ct)).ToResult())
        .WithName("GetCanonicalValues")
        .WithSummary("Get canonical values and provenance for authorized metadata administration.")
        .Produces<List<CanonicalFieldDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataRead)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataRead);

        // POST /metadata/{entityId}/cover-from-url
        //
        // Downloads a cover image from a provider URL, saves the managed artwork,
        // generates renditions + palette metadata, and updates canonical values.

        group.MapPost("/{entityId:guid}/cover-from-url", async (
            Guid entityId,
            CoverFromUrlRequest request,
            ArtworkUploadService uploads,
            CancellationToken ct) =>
            (await uploads.CoverFromUrlAsync(entityId, request, ct)).ToResult())
        .WithName("CoverFromUrl")
        .WithSummary("Download cover art from a URL and rebuild measured artwork metadata. Curator+.")
        .Produces<CoverFromUrlResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataWrite);

        // -- GET /metadata/{qid}/aliases ---------------------------------------
        //
        // Returns the Wikidata label and all aliases for a given QID.
        // Useful for search disambiguation, alternate title lookup, and
        // populating the Inspector's alias chips.

        group.MapGet("/{qid}/aliases", async (
            string qid,
            WikidataAliasService aliases,
            CancellationToken ct) =>
            (await aliases.GetAsync(qid, ct)).ToResult())
        .WithName("GetWikidataAliases")
        .WithSummary("Returns the Wikidata label and all aliases for a given QID.")
        .Produces<WikidataAliasesResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataRead);

        MapTvdbScopedMatchEndpoints(group);
        MapTvMatchBrowserEndpoints(group);
        MapTvAbsoluteEpisodeEndpoint(group);
        MapEditorMusicMatchEndpoints(group);
        MapMatchContextEndpoints(group);
        MapEditorHeaderEndpoints(group);
        MapEditorWikidataEndpoints(group);
        MapFileSortingEndpoints(group);
        MapArtworkWritebackEndpoints(group);
        MapArtworkWritebackStatusesEndpoint(group);
        return app;
    }
    internal static async ValueTask<bool> HasEditorScopeAccessAsync(
        HttpContext httpContext,
        CatalogueResourceAuthorizationService resources,
        EditorScopeResolution scope,
        ApplicationPermissionId permission,
        CancellationToken ct)
    {
        var entityId = scope.ArtworkOwnerEntityId ?? scope.FieldEntityId;
        var entityType = scope.ArtworkOwnerEntityKind ?? scope.FieldEntityKind;
        return !string.IsNullOrWhiteSpace(entityType) &&
               await resources.EvaluateEntityAsync(
                   httpContext,
                   entityType,
                   entityId,
                   permission,
                   ct).ConfigureAwait(false) == CatalogueResourceAccess.Allowed;
    }
}
