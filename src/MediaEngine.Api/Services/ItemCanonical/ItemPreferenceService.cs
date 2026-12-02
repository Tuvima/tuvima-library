using MediaEngine.Api.Services.Canonical;
using MediaEngine.Contracts.Items;
using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Services;
using MediaEngine.Storage.Contracts;
using static MediaEngine.Api.Services.Canonical.CanonicalTargetPolicies;

namespace MediaEngine.Api.Services.ItemCanonical;

/// <summary>
/// Saves what a person says about an item: their preferred field values, and whether a video (or its series) is marked Explicit. Each
/// is a user-locked claim the cascade never overrides. Moved out of <c>ItemCanonicalEndpoints</c> unchanged (health pass WP19 file 3).
/// </summary>
internal sealed class ItemPreferenceService(
    IMetadataClaimRepository claimRepo,
    ICanonicalValueRepository canonicalRepo,
    ISystemActivityRepository activityRepo,
    IFileWriteQueue fileWrites,
    IEventPublisher publisher,
    IWorkRepository workRepo,
    IItemCanonicalRepository itemCanonicalData,
    ILoggerFactory loggerFactory)
{
    public async Task<ItemCanonicalOutcome<ItemPreferencesResponse>> SavePreferencesAsync(
        Guid entityId,
        ItemPreferencesRequest request,
        CancellationToken ct)
    {
        if (request.Fields.Count == 0)
        {
            return ItemCanonicalOutcome.BadRequest("At least one preference field is required.");
        }

        var context = await itemCanonicalData.ResolveWorkAssetContextAsync(entityId, ct);
        if (context is null)
        {
            return ItemCanonicalOutcome.NotFound($"No current media asset or work target found for {entityId}.");
        }

        var now = DateTimeOffset.UtcNow;
        var claims = new List<MetadataClaim>();
        var canonicals = new List<CanonicalValue>();
        var updatedKeys = new List<string>();
        var canonicalUpdatedKeys = new List<string>();
        var lineage = await workRepo.GetLineageByAssetAsync(context.AssetId, ct);

        foreach (var (key, value) in request.Fields)
        {
            if (string.Equals(key?.Trim(), "custom_tags", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(value))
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

            updatedKeys.Add(key);
            canonicalUpdatedKeys.Add(key);
        }

        var customTagUpdates = request.Fields
            .Where(pair => string.Equals(pair.Key?.Trim(), "custom_tags", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (customTagUpdates.Count > 1)
        {
            return ItemCanonicalOutcome.BadRequest("Only one custom_tags preference may be provided.");
        }

        if (customTagUpdates.Count == 1)
        {
            var customTagUpdate = customTagUpdates[0];
            if (!DetailDisplayOverrideCatalog.TryValidateValue("custom_tags", customTagUpdate.Value, out var normalizedTags, out var tagError))
            {
                return ItemCanonicalOutcome.BadRequest(tagError ?? "Invalid custom tags value.");
            }

            var workId = await itemCanonicalData.ResolveWorkIdForAssetAsync(context.AssetId, ct) ?? entityId;
            var displayOverrideState = await itemCanonicalData.LoadDisplayOverridesAsync(workId, ct);
            if (!displayOverrideState.WorkExists)
            {
                return ItemCanonicalOutcome.NotFound($"No work found for {workId}.");
            }

            DetailDisplayOverrideCatalog.ApplyChanges(
                displayOverrideState.Values,
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["custom_tags"] = normalizedTags,
                });
            if (!await itemCanonicalData.SaveDisplayOverridesAsync(workId, displayOverrideState.Values, ct))
            {
                return ItemCanonicalOutcome.NotFound($"No work found for {workId}.");
            }

            updatedKeys.Add("custom_tags");
        }

        if (updatedKeys.Count == 0)
        {
            return ItemCanonicalOutcome.BadRequest("No valid preference fields were provided.");
        }

        if (claims.Count > 0)
        {
            await claimRepo.InsertBatchAsync(claims, ct);
            await canonicalRepo.UpsertBatchAsync(canonicals, ct);
        }

        await activityRepo.LogAsync(new SystemActivityEntry
        {
            OccurredAt = now,
            ActionType = SystemActionType.MetadataManualOverride,
            EntityId = entityId,
            EntityType = "Work",
            CollectionName = context.WorkTitle,
            Detail = $"Saved item preferences for {updatedKeys.Count} field(s): {string.Join(", ", updatedKeys)}.",
        }, ct);

        await publisher.PublishAsync(
            SignalREvents.MetadataHarvested,
            new MetadataHarvestedEvent(
                entityId,
                "user_manual",
                updatedKeys.ToArray()),
            ct);

        try
        {
            if (canonicalUpdatedKeys.Count > 0)
            {
                await fileWrites.EnqueueAssetAsync(context.AssetId, "item_preferences", ct);
            }
        }
        catch (Exception ex)
        {
            loggerFactory
                .CreateLogger("MediaEngine.Api.Endpoints.ItemCanonicalEndpoints")
                .LogWarning(ex, "Write-back failed after saving item preferences for {EntityId}.", entityId);
        }

        return new ItemPreferencesResponse
        {
            EntityId = entityId,
            FieldsUpdated = updatedKeys.Count,
            UpdatedKeys = updatedKeys,
            Message = $"Saved {updatedKeys.Count} preference field(s).",
        };
    }

    public async Task<ItemExplicitResponse> GetExplicitAsync(Guid entityId, CancellationToken ct)
    {
        var workId = await itemCanonicalData.ResolveWorkIdForAssetAsync(entityId, ct) ?? entityId;
        var values = await canonicalRepo.GetByEntityAsync(workId, ct);
        var supported = string.Equals(await itemCanonicalData.GetWorkMediaTypeAsync(workId, ct), nameof(MediaType.Videos), StringComparison.OrdinalIgnoreCase);
        return new ItemExplicitResponse { EntityId = entityId, IsExplicit = IsMarkedExplicit(values), Supported = supported };
    }

    // Marking a series Explicit marks the series' own record, so every video inside it is hidden from
    // content-limited profiles; marking one video marks only that video.
    public async Task<ItemCanonicalOutcome<ItemExplicitResponse>> SaveExplicitAsync(
        Guid entityId,
        ItemExplicitRequest request,
        CancellationToken ct)
    {
        var workId = await itemCanonicalData.ResolveWorkIdForAssetAsync(entityId, ct) ?? entityId;
        if (!(await itemCanonicalData.LoadDisplayOverridesAsync(workId, ct)).WorkExists)
        {
            return ItemCanonicalOutcome.NotFound($"No work found for {entityId}.");
        }

        var now = DateTimeOffset.UtcNow;
        var value = request.IsExplicit ? "true" : "false";
        await claimRepo.InsertBatchAsync(
        [
            new MetadataClaim
            {
                Id = Guid.NewGuid(),
                EntityId = workId,
                ProviderId = WellKnownProviders.UserManual,
                ClaimKey = MetadataFieldConstants.Explicit,
                ClaimValue = value,
                ClaimedAt = now,
                Confidence = 1.0,
                IsUserLocked = true,
            },
        ], ct);
        await canonicalRepo.UpsertBatchAsync(
        [
            new CanonicalValue
            {
                EntityId = workId,
                Key = MetadataFieldConstants.Explicit,
                Value = value,
                LastScoredAt = now,
                WinningProviderId = WellKnownProviders.UserManual,
            },
        ], ct);

        await activityRepo.LogAsync(new SystemActivityEntry
        {
            OccurredAt = now,
            ActionType = SystemActionType.MetadataManualOverride,
            EntityId = workId,
            EntityType = "Work",
            Detail = request.IsExplicit ? "Marked Explicit." : "Explicit mark removed.",
        }, ct);

        return new ItemExplicitResponse { EntityId = entityId, IsExplicit = request.IsExplicit, Supported = true };
    }

    private static bool IsMarkedExplicit(IReadOnlyList<CanonicalValue> values) =>
        values.Any(v => string.Equals(v.Key, MetadataFieldConstants.Explicit, StringComparison.OrdinalIgnoreCase)
            && string.Equals(v.Value, "true", StringComparison.OrdinalIgnoreCase));
}
