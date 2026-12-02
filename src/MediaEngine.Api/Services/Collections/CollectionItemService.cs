using MediaEngine.Api.Models;
using MediaEngine.Api.Services.Display;
using MediaEngine.Api.Services.ReadServices;
using MediaEngine.Application.Collections;
using MediaEngine.Application.Display;
using MediaEngine.Application.ReadServices;
using MediaEngine.Contracts.Collections;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;

namespace MediaEngine.Api.Services.Collections;

/// <summary>
/// Adds works to, and removes an item from, a saved or manual collection. The connection point settles who the caller is; this
/// service holds the checks and the writes. Moved out of <c>CollectionEndpoints</c> unchanged (health pass WP19).
/// </summary>
internal sealed class CollectionItemService(
    ICollectionRepository collectionRepo,
    IPlaylistRepository playlistRepo,
    CollectionCatalogReadService catalogReadService,
    IDisplayProjectionReadService display,
    IVaultLibraryRepository vaultLibraries)
{
    public async Task<CollectionOutcome<CollectionItemsAddedResponse>> AddAsync(
        Guid id,
        CollectionItemAddRequest body,
        CollectionCaller caller,
        CancellationToken ct)
    {
        var activeProfile = caller.Profile;
        var collection = await collectionRepo.GetByIdAsync(id, ct);
        if (collection is null)
        {
            return CollectionOutcome.NotFound($"Collection '{id}' not found.");
        }

        if (!CollectionAccessPolicy.CanEdit(collection, activeProfile, caller.IsAdministrator))
        {
            return CollectionOutcome.Forbidden("The active profile cannot edit this collection.");
        }

        if (!CollectionAccessPolicy.IsManagedCollectionType(collection.CollectionType)
            || collection.Resolution != CollectionResolution.Materialized)
        {
            return CollectionOutcome.BadRequest("Only saved/manual collections support direct item membership.");
        }

        // One work (work_id) or many (work_ids) go through the same path, in the order sent.
        var requestedWorkIds = body.WorkIds.Prepend(body.WorkId).Where(workId => workId != Guid.Empty).Distinct().ToList();
        if (requestedWorkIds.Count == 0)
        {
            return CollectionOutcome.BadRequest("work_id or work_ids is required.");
        }

        var collectionWorkIds = new List<Guid>(requestedWorkIds.Count);
        foreach (var requestedWorkId in requestedWorkIds)
        {
            collectionWorkIds.Add(await catalogReadService.ResolveMembershipWorkIdAsync(requestedWorkId, ct));
        }

        collectionWorkIds = collectionWorkIds.Distinct().ToList();
        var allowedWorkIds = await display.LoadVisibleWorkIdsAsync(ct);
        if (collectionWorkIds.Any(workId => !allowedWorkIds.Contains(workId)))
        {
            return CollectionOutcome.Forbidden("The requested work is outside the caller's available libraries.");
        }
        if (await CollectionVaultGuard.RefusesAsync(
                collection.OwnerKind, collection.Audience, collectionWorkIds, vaultLibraries, ct))
        {
            return CollectionOutcome.Forbidden(CollectionVaultGuard.Message);
        }

        // The duplicate check and the append happen in SQL over the whole collection, so a long playlist is checked in full.
        var result = await playlistRepo.AddWorksAsync(id, collectionWorkIds, ct);
        return new CollectionItemsAddedResponse(result.Added, result.AlreadyThere);
    }

    public async Task<CollectionOutcome<CollectionDone>> RemoveAsync(Guid id, Guid itemId, CollectionCaller caller, CancellationToken ct)
    {
        var activeProfile = caller.Profile;
        var collection = await collectionRepo.GetByIdAsync(id, ct);
        if (collection is null)
        {
            return CollectionOutcome.NotFound($"Collection '{id}' not found.");
        }

        if (!CollectionAccessPolicy.CanEdit(collection, activeProfile, caller.IsAdministrator))
        {
            return CollectionOutcome.Forbid();
        }

        if (!CollectionAccessPolicy.IsManagedCollectionType(collection.CollectionType)
            || collection.Resolution != CollectionResolution.Materialized)
        {
            return CollectionOutcome.BadRequest("Only saved/manual collections support direct item membership.");
        }

        var existingItems = await collectionRepo.GetCollectionItemsAsync(id, 1000, ct);
        if (!existingItems.Any(item => item.Id == itemId))
        {
            return CollectionOutcome.NotFound($"Item '{itemId}' not found in collection '{id}'.");
        }

        if (CollectionAccessPolicy.IsCuratedCollection(collection))
        {
            // A curated collection keeps at least one member (a library item or an attached personal-media
            // source); the repository checks and deletes in one write so two removals cannot both pass.
            return await collectionRepo.RemoveCollectionItemUnlessLastMemberAsync(id, itemId, ct)
                ? new CollectionDone()
                : CollectionOutcome.Conflict(CollectionAccessPolicy.CuratedCollectionNeedsItemMessage);
        }

        await collectionRepo.RemoveCollectionItemAsync(itemId, ct);
        return new CollectionDone();
    }
}
