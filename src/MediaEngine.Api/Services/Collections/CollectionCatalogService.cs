using MediaEngine.Api.Models;
using MediaEngine.Api.Services.Display;
using MediaEngine.Api.Services.ReadServices;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Collections;
using MediaEngine.Contracts.Paging;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;
using CollectionPreviewRequest = MediaEngine.Contracts.Collections.CollectionPreviewRequest;
using CollectionPreviewResponse = MediaEngine.Contracts.Collections.CollectionPreviewResponse;

namespace MediaEngine.Api.Services.Collections;

/// <summary>
/// Reads the collection catalogue for one viewer (the managed list, the hub catalogue, one summary, one collection's items, the
/// media lookup for adding items) and previews what a set of rules would match. Moved out of <c>CollectionEndpoints</c> unchanged
/// (health pass WP19).
/// </summary>
internal sealed class CollectionCatalogService(
    ICollectionRepository collectionRepo,
    IProfileRepository profileRepo,
    ICollectionBrowseReadService browseReadService,
    ICollectionMediaLookupReadService mediaLookupReadService,
    CollectionCatalogReadService catalogReadService,
    IDisplayProjectionReadService display)
{
    public async Task<List<ManagedCollectionDto>> GetManagedAsync(CollectionCaller caller, CancellationToken ct)
    {
        var allowedWorkIds = await display.LoadVisibleWorkIdsAsync(ct);
        return await catalogReadService.GetManagedAsync(
            caller.Profile, ct, allowedWorkIds, caller.IsAdministrator);
    }

    public async Task<List<CollectionManagementCatalogDto>> GetCatalogAsync(Profile? activeProfile, CancellationToken ct)
    {
        var allowedWorkIds = await display.LoadVisibleWorkIdsAsync(ct);
        var catalog = await catalogReadService.GetCatalogAsync(activeProfile, ct, allowedWorkIds);
        return catalog;
    }

    public async Task<CollectionOutcome<List<CollectionMediaLookupDto>>> LookupMediaAsync(
        string? q,
        string? mediaTypes,
        Guid? collectionId,
        int? offset,
        int? limit,
        Profile? activeProfile,
        CancellationToken ct)
    {
        HashSet<Guid> existingWorkIds = [];
        if (collectionId.HasValue)
        {
            var collection = await collectionRepo.GetByIdAsync(collectionId.Value, ct);
            if (collection is null)
            {
                return CollectionOutcome.NotFound($"Collection '{collectionId.Value}' not found.");
            }

            if (!CollectionAccessPolicy.CanAccess(collection, activeProfile))
            {
                return CollectionOutcome.Forbid();
            }

            var existingItems = await collectionRepo.GetCollectionItemsAsync(collectionId.Value, 1000, ct);
            existingWorkIds = (await catalogReadService.GetDisplayWorkIdsAsync(
                    existingItems.Select(item => item.WorkId), ct))
                .ToHashSet();
        }

        var page = PagedRequest.From(offset, limit, defaultLimit: 24);
        var allowedWorkIds = await display.LoadVisibleWorkIdsAsync(ct);
        var results = await mediaLookupReadService.LookupAsync(
            q, mediaTypes, existingWorkIds, allowedWorkIds, page.Offset, page.Limit, ct);
        return results;
    }

    public async Task<CollectionOutcome<CollectionManagementCatalogDto>> GetSummaryAsync(Guid id, Profile? activeProfile, CancellationToken ct)
    {
        var allowedWorkIds = await display.LoadVisibleWorkIdsAsync(ct);
        var summary = await catalogReadService.GetSummaryAsync(id, activeProfile, ct, allowedWorkIds);
        return summary is null
            ? CollectionOutcome.NotFound($"Collection '{id}' not found or not visible to the active profile.")
            : summary;
    }

    public async Task<CollectionOutcome<List<CollectionItemDto>>> GetItemsAsync(Guid id, int? limit, Profile? activeProfile, CancellationToken ct)
    {
        // A playlist page asks for the whole list (a long playlist is thousands of songs), so this read may go up to the most one list holds.
        var page = PagedRequest.From(null, limit, defaultLimit: 20, maxLimit: CollectionCatalogReadService.MaxPagedItems);
        var take = page.Limit;
        var allowedWorkIds = await display.LoadVisibleWorkIdsAsync(ct);
        var result = await catalogReadService.GetItemsAsync(id, activeProfile, take, ct, allowedWorkIds);
        if (!result.Found)
        {
            return CollectionOutcome.NotFound($"Collection '{id}' not found.");
        }

        if (result.Forbidden)
        {
            return CollectionOutcome.Forbid();
        }

        return result.Items;
    }

    /// <summary>Evaluates a set of rules without saving. <paramref name="resolveViewerProfileId"/> is asked only when the rules are not empty.</summary>
    public async Task<CollectionPreviewResponse> PreviewAsync(
        CollectionPreviewRequest body,
        Func<CancellationToken, Task<Guid?>> resolveViewerProfileId,
        CancellationToken ct)
    {
        var definition = body.RuleDefinition.ToDomain();
        if (definition.AllConditions.Count == 0)
        {
            return new CollectionPreviewResponse(0, []);
        }

        // A preview evaluates for the profile that is editing, and says so when the rules depend on the viewer.
        var viewerProfileId = await resolveViewerProfileId(ct);
        var usesPerProfileFields = CollectionRuleEvaluator.UsesPerProfileFields(definition);
        var viewerName = usesPerProfileFields && viewerProfileId is { } viewerId
            ? (await profileRepo.GetByIdAsync(viewerId, ct))?.DisplayName
            : null;

        var visibleWorkIds = await display.LoadVisibleWorkIdsAsync(ct);
        var matchedWorkIds = browseReadService.EvaluateRules(
            definition,
            body.SortField,
            body.SortDirection,
            0,
            body.Query,
            body.SecondarySortField,
            body.SecondarySortDirection,
            viewerProfileId)
            .Where(visibleWorkIds.Contains)
            .ToList();
        var displayWorkIds = await catalogReadService.GetDisplayWorkIdsAsync(matchedWorkIds, ct);
        var total = displayWorkIds.Count;
        var entityIds = displayWorkIds
            .Take(body.Limit > 0 ? body.Limit : 20)
            .ToList();

        var mediaTypeCounts = await mediaLookupReadService.CountMediaTypesAsync(displayWorkIds, ct);
        var resolved = await mediaLookupReadService.ResolveMetadataAsync(entityIds, ct);
        return new CollectionPreviewResponse(total, resolved)
        {
            MediaTypeCounts = mediaTypeCounts,
            UsesPerProfileFields = usesPerProfileFields,
            EvaluatedForProfileName = viewerName,
        };
    }
}
