using MediaEngine.Application.Collections;
using MediaEngine.Application.Display;
using MediaEngine.Application.ReadServices;
using MediaEngine.Contracts.Collections;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Services;
using MediaEngine.Storage;
using CollectionCreateRequest = MediaEngine.Contracts.Collections.CollectionCreateRequest;
using CollectionUpdateRequest = MediaEngine.Contracts.Collections.CollectionUpdateRequest;

namespace MediaEngine.Api.Services.Collections;

/// <summary>
/// Creates and updates a collection (rules, membership, ownership, audience, options and where it is shown). Who the caller is
/// is asked for through <c>resolveCaller</c> at the same point in each action as before, so the checks keep their order. Moved out
/// of <c>CollectionEndpoints</c> unchanged (health pass WP19).
/// </summary>
internal sealed class CollectionAuthoringService(
    ICollectionRepository collectionRepo,
    ICollectionPlacementRepository placementRepo,
    CollectionCatalogReadService catalogReadService,
    IDisplayProjectionReadService display,
    IVaultLibraryRepository vaultLibraries)
{
    private const string ShowOnMessage = "Show on can be: home, watch, read, listen.";

    public async Task<CollectionOutcome<CollectionCreatedResponse>> CreateAsync(
        CollectionCreateRequest body,
        Func<CancellationToken, Task<CollectionCaller>> resolveCaller,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body.Name))
        {
            return CollectionOutcome.BadRequest("Collection name is required.");
        }

        if (!CollectionLanePolicy.TryParseShowOn(body.ShowOn, out var showOnLocations))
        {
            return CollectionOutcome.BadRequest(ShowOnMessage);
        }

        var normalizedCollectionType = string.Equals(body.CollectionType, "Smart", StringComparison.OrdinalIgnoreCase)
            ? CollectionTypeNames.Playlist
            : body.CollectionType;
        if (!CollectionAccessPolicy.IsManagedCollectionType(normalizedCollectionType))
        {
            return CollectionOutcome.BadRequest($"Collection type '{body.CollectionType}' is reserved for browse-only system data.");
        }

        var isCuratedCollection = string.Equals(
            normalizedCollectionType,
            CollectionTypeNames.Custom,
            StringComparison.OrdinalIgnoreCase);
        var caller = await resolveCaller(ct);
        var activeProfile = caller.Profile;
        var requestedOwnerKind = AggregateStateSerializer.ParseContainerOwnerKind(body.OwnerKind);
        var requestedAudience = AggregateStateSerializer.ParseContainerAudience(body.Audience);
        if (activeProfile is null && requestedOwnerKind == ContainerOwnerKind.Profile)
        {
            return CollectionOutcome.BadRequest("An active profile is required to create a profile-owned collection.");
        }
        if (activeProfile is null && !caller.IsAdministrator)
        {
            return CollectionOutcome.Forbidden("An active profile is required to create a collection.");
        }

        // Everyone makes their own (audience Only me); only an administrator makes a Library collection or shares one.
        if (!caller.IsAdministrator
            && CollectionAccessPolicy.RequestsSharing(requestedOwnerKind, requestedAudience, body.Visibility))
        {
            return CollectionOutcome.Forbidden(CollectionAccessPolicy.SharingNeedsAdministratorMessage);
        }

        var definition = body.RuleDefinition.ToDomain();
        var ruleJson = definition.AllConditions.Count > 0
            ? System.Text.Json.JsonSerializer.Serialize(definition)
            : null;

        var ruleHash = definition.AllConditions.Count > 0
            ? CollectionRuleEvaluator.ComputeRuleHash(definition)
            : null;

        var membershipMode = string.Equals(body.CollectionType, "Smart", StringComparison.OrdinalIgnoreCase)
            ? ContainerMembershipMode.Smart
            : AggregateStateSerializer.ParseContainerMembershipMode(body.MembershipMode);
        if (membershipMode == ContainerMembershipMode.Smart && definition.AllConditions.Count == 0)
        {
            return CollectionOutcome.BadRequest("Smart membership requires at least one complete rule.");
        }
        var resolution = membershipMode == ContainerMembershipMode.Smart
            ? CollectionResolution.Query
            : CollectionResolution.Materialized;

        if (ruleHash is not null)
        {
            var duplicate = await collectionRepo.FindByRuleHashAsync(ruleHash, ct);
            if (duplicate is not null && duplicate.IsEnabled)
            {
                return CollectionOutcome.Conflict($"These rules already define '{duplicate.DisplayName ?? "an existing collection"}' ({duplicate.Id}).");
            }
        }

        if (resolution == CollectionResolution.Query && body.WorkIds.Count > 0)
        {
            return CollectionOutcome.BadRequest("Rule-driven collections cannot store direct item membership.");
        }

        var resolvedWorkIds = new List<Guid>();
        if (body.WorkIds.Count > 0)
        {
            foreach (var workId in body.WorkIds.Where(id => id != Guid.Empty).Distinct())
            {
                resolvedWorkIds.Add(await catalogReadService.ResolveMembershipWorkIdAsync(workId, ct));
            }
            resolvedWorkIds = resolvedWorkIds.Distinct().ToList();
            var allowedWorkIds = await display.LoadVisibleWorkIdsAsync(ct);
            if (resolvedWorkIds.Any(workId => !allowedWorkIds.Contains(workId)))
            {
                return CollectionOutcome.Forbidden("One or more requested works are outside the caller's available libraries.");
            }

            if (await CollectionVaultGuard.RefusesAsync(
                    requestedOwnerKind, requestedAudience, resolvedWorkIds, vaultLibraries, ct))
            {
                return CollectionOutcome.Forbidden(CollectionVaultGuard.Message);
            }
        }

        // A manually curated collection is never created empty: its items arrive with the create call.
        if (isCuratedCollection && resolution == CollectionResolution.Materialized && resolvedWorkIds.Count == 0)
        {
            return CollectionOutcome.BadRequest("A collection needs at least one item. Choose something to add before saving.");
        }

        var collection = new Collection
        {
            Id = Guid.NewGuid(),
            DisplayName = body.Name,
            Description = body.Description,
            IconName = body.IconName,
            IsEnabled = true,
            RuleJson = ruleJson,
            RuleHash = ruleHash,
            SortField = body.SortField,
            SecondarySortField = body.SecondarySortField,
            SecondarySortDirection = string.IsNullOrWhiteSpace(body.SecondarySortField)
                || string.IsNullOrWhiteSpace(body.SecondarySortDirection)
                ? null
                : AggregateStateSerializer.ParseCollectionSortDirection(body.SecondarySortDirection),
            CreatedAt = DateTimeOffset.UtcNow,
            MembershipMode = membershipMode,
            PrimaryArea = string.Equals(normalizedCollectionType, CollectionTypeNames.Playlist, StringComparison.OrdinalIgnoreCase)
                ? CollectionPrimaryArea.Listen
                : AggregateStateSerializer.ParseCollectionPrimaryArea(body.PrimaryArea),
            OwnerKind = requestedOwnerKind,
            Audience = requestedAudience,
        };
        collection.RestoreDefinition(
            AggregateStateSerializer.ParseCollectionType(normalizedCollectionType),
            CollectionScope.Library,
            resolution,
            CollectionMatchMode.All,
            AggregateStateSerializer.ParseCollectionSortDirection(body.SortDirection),
            CollectionUniverseStatus.Unknown);
        if (CollectionOptionsPolicy.TryApplyRequested(
                collection, body.MinItems, body.MaxItems, body.SeasonFrom, body.SeasonTo) is { } optionsError)
        {
            return CollectionOutcome.BadRequest(optionsError);
        }
        CollectionAccessPolicy.ApplyOwnership(collection, activeProfile?.Id);
        var selectedAudienceProfileIds = collection.OwnerKind == ContainerOwnerKind.Profile
            && collection.Audience == ContainerAudience.SelectedProfiles
                ? body.SelectedProfileIds
                    .Where(id => id != Guid.Empty && (activeProfile is null || id != activeProfile.Id))
                    .Distinct()
                    .ToList()
                : [];
        if (collection.Audience == ContainerAudience.SelectedProfiles && selectedAudienceProfileIds.Count == 0)
        {
            return CollectionOutcome.BadRequest("Choose at least one other profile for the selected-profile audience.");
        }
        collection.ReplaceAudienceProfiles(selectedAudienceProfileIds);

        var initialItems = resolvedWorkIds
            .Select((workId, index) => new CollectionItem
            {
                Id = Guid.NewGuid(),
                CollectionId = collection.Id,
                WorkId = workId,
                SortOrder = index + 1,
                AddedAt = DateTimeOffset.UtcNow,
            })
            .ToList();

        if (body.Positions is { } positions)
        {
            if (collection.CollectionType != CollectionType.Custom || !CollectionPositions.IsValid(positions))
            {
                return CollectionOutcome.BadRequest("Invalid collection positions.");
            }

            collection.PositionsJson = positions.Length == 0 ? null : System.Text.Json.JsonSerializer.Serialize(positions);
        }

        await collectionRepo.CreateManagedCollectionAsync(collection, initialItems, ct);
        await collectionRepo.ReplaceAudienceProfileIdsAsync(collection.Id, selectedAudienceProfileIds, ct);

        // Create placements
        if (body.Placements is { Count: > 0 })
        {
            foreach (var p in body.Placements)
            {
                await placementRepo.UpsertAsync(new CollectionPlacement
                {
                    Id = Guid.NewGuid(),
                    CollectionId = collection.Id,
                    Location = p.Location,
                    Position = p.Position,
                    DisplayLimit = p.DisplayLimit,
                    DisplayMode = p.DisplayMode,
                    IsVisible = true,
                    CreatedAt = DateTimeOffset.UtcNow,
                }, ct);
            }
        }

        if (showOnLocations.Count > 0)
        {
            await placementRepo.SyncSharedLocationsAsync(
                collection.Id, showOnLocations, CollectionLanePolicy.Locations, CollectionLanePolicy.LaneItemLimit, ct);
            CollectionLanePolicy.MarkChanged();
        }

        return new CollectionCreatedResponse(collection.Id, collection.DisplayName);
    }

    public async Task<CollectionOutcome<CollectionDone>> UpdateAsync(
        Guid id,
        CollectionUpdateRequest body,
        Func<CancellationToken, Task<CollectionCaller>> resolveCaller,
        CancellationToken ct)
    {
        if (!CollectionLanePolicy.TryParseShowOn(body.ShowOn, out var showOnLocations))
        {
            return CollectionOutcome.BadRequest(ShowOnMessage);
        }

        var caller = await resolveCaller(ct);
        var activeProfile = caller.Profile;
        var collection = await collectionRepo.GetByIdAsync(id, ct);
        if (collection is null)
        {
            return CollectionOutcome.NotFound($"Collection '{id}' not found.");
        }

        if (!CollectionAccessPolicy.IsManagedCollectionType(collection.CollectionType))
        {
            return CollectionOutcome.BadRequest($"Collection type '{collection.CollectionType}' is browse-only and cannot be edited here.");
        }

        if (!CollectionAccessPolicy.CanEdit(collection, activeProfile, caller.IsAdministrator))
        {
            return CollectionOutcome.Forbidden("The active profile cannot edit this collection.");
        }

        // A non-administrator keeps what they own to themselves: no Library ownership, no Selected profiles, no sharing.
        if (!caller.IsAdministrator
            && CollectionAccessPolicy.RequestsSharing(
                string.IsNullOrWhiteSpace(body.OwnerKind)
                    ? collection.OwnerKind
                    : AggregateStateSerializer.ParseContainerOwnerKind(body.OwnerKind),
                string.IsNullOrWhiteSpace(body.Audience)
                    ? collection.Audience
                    : AggregateStateSerializer.ParseContainerAudience(body.Audience),
                body.Visibility))
        {
            return CollectionOutcome.Forbidden(CollectionAccessPolicy.SharingNeedsAdministratorMessage);
        }

        if (body.Name is not null)
        {
            collection.DisplayName = body.Name;
        }

        if (body.Description is not null)
        {
            collection.Description = body.Description;
        }

        if (body.IconName is not null)
        {
            collection.IconName = body.IconName;
        }

        if (!string.IsNullOrWhiteSpace(body.MembershipMode))
        {
            collection.MembershipMode = AggregateStateSerializer.ParseContainerMembershipMode(body.MembershipMode);
        }
        if (!string.IsNullOrWhiteSpace(body.PrimaryArea) && collection.CollectionType != CollectionType.Playlist)
        {
            collection.PrimaryArea = AggregateStateSerializer.ParseCollectionPrimaryArea(body.PrimaryArea);
        }
        if (!string.IsNullOrWhiteSpace(body.OwnerKind))
        {
            collection.OwnerKind = AggregateStateSerializer.ParseContainerOwnerKind(body.OwnerKind);
        }
        if (!string.IsNullOrWhiteSpace(body.Audience))
        {
            collection.Audience = AggregateStateSerializer.ParseContainerAudience(body.Audience);
        }

        if (collection.OwnerKind == ContainerOwnerKind.Profile && activeProfile is null)
        {
            return CollectionOutcome.BadRequest("An active profile is required to own this collection.");
        }

        if (body.Positions is { } positions)
        {
            if (collection.CollectionType != CollectionType.Custom || !CollectionPositions.IsValid(positions))
            {
                return CollectionOutcome.BadRequest("Invalid collection positions.");
            }

            collection.PositionsJson = positions.Length == 0 ? null : System.Text.Json.JsonSerializer.Serialize(positions);
        }

        if (body.SortField is not null)
        {
            collection.SortField = body.SortField;
        }

        if (body.SortDirection is not null)
        {
            collection.ChangeRuleOrdering(
                collection.MatchMode,
                AggregateStateSerializer.ParseCollectionSortDirection(body.SortDirection));
        }

        collection.SecondarySortField = string.IsNullOrWhiteSpace(body.SecondarySortField)
            ? null
            : body.SecondarySortField;
        collection.SecondarySortDirection = collection.SecondarySortField is null
            || string.IsNullOrWhiteSpace(body.SecondarySortDirection)
            ? null
            : AggregateStateSerializer.ParseCollectionSortDirection(body.SecondarySortDirection);

        if (body.IsEnabled.HasValue)
        {
            collection.IsEnabled = body.IsEnabled.Value;
        }

        if (body.IsFeatured.HasValue)
        {
            collection.IsFeatured = body.IsFeatured.Value;
        }

        if (CollectionOptionsPolicy.TryApplyRequested(
                collection, body.MinItems, body.MaxItems, body.SeasonFrom, body.SeasonTo) is { } optionsError)
        {
            return CollectionOutcome.BadRequest(optionsError);
        }

        if (collection.CollectionType == CollectionType.Custom)
        {
            CollectionAccessPolicy.ApplyVisibility(
                collection,
                CollectionAccessPolicy.SharedVisibility,
                activeProfile?.Id);
        }
        else if (!string.IsNullOrWhiteSpace(body.Visibility))
        {
            var normalizedVisibility = CollectionAccessPolicy.NormalizeVisibility(body.Visibility);
            if (string.Equals(normalizedVisibility, CollectionAccessPolicy.SharedVisibility, StringComparison.OrdinalIgnoreCase)
                && !CollectionAccessPolicy.CanManageSharedCollections(caller.IsAdministrator))
            {
                return CollectionOutcome.Forbidden("The active profile cannot publish shared collections.");
            }

            CollectionAccessPolicy.ApplyVisibility(collection, normalizedVisibility, activeProfile?.Id);
        }

        if (body.RuleDefinition is not null)
        {
            var definition = body.RuleDefinition.ToDomain();
            if (definition.AllConditions.Count > 0)
            {
                collection.RuleJson = System.Text.Json.JsonSerializer.Serialize(definition);
                collection.RuleHash = CollectionRuleEvaluator.ComputeRuleHash(definition);
                var duplicate = await collectionRepo.FindByRuleHashAsync(collection.RuleHash, ct);
                if (duplicate is not null && duplicate.Id != collection.Id && duplicate.IsEnabled)
                {
                    return CollectionOutcome.Conflict($"These rules already define '{duplicate.DisplayName ?? "an existing collection"}' ({duplicate.Id}).");
                }

                collection.ChangeResolution(CollectionResolution.Query);
                collection.MembershipMode = ContainerMembershipMode.Smart;
            }
            else
            {
                collection.RuleJson = null;
                collection.RuleHash = null;
                collection.ChangeResolution(CollectionResolution.Materialized);
                collection.MembershipMode = ContainerMembershipMode.Manual;
            }
        }

        if (collection.MembershipMode == ContainerMembershipMode.Smart && string.IsNullOrWhiteSpace(collection.RuleJson))
        {
            return CollectionOutcome.BadRequest("Smart membership requires at least one complete rule.");
        }

        CollectionAccessPolicy.ApplyOwnership(collection, activeProfile?.Id);

        var selectedAudienceProfileIds = collection.OwnerKind == ContainerOwnerKind.Profile
            && collection.Audience == ContainerAudience.SelectedProfiles
                ? (body.SelectedProfileIds ?? collection.AudienceProfileIds)
                    .Where(id => id != Guid.Empty && (activeProfile is null || id != activeProfile.Id))
                    .Distinct()
                    .ToList()
                : [];
        if (collection.Audience == ContainerAudience.SelectedProfiles && selectedAudienceProfileIds.Count == 0)
        {
            return CollectionOutcome.BadRequest("Choose at least one other profile for the selected-profile audience.");
        }
        collection.ReplaceAudienceProfiles(selectedAudienceProfileIds);

        // Works that arrive with the save (a rule-driven collection switched to manual brings its staged items).
        var resolvedWorkIds = new List<Guid>();
        if (body.WorkIds is { Count: > 0 })
        {
            if (collection.Resolution != CollectionResolution.Materialized)
            {
                return CollectionOutcome.BadRequest("Rule-driven collections cannot store direct item membership.");
            }

            foreach (var workId in body.WorkIds.Where(candidate => candidate != Guid.Empty).Distinct())
            {
                resolvedWorkIds.Add(await catalogReadService.ResolveMembershipWorkIdAsync(workId, ct));
            }
            resolvedWorkIds = resolvedWorkIds.Distinct().ToList();
            var allowedWorkIds = await display.LoadVisibleWorkIdsAsync(ct);
            if (resolvedWorkIds.Any(workId => !allowedWorkIds.Contains(workId)))
            {
                return CollectionOutcome.Forbidden("One or more requested works are outside the caller's available libraries.");
            }

            if (await CollectionVaultGuard.RefusesAsync(
                    collection.OwnerKind, collection.Audience, resolvedWorkIds, vaultLibraries, ct))
            {
                return CollectionOutcome.Forbidden(CollectionVaultGuard.Message);
            }
        }

        var addedItems = resolvedWorkIds
            .Select((workId, index) => new CollectionItem
            {
                Id = Guid.NewGuid(),
                CollectionId = id,
                WorkId = workId,
                SortOrder = index + 1,
                AddedAt = DateTimeOffset.UtcNow,
            })
            .ToList();

        // The membership change and its items are saved together. An update must not leave a manually curated
        // collection without a member (for example by switching a rule-driven collection to manual membership
        // before anything has been added); a personal-media source counts as a member.
        collection.ModifiedAt = DateTimeOffset.UtcNow;
        if (!await collectionRepo.UpdateManagedCollectionAsync(
                collection, addedItems, CollectionAccessPolicy.IsCuratedCollection(collection), ct))
        {
            return CollectionOutcome.Conflict(CollectionAccessPolicy.CuratedCollectionNeedsItemMessage);
        }

        await collectionRepo.ReplaceAudienceProfileIdsAsync(collection.Id, selectedAudienceProfileIds, ct);

        // Absent leaves the lanes alone; a list (even an empty one) is the new set of places this collection is shown as a lane.
        if (body.ShowOn is not null)
        {
            await placementRepo.SyncSharedLocationsAsync(
                collection.Id, showOnLocations, CollectionLanePolicy.Locations, CollectionLanePolicy.LaneItemLimit, ct);
            CollectionLanePolicy.MarkChanged();
        }

        return new CollectionDone();
    }
}
