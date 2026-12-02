using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.EditSession;
using MediaEngine.Api.Services.ItemCanonical;
using MediaEngine.Api.Services.Matching;
using MediaEngine.Api.Services.ReadServices;
using MediaEngine.Contracts.Items;
using MediaEngine.Contracts.Matching;
using MediaEngine.Contracts.Paging;
using MediaEngine.Domain.Authorization;
using MediaEngine.Ingestion.Contracts;

namespace MediaEngine.Api.Endpoints;

public static partial class ItemCanonicalEndpoints
{
    // The canonical search, the canonical apply, the retail match (and its move preview) and the Wikidata match of an item; the work is
    // in the item services (Services/ItemCanonical) and the one retail-match write path (RetailMatchWriter).
    private static void MapItemMatchEndpoints(RouteGroupBuilder group)
    {
        group.MapPost("/{entityId:guid}/canonical-search", async (
            Guid entityId,
            ItemCanonicalSearchRequestDto request,
            ItemCanonicalSearchService search,
            CancellationToken ct) =>
            (await search.SearchAsync(entityId, request, ct)).ToResult())
        .WithName("SearchItemCanonicalCandidates")
        .WithSummary("Run a targeted canonical search for a specific item field group.")
        .Produces<ItemCanonicalSearchResponseDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataMatch)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataMatch);

        group.MapPost("/{entityId:guid}/canonical-apply", async (
            Guid entityId,
            ItemCanonicalApplyRequestDto request,
            ItemCanonicalApplyService apply,
            CancellationToken ct) =>
            (await apply.ApplyAsync(entityId, request, ct)).ToResult())
        .WithName("ApplyItemCanonicalCandidate")
        .WithSummary("Apply a targeted canonical candidate and clear stale IDs for the same field group.")
        .Produces<ItemCanonicalApplyResponseDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataMatch)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataMatch);

        group.MapPost("/{entityId:guid}/retail-match-preview", async (
            Guid entityId,
            ReplaceRetailMatchRequestDto request,
            ItemRetailMatchMovePreviewService preview,
            CancellationToken ct) =>
            (await preview.PreviewAsync(entityId, request, ct)).ToResult())
        .WithName("PreviewItemRetailMatchMove")
        .WithSummary("Verify a retail candidate and preview its explicit local hierarchy impact.")
        .Produces<RetailMatchMovePreviewDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataMatch)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataMatch);

        group.MapPost("/{entityId:guid}/retail-match", async (
            Guid entityId,
            ReplaceRetailMatchRequestDto request,
            RetailMatchWriter writer,
            CancellationToken ct) =>
            (await writer.ReplaceAsync(entityId, request, ct)).ToResult())
        .WithName("ReplaceItemRetailMatch")
        .WithSummary("Replace or confirm the item retail/provider match.")
        .Produces<ItemCanonicalApplyResponseDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataMatch)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataMatch);

        group.MapPost("/{entityId:guid}/wikidata-match", async (
            Guid entityId,
            ReplaceWikidataMatchRequestDto request,
            ItemWikidataMatchService wikidataMatch,
            CancellationToken ct) =>
            (await wikidataMatch.ReplaceAsync(entityId, request, ct)).ToResult())
        .WithName("ReplaceItemWikidataMatch")
        .WithSummary("Replace, clear, reject, or mark missing the item Wikidata identity.")
        .Produces<ItemCanonicalApplyResponseDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataMatch)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataMatch);
    }
}
