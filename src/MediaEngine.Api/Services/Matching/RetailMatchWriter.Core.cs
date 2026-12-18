using MediaEngine.Application.Collections;
using MediaEngine.Application.ItemCanonical;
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
using MediaEngine.Providers.Services;
using MediaEngine.Providers.Workers;
using MediaEngine.Storage.Contracts;
using static MediaEngine.Application.Canonical.CanonicalTargetPolicies;
using static MediaEngine.Application.Canonical.RetailCandidateRules;
using static MediaEngine.Application.ItemCanonical.RetailMatchRules;
using static MediaEngine.Application.ItemCanonical.RetailMatchVerification;

namespace MediaEngine.Api.Services.Matching;

// The one write path behind the editor's retail-match action and the edit session's identity change (moved out of
// ItemCanonicalEndpoints, health pass WP19 file 3). It reads its services from the writer's own constructor, so the two callers run the very same code.
public sealed partial class RetailMatchWriter
{
    /// <summary>How long a save waits for the title and poster a match changes before leaving the rest to the background job.</summary>
    internal static readonly TimeSpan TvVisibleRefreshBudget = TimeSpan.FromSeconds(10);

    /// <summary>
    /// What a retail match does to the Work's Wikidata state before the automatic alignment runs again. A Wikidata link a person set is theirs
    /// (universal editor v5, 3c "Independence"): a retail match changes the provider side only, so that state and its QID are left alone. An
    /// automatic link is put back to pending so it is looked up again; an item with no link starts from the provider's match alone.
    /// </summary>
    internal static async Task ResetAutomaticWikidataStateAsync(
        IItemCanonicalRepository itemCanonicalData, ICollectionRepository collectionRepo, Guid workId, CancellationToken ct)
    {
        var currentState = await itemCanonicalData.LoadWorkWikidataStateAsync(workId, ct);
        var hasQid = !string.IsNullOrWhiteSpace(currentState?.Qid);
        if (hasQid && !WorkWikidataStatus.IsAutomationOwned(currentState!.Status, currentState.Source, currentState.Locked))
        {
            return;
        }

        if (hasQid)
        {
            await collectionRepo.UpdateWorkWikidataMatchStateAsync(workId, WorkWikidataStatus.Pending, WorkWikidataMatchSource.Retail, false, "", ct: ct);
        }
        else
        {
            await collectionRepo.UpdateWorkWikidataMatchStateAsync(workId, WorkWikidataStatus.ProviderOnly, WorkWikidataMatchSource.Retail, false, ct: ct);
        }
    }

    /// <summary>The History line for a replaced match; <paramref name=providerText/> is a product name, never a provider key.</summary>
    internal static string RetailMatchReplacedDetail(string providerText, string? providerItemId) =>
        $"Retail match replaced with {providerText} {providerItemId}.";

    /// <summary>The History line for the item behind a replaced match; <paramref name=providerText/> is a product name, never a provider key.</summary>
    internal static string RetailIdentityChangedDetail(string providerText, string? providerItemId, string? artworkMessage, string? albumManifestRefreshDetail) =>
        string.IsNullOrWhiteSpace(artworkMessage)
            ? $"Retail identity changed to {providerText} {providerItemId}. {albumManifestRefreshDetail}".Trim()
            : $"Retail identity changed to {providerText} {providerItemId}. {artworkMessage} {albumManifestRefreshDetail}".Trim();

    /// <summary>
    /// Replaces the item's retail match. The one write path behind both the editor's retail-match action and the edit session's
    /// identity change. <paramref name="allowParentMove"/> false leaves the item where it is (only identity and details change);
    /// <paramref name="validateOnly"/> runs every verification the save runs (including TheTVDB reads) and writes nothing.
    /// </summary>
    internal async Task<ItemCanonicalOutcome<ItemCanonicalApplyResponseDto>> ReplaceRetailMatchCoreAsync(
        Guid entityId,
        ReplaceRetailMatchRequestDto request,
        bool allowParentMove,
        bool validateOnly,
        CancellationToken ct)
    {
        var context = await itemCanonicalData.ResolveWorkAssetContextAsync(entityId, ct);
        if (context is null)
        {
            return ItemCanonicalOutcome.NotFound($"No current media asset or work target found for {entityId}.");
        }

        // A library that never looks anything up (a plain kind such as Other audio) takes no retail match: nothing is sent to a
        // provider and no provider claim is written. This is refused here, not left to the identity queue to ignore.
        if (await ItemCanonicalRefusals.RefuseInLibraryThatNeverLooksAnythingUpAsync(lookupGuard, context.AssetId, ct) is { } refused)
        {
            return refused;
        }

        if (string.IsNullOrWhiteSpace(request.ProviderName) || string.IsNullOrWhiteSpace(request.ProviderItemId))
        {
            return ItemCanonicalOutcome.BadRequest("Provider name and provider item ID are required.");
        }

        if (!Guid.TryParse(request.ProviderId, out var providerId))
        {
            return ItemCanonicalOutcome.BadRequest("A valid provider ID is required for a retail replacement.");
        }

        if (!IsRetailProviderAllowed(context.MediaType, request.ProviderName, providerId, request.TargetFieldGroup))
        {
            return ItemCanonicalOutcome.BadRequest("Choose TheTVDB or TMDB for a show. Seasons and episodes require TheTVDB.");
        }

        var policy = ResolveTargetPolicy(context.MediaType, request.TargetKind, request.TargetFieldGroup);
        if (policy is null)
        {
            return ItemCanonicalOutcome.BadRequest($"Unsupported target field group '{request.TargetFieldGroup}' for media type '{context.MediaType}'.");
        }


        if (!IsRetailCandidateCompatible(policy, request.ProviderName, request.ProviderItemId, request.BridgeIds, out var incompatibility))
        {
            return ItemCanonicalOutcome.BadRequest(incompatibility!);
        }

        // A TV show match also swaps the show's poster before the save returns (universal editor v2, D6), taking it from the
        // verified TheTVDB record so a rematch is visible at once instead of after the background job.
        var tvdb = shows.Tvdb;
        string? verifiedShowPosterUrl = null;
        var isTvShowMatch = policy.MediaType == MediaType.TV.ToString() && policy.TargetFieldGroup == "show";
        if (isTvShowMatch && providerId == WellKnownProviders.Tmdb)
        {
            var (configured, series) = await shows.ReadTmdbAsync(request.ProviderItemId, ct);
            if (!configured)
            {
                return ItemCanonicalOutcome.BadRequest("Connect TMDB in Settings before matching a show.");
            }

            if (series?["id"]?.ToString() != request.ProviderItemId || string.IsNullOrWhiteSpace(series["name"]?.ToString()))
            {
                return ItemCanonicalOutcome.BadRequest("TMDB could not verify this show. Search again before applying it.");
            }

            verifiedShowPosterUrl = TmdbRetailClient.PosterUrl(series["poster_path"]?.ToString());
        }
        else if (isTvShowMatch)
        {
            if (!tvdb.IsConfigured("tvdb"))
            {
                return ItemCanonicalOutcome.BadRequest("Connect TheTVDB in Settings before matching a show.");
            }
            try
            {
                var remoteSeries = await tvdb.GetAsync("tvdb", "series_extended", ProviderApiClient.Args(("id", request.ProviderItemId)), ct);
                if (!IsTvdbSeriesRecord(remoteSeries, request.ProviderItemId))
                {
                    return ItemCanonicalOutcome.BadRequest("The selected TheTVDB series is no longer available. Search again before applying it.");
                }
                verifiedShowPosterUrl = remoteSeries?["image"]?.ToString();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                loggerFactory.CreateLogger("RetailShowMatch").LogWarning(ex,
                    "Could not verify TheTVDB series before applying a match");
                return ItemCanonicalOutcome.BadGateway("TheTVDB verification is unavailable.", "Try matching the show again later.");
            }
        }

        var now = DateTimeOffset.UtcNow;
        var lineage = await workRepo.GetLineageByAssetAsync(context.AssetId, ct);
        if (lineage is null)
        {
            return ItemCanonicalOutcome.NotFound($"No work lineage found for {entityId}.");
        }
        var alignmentEntityId = await itemCanonicalData.ResolveWorkIdForAssetAsync(context.AssetId, ct) ?? context.AssetId;

        var allowedFieldKeys = policy.RequiredFieldKeys
            .Concat(policy.SuggestedFieldKeys)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selectedFields = request.RequiredFields
            .Concat(request.SuggestedFields)
            .Where(kv => allowedFieldKeys.Contains(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);

        var selectedBridgeIds = request.BridgeIds
            .Where(kv => policy.BridgeIdKeys.Contains(kv.Key, StringComparer.OrdinalIgnoreCase)
                         && !string.IsNullOrWhiteSpace(kv.Value))
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);

        // A cross-reference is not a second chosen show identity.
        if (isTvShowMatch)
        {
            selectedBridgeIds.Remove(providerId == WellKnownProviders.Tmdb ? BridgeIdKeys.TvdbId : BridgeIdKeys.TmdbId);
        }

        if (IsGenericTvChildPolicy(policy))
        {
            var (tvdbVerification, verifiedShowName) = await VerifyTvdbEpisodeMoveAsync(tvdb, request.ProviderItemId, canonicalRepo, lineage.RootParentWorkId,
                selectedBridgeIds, selectedFields, ct);
            if (tvdbVerification is not null)
            {
                return tvdbVerification.Value;
            }
            selectedFields[MetadataFieldConstants.ShowName] = verifiedShowName!;
        }

        var relationVerification = await VerifyProviderParentChildRelationAsync(
            policy,
            request.ProviderName,
            selectedBridgeIds,
            lineage,
            bridgeIdRepo,
            context,
            musicBrainz,
            apple,
            externalProviders,
            ct);
        if (relationVerification is not null)
        {
            return relationVerification.Value;
        }

        if (validateOnly)
        {
            // The edit session's check runs the same verification the save runs (universal editor v2, D9), minus every write,
            // so Review never passes a match the save then refuses for a reason that could be known in advance.
            return new ItemCanonicalApplyResponseDto { EntityId = entityId };
        }

        var identityTarget = ResolvePolicyIdentityTarget(context.AssetId, lineage, policy);
        var currentIdentityRevision = await GetIdentityRevisionAsync(canonicalRepo, identityTarget, ct);
        if (HasStaleExpectedRevision(request.ExpectedIdentityRevision, currentIdentityRevision))
        {
            return ItemCanonicalOutcome.Conflict("This retail match changed while the item was open. Reload and review it again.");
        }

        // Saving the match itself never moves anything (universal editor spec D6): the edit session passes allowParentMove false.
        // Applying a match in the editor stages the parent change as its own Relationship change and a Managed file's move as its
        // own FileMove, both shown in Review (spec D8).
        var hierarchyRequest = allowParentMove
            ? BuildHierarchyAlignmentRequest(
                policy,
                selectedFields,
                request.ProviderName,
                request.ProviderItemId,
                request.BridgeIds)
            : null;
        var hierarchyPreview = await hierarchyAlignment.PreviewAsync(
            alignmentEntityId,
            hierarchyRequest ?? new MembershipPreviewRequest(null, null, null, null),
            ct);
        if (hierarchyPreview is null)
        {
            return ItemCanonicalOutcome.NotFound($"No hierarchy target found for {entityId}.");
        }
        if (hierarchyPreview is { CanApply: false }
            && string.Equals(hierarchyPreview.Action, "conflict", StringComparison.OrdinalIgnoreCase))
        {
            return ItemCanonicalOutcome.Conflict(hierarchyPreview.ConflictMessage ?? hierarchyPreview.Message);
        }
        if (RequiresExpectedRevision(hierarchyPreview) && string.IsNullOrWhiteSpace(request.ExpectedIdentityRevision))
        {
            return ItemCanonicalOutcome.BadRequest("Include expected_identity_revision before confirming a parent move.");
        }
        MembershipPreviewEnvelope? hierarchyImpact;

        // A candidate can deliberately identify a different parent.  Structural
        // validation belongs to IHierarchyAlignmentService, which only returns
        // a conflict for an actual owned-leaf/ordinal collision; do not reject
        // a valid cross-parent identity before it can be aligned.

        var staleBridgeKeys = policy.BridgeIdKeys
            .Where(key => !selectedBridgeIds.ContainsKey(key))
            // A child candidate may omit its parent release/show ID. That
            // absence must not erase an already confirmed parent identity.
            .Where(key => IsContainerIdentityPolicy(policy)
                          || !ClaimScopeCatalog.IsParentScoped(key, lineage.MediaType))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var claims = selectedFields.Select(kv => new MetadataClaim
        {
            Id = Guid.NewGuid(),
            EntityId = ResolvePolicyScopedTarget(context.AssetId, lineage, policy, kv.Key),
            ProviderId = providerId,
            DecisionSourceProviderId = WellKnownProviders.UserManual,
            ClaimKey = kv.Key,
            ClaimValue = kv.Value,
            ClaimedAt = now,
            Confidence = 1.0,
            IsUserLocked = false,
        }).ToList();

        var canonicals = selectedFields.Select(kv => new CanonicalValue
        {
            EntityId = ResolvePolicyScopedTarget(context.AssetId, lineage, policy, kv.Key),
            Key = kv.Key,
            Value = kv.Value,
            LastScoredAt = now,
            IsConflicted = false,
            NeedsReview = false,
            WinningProviderId = providerId,
        }).ToList();

        // The show's displayed title reads "title" before "show_name", so a show match writes both and the new name shows at once.
        if (isTvShowMatch && selectedFields.TryGetValue(MetadataFieldConstants.ShowName, out var matchedShowName))
        {
            var titleTarget = ResolvePolicyScopedTarget(context.AssetId, lineage, policy, MetadataFieldConstants.ShowName);
            claims.Add(new MetadataClaim
            {
                Id = Guid.NewGuid(),
                EntityId = titleTarget,
                ProviderId = providerId,
                DecisionSourceProviderId = WellKnownProviders.UserManual,
                ClaimKey = MetadataFieldConstants.Title,
                ClaimValue = matchedShowName,
                ClaimedAt = now,
                Confidence = 1.0,
            });
            canonicals.Add(new CanonicalValue
            {
                EntityId = titleTarget,
                Key = MetadataFieldConstants.Title,
                Value = matchedShowName,
                LastScoredAt = now,
                IsConflicted = false,
                NeedsReview = false,
                WinningProviderId = providerId,
            });
        }

        var identityRevision = Guid.NewGuid().ToString("N");
        claims.AddRange(
        [
            new MetadataClaim
            {
                Id = Guid.NewGuid(),
                EntityId = identityTarget,
                ProviderId = providerId,
                DecisionSourceProviderId = WellKnownProviders.UserManual,
                ClaimKey = MetadataFieldConstants.IdentityProvider,
                ClaimValue = request.ProviderName,
                ClaimedAt = now,
                Confidence = 1.0,
            },
            new MetadataClaim
            {
                Id = Guid.NewGuid(),
                EntityId = identityTarget,
                ProviderId = providerId,
                DecisionSourceProviderId = WellKnownProviders.UserManual,
                ClaimKey = MetadataFieldConstants.IdentityProviderItemId,
                ClaimValue = request.ProviderItemId,
                ClaimedAt = now,
                Confidence = 1.0,
            },
        ]);
        canonicals.AddRange(
        [
            new CanonicalValue
            {
                EntityId = identityTarget,
                Key = MetadataFieldConstants.IdentityProvider,
                Value = request.ProviderName,
                LastScoredAt = now,
                WinningProviderId = providerId,
            },
            new CanonicalValue
            {
                EntityId = identityTarget,
                Key = MetadataFieldConstants.IdentityProviderItemId,
                Value = request.ProviderItemId,
                LastScoredAt = now,
                WinningProviderId = providerId,
            },
            new CanonicalValue
            {
                EntityId = identityTarget,
                Key = MetadataFieldConstants.IdentityRevision,
                Value = identityRevision,
                LastScoredAt = now,
                WinningProviderId = WellKnownProviders.UserManual,
            },
        ]);

        // The person's decision is pinned (universal editor v5, D8): a later scan or a folder hint that now disagrees never re-identifies it.
        foreach (var pinTarget in new[] { identityTarget, context.AssetId, lineage.TargetForSelfScope }.Where(target => target != Guid.Empty).Distinct())
        {
            claims.Add(new MetadataClaim
            {
                Id = Guid.NewGuid(),
                EntityId = pinTarget,
                ProviderId = providerId,
                DecisionSourceProviderId = WellKnownProviders.UserManual,
                ClaimKey = MetadataFieldConstants.MatchPinned,
                ClaimValue = "true",
                ClaimedAt = now,
                Confidence = 1.0,
            });
            canonicals.Add(new CanonicalValue
            {
                EntityId = pinTarget,
                Key = MetadataFieldConstants.MatchPinned,
                Value = "true",
                LastScoredAt = now,
                WinningProviderId = WellKnownProviders.UserManual,
            });
        }

        var bridgeEntries = selectedBridgeIds
            .Select(kv => new BridgeIdEntry
            {
                EntityId = ResolvePolicyScopedTarget(context.AssetId, lineage, policy, kv.Key),
                IdType = kv.Key,
                IdValue = kv.Value,
                ProviderId = request.ProviderName,
                CreatedAt = now,
            })
            .ToList();
        claims.AddRange(bridgeEntries.Select(entry => new MetadataClaim
        {
            Id = Guid.NewGuid(),
            EntityId = entry.EntityId,
            ProviderId = providerId,
            DecisionSourceProviderId = WellKnownProviders.UserManual,
            ClaimKey = entry.IdType,
            ClaimValue = entry.IdValue,
            ClaimedAt = now,
            Confidence = 1.0,
        }));
        canonicals.AddRange(bridgeEntries.Select(entry => new CanonicalValue
        {
            EntityId = entry.EntityId,
            Key = entry.IdType,
            Value = entry.IdValue,
            LastScoredAt = now,
            IsConflicted = false,
            NeedsReview = false,
            WinningProviderId = providerId,
        }));

        // Structural placement, selected retail values, bridge IDs, stale
        // identity cleanup, and the legacy external-ID projection commit in
        // one managed write callback. The queue and
        // all provider/network work remain below this durable boundary.
        var workId = ResolvePolicyWorkTarget(lineage, policy, BridgeIdKeys.WikidataQid);
        var externalIdentifierMutations = policy.BridgeIdKeys
            .Concat(selectedBridgeIds.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .GroupBy(key => ResolvePolicyWorkTarget(lineage, policy, key))
            .Select(group => new HierarchyExternalIdentifierMutation(
                group.Key,
                staleBridgeKeys.Where(key => group.Contains(key, StringComparer.OrdinalIgnoreCase)).ToList(),
                selectedBridgeIds
                    .Where(pair => group.Contains(pair.Key, StringComparer.OrdinalIgnoreCase))
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase)))
            .ToList();
        // A song matched to a record of another album (the editor moves the song first, then saves its match) puts the song on an album
        // whose identity differs from the record's. Remember the album's identity now, before the match writes the new one, so the
        // album's artwork can follow the match at once below (#1185).
        var albumIdentityChanged = false;
        if (string.Equals(policy.MediaType, MediaType.Music.ToString(), StringComparison.OrdinalIgnoreCase)
            && string.Equals(policy.TargetFieldGroup, "track", StringComparison.OrdinalIgnoreCase))
        {
            string[] albumKeys = [BridgeIdKeys.AppleMusicCollectionId, BridgeIdKeys.MusicBrainzReleaseGroupId, BridgeIdKeys.MusicBrainzReleaseId];
            var priorAlbumIds = await bridgeIdRepo.GetByEntityAsync(lineage.TargetForParentScope, ct);
            albumIdentityChanged = albumKeys.Any(key =>
                selectedBridgeIds.TryGetValue(key, out var incoming)
                && !priorAlbumIds.Any(prior => string.Equals(prior.IdType, key, StringComparison.OrdinalIgnoreCase)
                                               && string.Equals(prior.IdValue, incoming, StringComparison.OrdinalIgnoreCase)));
        }

        // A sibling track's retail job compares with the album's stored reports under this lock; taking it here
        // keeps the user's choice from landing between that job's read and its write (SharedParentIdentity).
        using (await SharedParentIdentity.AcquireForLineageAsync(lineage, ct))
        {
            hierarchyImpact = await hierarchyAlignment.ApplyRetailIdentityAsync(
                alignmentEntityId,
                hierarchyRequest ?? new MembershipPreviewRequest(null, null, null, null),
                new HierarchyIdentityMutation(
                    claims.Select(claim => new HierarchyClaimMutation(
                        claim.EntityId,
                        claim.ProviderId,
                        claim.DecisionSourceProviderId ?? WellKnownProviders.UserManual,
                        claim.ClaimKey,
                        claim.ClaimValue,
                        claim.Confidence,
                        claim.IsUserLocked,
                        claim.ClaimedAt)).ToList(),
                    canonicals.Select(value => new HierarchyCanonicalMutation(
                        value.EntityId,
                        value.Key,
                        value.Value,
                        value.WinningProviderId,
                        value.NeedsReview,
                        value.LastScoredAt)).ToList(),
                    bridgeEntries.Select(entry => new HierarchyBridgeIdMutation(
                        entry.EntityId,
                        entry.IdType,
                        entry.IdValue,
                        entry.ProviderId ?? string.Empty,
                        entry.CreatedAt)).ToList(),
                    staleBridgeKeys.Select(key => new HierarchyIdentityArtifactMutation(
                        ResolvePolicyScopedTarget(context.AssetId, lineage, policy, key), key)).ToList(),
                    externalIdentifierMutations,
                    request.ExpectedIdentityRevision,
                    identityTarget),
                ct);
        }
        if (hierarchyImpact is { CanApply: false }
            && string.Equals(hierarchyImpact.Action, "conflict", StringComparison.OrdinalIgnoreCase))
        {
            return ItemCanonicalOutcome.Conflict(hierarchyImpact.ConflictMessage ?? hierarchyImpact.Message);
        }

        // The hierarchy transaction may have moved an episode/track under a
        // different container. Resolve container-scoped Wikidata state only
        // after that move, so the old show/album is never overwritten.
        var postAlignmentWorkId = ClaimScopeCatalog.IsParentScoped(BridgeIdKeys.WikidataQid, lineage.MediaType)
            && hierarchyImpact?.TargetRootEntityId is { } targetRootId
            && targetRootId != Guid.Empty
            ? targetRootId
            : workId;

        // Commit the durable identity job before optional network-backed artwork or
        // manifest refreshes. A transient provider failure must never leave a match
        // confirmed without a corresponding full enrichment cycle.
        if (string.Equals(policy.TargetFieldGroup, "album", StringComparison.OrdinalIgnoreCase))
        {
            await canonicalRepo.DeleteByKeyAsync(postAlignmentWorkId, MetadataFieldConstants.ChildEntitiesJson, ct);
            await canonicalRepo.DeleteByKeyAsync(postAlignmentWorkId, MetadataFieldConstants.TrackCount, ct);
        }
        else if (string.Equals(policy.TargetFieldGroup, "show", StringComparison.OrdinalIgnoreCase)
                 || string.Equals(policy.TargetFieldGroup, "season", StringComparison.OrdinalIgnoreCase))
        {
            await canonicalRepo.DeleteByKeyAsync(postAlignmentWorkId, MetadataFieldConstants.ChildEntitiesJson, ct);
            await canonicalRepo.DeleteByKeyAsync(postAlignmentWorkId, MetadataFieldConstants.SeasonCount, ct);
            await canonicalRepo.DeleteByKeyAsync(postAlignmentWorkId, MetadataFieldConstants.EpisodeCount, ct);
        }

        await ResetAutomaticWikidataStateAsync(itemCanonicalData, collectionRepo, postAlignmentWorkId, ct);

        var identityJobId = await pipeline.EnqueueAsync(new HarvestRequest
        {
            EntityId = context.AssetId,
            EntityType = EntityType.MediaAsset,
            MediaType = MediaTypeParser.Parse(context.MediaType),
            Hints = selectedFields
                .Append(new KeyValuePair<string, string>(MetadataFieldConstants.IdentityProvider, request.ProviderName))
                .Append(new KeyValuePair<string, string>(MetadataFieldConstants.IdentityRevision, identityRevision))
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase),
            SkipRetailStage = true,
            IsUserResolution = true,
        }, ct);

        RetailArtworkReplacementResult? artworkResult = null;
        var coverUrl = string.IsNullOrWhiteSpace(request.CoverUrl) && isTvShowMatch ? verifiedShowPosterUrl : request.CoverUrl;
        if (SupportsImmediateRetailArtworkReplacement(policy) || (albumIdentityChanged && !string.IsNullOrWhiteSpace(coverUrl)) || (isTvShowMatch && !string.IsNullOrWhiteSpace(coverUrl)))
        {
            if (!string.IsNullOrWhiteSpace(coverUrl))
            {
                await claimRepo.InsertBatchAsync(
                [
                    new MetadataClaim
                    {
                        Id = Guid.NewGuid(),
                        EntityId = ResolvePolicyScopedTarget(context.AssetId, lineage, policy, MetadataFieldConstants.Cover),
                        ProviderId = providerId,
                        DecisionSourceProviderId = WellKnownProviders.UserManual,
                        ClaimKey = MetadataFieldConstants.Cover,
                        ClaimValue = coverUrl.Trim(),
                        ClaimedAt = now,
                        Confidence = 1.0,
                    },
                ], ct);
            }

            // Bounded (D6): a slow provider never holds the save for more than TvVisibleRefreshBudget. Whatever did not finish is
            // finished by the identity job queued above, which also fetches artwork.
            using var artworkBudget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            artworkBudget.CancelAfter(TvVisibleRefreshBudget);
            try
            {
                artworkResult = await coverArtWorker.ReplaceProviderArtworkAsync(
                    context.AssetId,
                    coverUrl,
                    request.ProviderName,
                    providerId,
                    artworkBudget.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                loggerFactory.CreateLogger("MediaEngine.Api.Endpoints.ItemCanonicalEndpoints").LogWarning(
                    "Immediate artwork for {EntityId} did not finish within {Budget}; the queued identity job will finish it.",
                    entityId, TvVisibleRefreshBudget);
            }
        }

        string? albumManifestRefreshDetail = null;
        if (string.Equals(policy.MediaType, MediaType.Music.ToString(), StringComparison.OrdinalIgnoreCase)
            && string.Equals(policy.TargetFieldGroup, "album", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var rootCanonicalValues = await canonicalRepo.GetByEntityAsync(postAlignmentWorkId, ct);
                var existingManifest = rootCanonicalValues.FirstOrDefault(value =>
                    string.Equals(value.Key, MetadataFieldConstants.ChildEntitiesJson, StringComparison.OrdinalIgnoreCase))?.Value;
                var refreshedManifest = await albumTrackManifestService.EnsureAlbumTrackManifestAsync(
                    postAlignmentWorkId,
                    selectedFields.GetValueOrDefault(MetadataFieldConstants.Artist)
                        ?? selectedFields.GetValueOrDefault("album_artist"),
                    selectedFields.GetValueOrDefault(MetadataFieldConstants.Album),
                    existingManifest,
                    rootCanonicalValues,
                    ct,
                    forceProviderRefresh: true);
                if (!string.IsNullOrWhiteSpace(refreshedManifest))
                {
                    var refreshedTrackCount = AlbumTrackManifestService.CountManifestTracks(refreshedManifest);
                    albumManifestRefreshDetail = $"Refreshed the confirmed album track listing with {refreshedTrackCount} track(s).";
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                loggerFactory
                    .CreateLogger("MediaEngine.Api.Endpoints.ItemCanonicalEndpoints")
                    .LogWarning(
                        ex,
                        "Confirmed album match for {EntityId}, but the provider track manifest could not be refreshed immediately",
                        entityId);
            }
        }

        // History is read by people: the source is named as a product ("Apple Books"), never by its key ("apple_api"; universal editor v7 D4).
        var providerText = providerNames.NameForHistory(request.ProviderName, policy.TargetFieldGroup);
        await activityRepo.LogAsync(new SystemActivityEntry
        {
            OccurredAt = now,
            ActionType = SystemActionType.MetadataManualOverride,
            EntityId = entityId,
            EntityType = "Work",
            CollectionName = context.WorkTitle,
            Detail = RetailMatchReplacedDetail(providerText, request.ProviderItemId),
        }, ct);

        await timeline.RecordRetailMatchedAsync(
            context.AssetId,
            request.ProviderName,
            Math.Max(1, selectedFields.Count + request.BridgeIds.Count),
            ct: ct);

        await activityRepo.LogAsync(new SystemActivityEntry
        {
            OccurredAt = DateTimeOffset.UtcNow,
            ActionType = SystemActionType.MediaUpdated,
            EntityId = context.AssetId,
            EntityType = "MediaAsset",
            CollectionName = context.WorkTitle,
            Detail = artworkResult is null
                ? RetailIdentityChangedDetail(providerText, request.ProviderItemId, null, albumManifestRefreshDetail)
                : RetailIdentityChangedDetail(providerText, request.ProviderItemId, artworkResult.Message, albumManifestRefreshDetail),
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

        loggerFactory
            .CreateLogger("MediaEngine.Api.Endpoints.ItemCanonicalEndpoints")
            .LogInformation(
                "Manual retail update completed for {AssetId}: artworkChanged={ArtworkChanged}, identityJobId={IdentityJobId}",
                context.AssetId,
                artworkResult?.ArtworkChanged ?? false,
                identityJobId);

        await publisher.PublishAsync(
            SignalREvents.MetadataHarvested,
            new RetailMetadataHarvestedEvent(
                entityId,
                request.TargetScopeId,
                policy.TargetFieldGroup,
                request.ProviderName,
                request.ProviderItemId,
                selectedFields.Keys
                    .Concat(request.BridgeIds.Keys)
                    .Concat(artworkResult?.ArtworkChanged == true
                        ? [MetadataFieldConstants.Cover, MetadataFieldConstants.CoverUrl, MetadataFieldConstants.CoverState]
                        : [])
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray()),
            ct);

        if (request.ReviewItemId is { } reviewItemId)
        {
            await reviewRepo.UpdateStatusAsync(reviewItemId, ReviewStatus.Resolved, "user", ct);
        }

        const string enrichmentQueuedMessage = "Match confirmed. This file was queued for the full enrichment cycle. People, artwork, relationships, and file write-back will continue in the background.";
        return new ItemCanonicalApplyResponseDto
        {
            EntityId = entityId,
            LinkState = "provider_only",
            LinkStatusLabel = enrichmentQueuedMessage,
            FieldsApplied = selectedFields.Count,
            IdsCleared = staleBridgeKeys,
            Message = enrichmentQueuedMessage,
            IdentityJobId = identityJobId,
            PipelineState = IdentityJobState.RetailMatched.ToString(),
            ArtworkChanged = artworkResult?.ArtworkChanged ?? false,
            ArtworkRemovedCount = artworkResult?.RemovedVariantCount ?? 0,
            ArtworkMessage = artworkResult?.Message,
            HierarchyChanged = hierarchyImpact?.Applied == true
                && !string.Equals(hierarchyImpact.Action, "none", StringComparison.OrdinalIgnoreCase),
            SelectedEntityId = hierarchyImpact?.SelectedEntityId ?? context.AssetId,
            TargetRootEntityId = hierarchyImpact?.TargetRootEntityId ?? lineage.TargetForParentScope,
            TargetParentEntityId = hierarchyImpact?.TargetParentEntityId,
            PreviousPath = hierarchyImpact?.CurrentPath,
            TargetPath = hierarchyImpact?.TargetPath,
            IdentityRevision = identityRevision,
        };
    }
}
