using MediaEngine.Api.Services.Canonical;
using MediaEngine.Contracts.Items;
using MediaEngine.Contracts.Matching;
using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Storage.Contracts;
using static MediaEngine.Api.Services.Canonical.CanonicalTargetPolicies;

namespace MediaEngine.Api.Services.ItemCanonical;

/// <summary>
/// Replaces, clears, rejects or marks missing an item's Wikidata identity, and optionally queues the full enrichment cycle. Moved out
/// of <c>ItemCanonicalEndpoints</c> unchanged (health pass WP19 file 3).
/// </summary>
internal sealed class ItemWikidataMatchService(
    IMetadataClaimRepository claimRepo,
    ICanonicalValueRepository canonicalRepo,
    IHydrationPipelineService pipeline,
    ISystemActivityRepository activityRepo,
    IEventPublisher publisher,
    ICollectionRepository collectionRepo,
    IWorkRepository workRepo,
    IReviewQueueRepository reviewRepo,
    IItemCanonicalRepository itemCanonicalData)
{
    public async Task<ItemCanonicalOutcome<ItemCanonicalApplyResponseDto>> ReplaceAsync(Guid entityId, ReplaceWikidataMatchRequestDto request, CancellationToken ct)
    {
        var context = await itemCanonicalData.ResolveWorkAssetContextAsync(entityId, ct);
        if (context is null)
        {
            return ItemCanonicalOutcome.NotFound($"No current media asset or work target found for {entityId}.");
        }

        var action = (request.Action ?? "replace").Trim().ToLowerInvariant();
        var policy = ResolveTargetPolicy(context.MediaType, request.TargetKind, request.TargetFieldGroup);
        if (policy is null)
        {
            return ItemCanonicalOutcome.BadRequest($"Unsupported target field group '{request.TargetFieldGroup}' for media type '{context.MediaType}'.");
        }

        var lineage = await workRepo.GetLineageByAssetAsync(context.AssetId, ct);
        if (lineage is null)
        {
            return ItemCanonicalOutcome.NotFound($"No work lineage found for {entityId}.");
        }

        var workId = ResolvePolicyWorkTarget(lineage, policy, BridgeIdKeys.WikidataQid);
        var now = DateTimeOffset.UtcNow;
        var fieldsApplied = 0;
        Guid? identityJobId = null;
        var message = action switch
        {
            "replace" => "Match confirmed. This file was queued for the full enrichment cycle. People, artwork, relationships, and file write-back will continue in the background.",
            "clear" => "Wikidata identity cleared; retail match kept.",
            "mark_missing" => "Retail match kept; Wikidata marked missing.",
            "reject" => "Wikidata identity rejected; retail match kept.",
            _ => "Wikidata identity updated.",
        };

        if (action == "replace")
        {
            if (string.IsNullOrWhiteSpace(request.Qid))
            {
                return ItemCanonicalOutcome.BadRequest("QID is required when replacing a Wikidata match.");
            }

            var qid = request.Qid.Trim();
            var allowedCandidateFieldKeys = policy.RequiredFieldKeys
                .Concat(policy.SuggestedFieldKeys)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var acceptedCandidateFields = request.AcceptedSuggestedKeys
                .Where(allowedCandidateFieldKeys.Contains)
                .Where(key => request.SuggestedFields.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToDictionary(key => key, key => request.SuggestedFields[key], StringComparer.OrdinalIgnoreCase);

            var replacementClaims = acceptedCandidateFields.Select(pair => new MetadataClaim
            {
                Id = Guid.NewGuid(),
                EntityId = ResolvePolicyWorkTarget(lineage, policy, pair.Key),
                ProviderId = WellKnownProviders.UserManual,
                DecisionSourceProviderId = WellKnownProviders.UserManual,
                ClaimKey = pair.Key,
                ClaimValue = pair.Value,
                Confidence = 1.0,
                ClaimedAt = now,
                IsUserLocked = true,
            }).ToList();
            replacementClaims.Add(new MetadataClaim
            {
                Id = Guid.NewGuid(),
                EntityId = workId,
                ProviderId = WellKnownProviders.Wikidata,
                DecisionSourceProviderId = WellKnownProviders.UserManual,
                ClaimKey = BridgeIdKeys.WikidataQid,
                ClaimValue = qid,
                Confidence = 1.0,
                ClaimedAt = now,
            });
            await claimRepo.InsertBatchAsync(replacementClaims, ct);

            var replacementCanonicals = acceptedCandidateFields.Select(pair => new CanonicalValue
            {
                EntityId = ResolvePolicyWorkTarget(lineage, policy, pair.Key),
                Key = pair.Key,
                Value = pair.Value,
                LastScoredAt = now,
                IsConflicted = false,
                NeedsReview = false,
                WinningProviderId = WellKnownProviders.UserManual,
            }).ToList();
            replacementCanonicals.Add(new CanonicalValue
            {
                EntityId = workId,
                Key = BridgeIdKeys.WikidataQid,
                Value = qid,
                LastScoredAt = now,
                IsConflicted = false,
                NeedsReview = false,
                WinningProviderId = WellKnownProviders.Wikidata,
            });
            await canonicalRepo.UpsertBatchAsync(replacementCanonicals, ct);

            await collectionRepo.UpdateWorkWikidataMatchStateAsync(workId, WorkWikidataStatus.UserReplaced, WorkWikidataMatchSource.User, true, qid, ct: ct);
            fieldsApplied = 1 + acceptedCandidateFields.Count;

            if (request.RehydrateNow)
            {
                var canonicals = await canonicalRepo.GetByEntityAsync(workId, ct);
                var hints = canonicals
                    .ToDictionary(c => c.Key, c => c.Value, StringComparer.OrdinalIgnoreCase);
                foreach (var (key, value) in acceptedCandidateFields)
                {
                    hints[key] = value;
                }

                identityJobId = await pipeline.EnqueueAsync(new HarvestRequest
                {
                    EntityId = context.AssetId,
                    EntityType = EntityType.MediaAsset,
                    MediaType = MediaTypeParser.Parse(context.MediaType),
                    Hints = hints,
                    PreResolvedQid = qid,
                    SuppressReviewCreation = true,
                    IsUserResolution = true,
                }, ct);

                await activityRepo.LogAsync(new SystemActivityEntry
                {
                    OccurredAt = DateTimeOffset.UtcNow,
                    ActionType = SystemActionType.HydrationEnqueued,
                    EntityId = context.AssetId,
                    EntityType = "MediaAsset",
                    CollectionName = context.WorkTitle,
                    Detail = $"Queued identity job {identityJobId} for the full enrichment cycle, including people, artwork, relationships, and file write-back.",
                }, ct);
            }
        }
        else if (action == "clear")
        {
            await collectionRepo.UpdateWorkWikidataMatchStateAsync(workId, WorkWikidataStatus.ProviderOnly, WorkWikidataMatchSource.User, false, "", ct: ct);
        }
        else if (action == "mark_missing")
        {
            await collectionRepo.UpdateWorkWikidataMatchStateAsync(workId, WorkWikidataStatus.Missing, WorkWikidataMatchSource.User, false, "", ct: ct);
        }
        else if (action == "reject")
        {
            var rejected = await itemCanonicalData.AppendRejectedQidAsync(workId, request.RejectedQid ?? request.Qid, ct);
            await collectionRepo.UpdateWorkWikidataMatchStateAsync(workId, WorkWikidataStatus.UserRejected, WorkWikidataMatchSource.User, false, "", rejected, ct);
        }
        else
        {
            return ItemCanonicalOutcome.BadRequest("Unsupported Wikidata match action.");
        }

        await activityRepo.LogAsync(new SystemActivityEntry
        {
            OccurredAt = now,
            ActionType = SystemActionType.MetadataManualOverride,
            EntityId = entityId,
            EntityType = "Work",
            CollectionName = context.WorkTitle,
            Detail = $"Wikidata match action '{action}' applied. QID: {request.Qid ?? request.RejectedQid ?? "none"}.",
        }, ct);

        await publisher.PublishAsync(
            SignalREvents.MetadataHarvested,
            new WikidataMetadataHarvestedEvent(
                entityId,
                request.TargetScopeId,
                policy.TargetFieldGroup,
                "user_manual",
                request.AcceptedSuggestedKeys
                    .Append(BridgeIdKeys.WikidataQid)
                    .Append("wikidata_status")
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray()),
            ct);

        if (request.ReviewItemId is { } reviewItemId)
        {
            await reviewRepo.UpdateStatusAsync(reviewItemId, ReviewStatus.Resolved, "user", ct);
        }

        return new ItemCanonicalApplyResponseDto
        {
            EntityId = entityId,
            LinkState = action == "replace" ? "linked" : "provider_only",
            LinkStatusLabel = message,
            FieldsApplied = fieldsApplied,
            Message = message,
            IdentityJobId = identityJobId,
            PipelineState = identityJobId.HasValue ? IdentityJobState.QidResolved.ToString() : null,
        };
    }
}
