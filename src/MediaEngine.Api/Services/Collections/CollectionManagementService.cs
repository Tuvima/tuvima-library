using MediaEngine.Api.Models;
using MediaEngine.Application.Collections;
using MediaEngine.Contracts.Collections;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Storage;
using PlacementRequest = MediaEngine.Contracts.Collections.CollectionPlacementRequest;

namespace MediaEngine.Api.Services.Collections;

/// <summary>
/// Changes one existing collection: its display overrides, enabled and featured state, its removal (a soft delete) and its
/// placements. Moved out of <c>CollectionEndpoints</c> unchanged (health pass WP19).
/// </summary>
internal sealed class CollectionManagementService(
    ICollectionRepository collectionRepo,
    ICollectionPlacementRepository placementRepo,
    CollectionDisplayOverrideRepository overrides,
    ISystemActivityRepository activity)
{
    /// <summary>Saves the title and description a person set for a collection. <paramref name="resolveProfile"/> is asked after the collection is found, as before.</summary>
    public async Task<CollectionOutcome<CollectionDone>> SaveDisplayOverridesAsync(
        Guid id,
        MediaEngine.Contracts.Items.ItemDisplayOverridesRequest body,
        Func<CancellationToken, Task<Profile?>> resolveProfile,
        CancellationToken ct)
    {
        var collection = await collectionRepo.GetByIdAsync(id, ct);
        if (collection is null)
        {
            return CollectionOutcome.NotFound($"Collection '{id}' not found.");
        }
        var profile = await resolveProfile(ct);
        if (!CollectionAccessPolicy.CanAccess(collection, profile))
        {
            return CollectionOutcome.Forbidden("The active profile cannot access this collection.");
        }
        if (collection.CollectionType is CollectionType.Series or CollectionType.ContentGroup)
        {
            // A Series is a grouping that comes from its members' matches and is never edited (universal editor v5 D7).
            return CollectionOutcome.BadRequest(MediaEngine.Api.Services.EditSession.EditSessionReasons.SeriesIsReadOnly);
        }
        if (body.Fields.Count == 0 || body.Fields.Keys.Any(key => key is not ("title" or "description")))
        {
            return CollectionOutcome.BadRequest("Collection overrides support title and description only.");
        }
        if (!await overrides.SaveAsync(id, body.Fields, ct))
        {
            return CollectionOutcome.NotFound($"Collection '{id}' not found.");
        }
        await activity.LogAsync(new SystemActivityEntry
        {
            OccurredAt = DateTimeOffset.UtcNow,
            ActionType = SystemActionType.MetadataManualOverride,
            EntityId = id,
            EntityType = "Collection",
            Detail = "Saved collection display overrides.",
        }, ct);
        return new CollectionDone();
    }

    public async Task<CollectionOutcome<CollectionDone>> SetEnabledAsync(Guid id, bool enabled, CollectionCaller caller, CancellationToken ct)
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

        await collectionRepo.UpdateCollectionEnabledAsync(id, enabled, ct);
        return new CollectionDone();
    }

    public async Task<CollectionOutcome<CollectionDone>> SetFeaturedAsync(Guid id, bool featured, CollectionCaller caller, CancellationToken ct)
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

        await collectionRepo.UpdateCollectionFeaturedAsync(id, featured, ct);
        return new CollectionDone();
    }

    public async Task<CollectionOutcome<CollectionDone>> DeleteAsync(Guid id, CollectionCaller caller, CancellationToken ct)
    {
        var activeProfile = caller.Profile;
        var collection = await collectionRepo.GetByIdAsync(id, ct);
        if (collection is null)
        {
            return CollectionOutcome.NotFound($"Collection '{id}' not found.");
        }

        if (!CollectionAccessPolicy.IsManagedCollectionType(collection.CollectionType))
        {
            return CollectionOutcome.BadRequest($"Collection type '{collection.CollectionType}' is browse-only and cannot be deleted here.");
        }

        if (collection.CollectionType == CollectionType.System)
        {
            return CollectionOutcome.BadRequest("System collections cannot be deleted.");
        }

        if (!CollectionAccessPolicy.CanEdit(collection, activeProfile, caller.IsAdministrator))
        {
            return CollectionOutcome.Forbid();
        }

        await collectionRepo.UpdateCollectionEnabledAsync(id, false, ct);
        return new CollectionDone();
    }

    public async Task<IEnumerable<CollectionPlacementSummary>> GetPlacementsAsync(Guid id, CancellationToken ct)
    {
        var placements = await placementRepo.GetByCollectionIdAsync(id, ct);
        return placements.Select(p => new CollectionPlacementSummary(
            p.Id,
            p.Location,
            p.Position,
            p.DisplayLimit,
            p.DisplayMode,
            p.IsVisible));
    }

    public async Task<CollectionOutcome<CollectionDone>> ReplacePlacementsAsync(
        Guid id,
        List<PlacementRequest> body,
        CollectionCaller caller,
        CancellationToken ct)
    {
        var collection = await collectionRepo.GetByIdAsync(id, ct);
        if (collection is null)
        {
            return CollectionOutcome.NotFound($"Collection '{id}' not found.");
        }

        // A profile places only its own collection, and a non-administrator's is always private, so its lane shows to them alone.
        if (!CollectionAccessPolicy.CanEdit(collection, caller.Profile, caller.IsAdministrator))
        {
            return CollectionOutcome.Forbidden("The active profile cannot edit this collection.");
        }

        await placementRepo.DeleteByCollectionIdAsync(id, ct);
        foreach (var p in body)
        {
            await placementRepo.UpsertAsync(new CollectionPlacement
            {
                Id = Guid.NewGuid(),
                CollectionId = id,
                Location = p.Location,
                Position = p.Position,
                DisplayLimit = p.DisplayLimit,
                DisplayMode = p.DisplayMode,
                IsVisible = true,
                CreatedAt = DateTimeOffset.UtcNow,
            }, ct);
        }

        CollectionLanePolicy.MarkChanged();
        return new CollectionDone();
    }
}
