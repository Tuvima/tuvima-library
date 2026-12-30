using MediaEngine.Application.Canonical;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Items;
using MediaEngine.Contracts.Matching;
using MediaEngine.Contracts.Realtime;
using MediaEngine.Contracts.Review;
using MediaEngine.Domain;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Providers.Services;
using MediaEngine.Providers.Workers;
using MediaEngine.Storage.Contracts;
using static MediaEngine.Application.Canonical.CanonicalTargetPolicies;
using static MediaEngine.Application.ItemCanonical.ItemCanonicalLinkStates;

namespace MediaEngine.Application.ItemCanonical;

/// <summary>
/// Saves a chosen canonical candidate for one field group: user-locked claims and canonical values, bridge ids, the Wikidata link
/// state and the follow-up hydration. Moved out of <c>ItemCanonicalEndpoints</c> unchanged (health pass WP19 file 3).
/// </summary>
internal sealed class ItemCanonicalApplyService(
    IMetadataClaimRepository claimRepo,
    ICanonicalValueRepository canonicalRepo,
    IBridgeIdRepository bridgeIdRepo,
    ISystemActivityRepository activityRepo,
    IFileWriteQueue fileWrites,
    IEventPublisher publisher,
    ICollectionRepository collectionRepo,
    IWorkRepository workRepo,
    IHydrationPipelineService pipeline,
    TimelineRecorder timeline,
    IItemCanonicalRepository itemCanonicalData,
    ILibraryHealthRepository health,
    CanonicalCandidateBuilder candidateBuilder,
    IHierarchyAlignmentService hierarchyAlignment,
    ILoggerFactory loggerFactory)
{
    public Task<HealthReview> ReviewHealthAsync(int page, int historyPage, CancellationToken ct) =>
        health.ReviewAsync(page, historyPage, ct);

    public Task<IReadOnlyList<HealthReceipt>> RepairAsync(HealthBatch batch, CancellationToken ct) =>
        PublishRepairsAsync(health.ApplyAsync(batch, ct));

    public Task<IReadOnlyList<HealthReceipt>> UndoRepairsAsync(HealthUndo undo, CancellationToken ct) =>
        PublishRepairsAsync(health.UndoAsync(undo, ct));

    private async Task<IReadOnlyList<HealthReceipt>> PublishRepairsAsync(Task<IReadOnlyList<HealthReceipt>> commit)
    {
        var receipts = await commit;
        foreach (var item in receipts.GroupBy(r => r.EntityId))
        {
            // The catalog is already committed. A failed notification must not invite a second save.
            try
            {
                await publisher.PublishAsync(SignalREvents.MetadataHarvested,
                    new MetadataHarvestedEvent(item.Key, "user_manual", item.Select(r => r.Key).ToArray()),
                    CancellationToken.None);
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger<ItemCanonicalApplyService>()
                    .LogWarning(ex, "Could not notify clients of a committed Library Health change");
            }
        }
        return receipts;
    }

    public async Task<ItemCanonicalOutcome<ItemCanonicalApplyResponseDto>> ApplyAsync(Guid entityId, ItemCanonicalApplyRequestDto request, CancellationToken ct)
    {
        var context = await itemCanonicalData.ResolveWorkAssetContextAsync(entityId, ct);
        if (context is null)
        {
            return ItemCanonicalOutcome.NotFound($"No current media asset or work target found for {entityId}.");
        }

        var policy = ResolveTargetPolicy(context.MediaType, request.TargetKind, request.TargetFieldGroup);
        if (policy is null)
        {
            return ItemCanonicalOutcome.BadRequest($"Unsupported target field group '{request.TargetFieldGroup}' for media type '{context.MediaType}'.");
        }

        var now = DateTimeOffset.UtcNow;
        var selectedSuggested = request.AcceptedSuggestedKeys
            .Where(key => request.SuggestedFields.ContainsKey(key))
            .ToDictionary(key => key, key => request.SuggestedFields[key], StringComparer.OrdinalIgnoreCase);
        var selectedFields = request.RequiredFields
            .Concat(selectedSuggested)
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);

        if (selectedFields.Count == 0 && request.BridgeIds.Count == 0 && request.QidFields.Count == 0)
        {
            return ItemCanonicalOutcome.BadRequest("No canonical data was selected to apply.");
        }

        var claims = new List<MetadataClaim>();
        var canonicals = new List<CanonicalValue>();
        var lineage = await workRepo.GetLineageByAssetAsync(context.AssetId, ct);
        var alignmentEntityId = await itemCanonicalData.ResolveWorkIdForAssetAsync(context.AssetId, ct) ?? context.AssetId;
        var hierarchyRequest = BuildHierarchyAlignmentRequest(policy, selectedFields, request);
        var hierarchyImpact = hierarchyRequest is null
            ? null
            : await hierarchyAlignment.PreviewAsync(alignmentEntityId, hierarchyRequest, ct);
        if (hierarchyImpact is { CanApply: false }
            && string.Equals(hierarchyImpact.Action, "conflict", StringComparison.OrdinalIgnoreCase))
        {
            return ItemCanonicalOutcome.Conflict(hierarchyImpact.ConflictMessage ?? "The requested hierarchy position is already occupied.");
        }

        foreach (var (key, value) in selectedFields.Concat(request.QidFields))
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            var targetId = ResolveScopedTarget(context.AssetId, lineage, key);
            claims.Add(new MetadataClaim
            {
                Id = Guid.NewGuid(),
                EntityId = targetId,
                ProviderId = WellKnownProviders.UserManual,
                ClaimKey = key,
                ClaimValue = value,
                ClaimedAt = now,
                Confidence = 1.0,
                IsUserLocked = true,
            });

            canonicals.Add(new CanonicalValue
            {
                EntityId = targetId,
                Key = key,
                Value = value,
                LastScoredAt = now,
                IsConflicted = false,
                NeedsReview = false,
                WinningProviderId = WellKnownProviders.UserManual,
            });
        }

        if (claims.Count > 0)
        {
            await claimRepo.InsertBatchAsync(claims, ct);
        }

        if (canonicals.Count > 0)
        {
            await canonicalRepo.UpsertBatchAsync(canonicals, ct);
        }

        var clearedIds = await candidateBuilder.ClearStaleIdsAsync(context.AssetId, lineage, policy, request, ct);

        if (request.BridgeIds.Count > 0)
        {
            var bridgeEntries = request.BridgeIds
                .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                .Select(kv => new BridgeIdEntry
                {
                    EntityId = ResolveScopedTarget(context.AssetId, lineage, kv.Key),
                    IdType = kv.Key,
                    IdValue = kv.Value,
                    ProviderId = WellKnownProviders.UserManual.ToString(),
                    CreatedAt = now,
                })
                .ToList();

            await bridgeIdRepo.UpsertBatchAsync(bridgeEntries, ct);

            var bridgeClaims = bridgeEntries.Select(entry => new MetadataClaim
            {
                Id = Guid.NewGuid(),
                EntityId = entry.EntityId,
                ProviderId = WellKnownProviders.UserManual,
                ClaimKey = entry.IdType,
                ClaimValue = entry.IdValue,
                ClaimedAt = now,
                Confidence = 1.0,
                IsUserLocked = true,
            }).ToList();
            var bridgeCanonicals = bridgeEntries.Select(entry => new CanonicalValue
            {
                EntityId = entry.EntityId,
                Key = entry.IdType,
                Value = entry.IdValue,
                LastScoredAt = now,
                IsConflicted = false,
                NeedsReview = false,
                WinningProviderId = WellKnownProviders.UserManual,
            }).ToList();

            await claimRepo.InsertBatchAsync(bridgeClaims, ct);
            await canonicalRepo.UpsertBatchAsync(bridgeCanonicals, ct);
        }

        if (request.QidFields.TryGetValue(BridgeIdKeys.WikidataQid, out var globalQid) && !string.IsNullOrWhiteSpace(globalQid))
        {
            var qidTargetId = ResolveScopedTarget(context.AssetId, lineage, BridgeIdKeys.WikidataQid);
            await itemCanonicalData.UpdateWorkIdentityAsync(qidTargetId, globalQid, ct);
            await collectionRepo.UpdateWorkWikidataMatchStateAsync(qidTargetId, WorkWikidataStatus.UserConfirmed, WorkWikidataMatchSource.User, true, globalQid, ct: ct);

            await pipeline.EnqueueAsync(new HarvestRequest
            {
                EntityId = context.AssetId,
                EntityType = EntityType.MediaAsset,
                MediaType = MediaTypeParser.Parse(context.MediaType),
                Hints = selectedFields,
                PreResolvedQid = globalQid,
                IsUserResolution = true,
                SuppressReviewCreation = true,
            }, ct);
        }
        else if (string.Equals(NormalizeLinkState(request.LinkState), "provider_only", StringComparison.Ordinal))
        {
            await collectionRepo.UpdateWorkWikidataMatchStateAsync(
                ResolveScopedTarget(context.AssetId, lineage, BridgeIdKeys.WikidataQid),
                WorkWikidataStatus.ProviderOnly,
                WorkWikidataMatchSource.Retail,
                false,
                ct: ct);

            if (request.BridgeIds.Count > 0)
            {
                await timeline.RecordRetailMatchedAsync(
                    context.AssetId,
                    request.ProviderName ?? WellKnownProviders.UserManual.ToString(),
                    Math.Max(1, selectedFields.Count + request.BridgeIds.Count),
                    ct: ct);

                await pipeline.EnqueueAsync(new HarvestRequest
                {
                    EntityId = context.AssetId,
                    EntityType = EntityType.MediaAsset,
                    MediaType = MediaTypeParser.Parse(context.MediaType),
                    Hints = selectedFields,
                    SkipRetailStage = true,
                    IsUserResolution = true,
                }, ct);
            }
        }

        await activityRepo.LogAsync(new SystemActivityEntry
        {
            OccurredAt = now,
            ActionType = SystemActionType.MetadataManualOverride,
            EntityId = entityId,
            EntityType = "Work",
            CollectionName = context.WorkTitle,
            Detail = $"Applied canonical {policy.TargetFieldGroup} selection ({NormalizeLinkState(request.LinkState)}) with {selectedFields.Count} field(s).",
        }, ct);

        await publisher.PublishAsync(
            SignalREvents.MetadataHarvested,
            new MetadataHarvestedEvent(
                entityId,
                "user_manual",
                selectedFields.Keys
                    .Concat(request.QidFields.Keys)
                    .Concat(request.BridgeIds.Keys)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray()),
            ct);

        try
        {
            await fileWrites.EnqueueAssetAsync(context.AssetId, "item_canonical_apply", ct);
        }
        catch (Exception ex)
        {
            loggerFactory
                .CreateLogger("MediaEngine.Api.Endpoints.ItemCanonicalEndpoints")
                .LogWarning(ex, "Write-back failed after applying canonical candidate for {EntityId}.", entityId);
        }


        return new ItemCanonicalApplyResponseDto
        {
            EntityId = entityId,
            LinkState = NormalizeLinkState(request.LinkState),
            LinkStatusLabel = GetLinkStatusLabel(request.LinkState),
            FieldsApplied = selectedFields.Count,
            IdsCleared = clearedIds.ToList(),
            Message = $"Applied canonical {policy.TargetFieldGroup} fields.",
            HierarchyChanged = false,
            SelectedEntityId = hierarchyImpact?.SelectedEntityId ?? context.AssetId,
            TargetRootEntityId = hierarchyImpact?.TargetRootEntityId ?? lineage?.TargetForParentScope ?? context.AssetId,
            TargetParentEntityId = hierarchyImpact?.TargetParentEntityId,
            PreviousPath = hierarchyImpact?.CurrentPath,
            TargetPath = hierarchyImpact?.TargetPath,
        };
    }
}
