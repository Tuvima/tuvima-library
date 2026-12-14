using MediaEngine.Application.Canonical;
using MediaEngine.Application.ReadModels;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Matching;
using MediaEngine.Domain;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Services;
using MediaEngine.Storage.Contracts;
using static MediaEngine.Application.Canonical.CanonicalTargetPolicies;
using static MediaEngine.Application.Canonical.RetailCandidateRules;
using static MediaEngine.Application.ItemCanonical.RetailMatchRules;
using static MediaEngine.Application.ItemCanonical.RetailMatchVerification;

namespace MediaEngine.Application.ItemCanonical;

/// <summary>
/// Verifies a retail candidate with its provider and previews what choosing it would do to the item's place in its album, season or
/// series, writing nothing. Moved out of <c>ItemCanonicalEndpoints</c> unchanged (health pass WP19 file 3).
/// </summary>
internal sealed class ItemRetailMatchMovePreviewService(
    IBridgeIdRepository bridgeIdRepo,
    IWorkRepository workRepo,
    ICanonicalValueRepository canonicalRepo,
    IItemCanonicalRepository itemCanonicalData,
    IHierarchyAlignmentService hierarchyAlignment,
    MusicBrainzReleaseClient musicBrainz,
    AppleRetailClient apple,
    ProviderApiClient tvdb,
    IEnumerable<IExternalMetadataProvider> externalProviders,
    IExternalLookupGuard lookupGuard)
{
    public async Task<ItemCanonicalOutcome<RetailMatchMovePreviewDto>> PreviewAsync(Guid entityId, ReplaceRetailMatchRequestDto request, CancellationToken ct)
    {
        var context = await itemCanonicalData.ResolveWorkAssetContextAsync(entityId, ct);
        if (context is null)
        {
            return ItemCanonicalOutcome.NotFound($"No current media asset or work target found for {entityId}.");
        }

        // The preview verifies the candidate with the provider, so it is refused where the library never looks anything up.
        if (await ItemCanonicalRefusals.RefuseInLibraryThatNeverLooksAnythingUpAsync(lookupGuard, context.AssetId, ct) is { } refused)
        {
            return refused;
        }
        if (string.IsNullOrWhiteSpace(request.ProviderName) || string.IsNullOrWhiteSpace(request.ProviderItemId)
            || !Guid.TryParse(request.ProviderId, out var providerId))
        {
            return ItemCanonicalOutcome.BadRequest("Provider name, provider item ID, and a valid provider ID are required for a retail preview.");
        }
        if (!IsRetailProviderAllowed(context.MediaType, request.ProviderName, providerId))
        {
            return ItemCanonicalOutcome.BadRequest("Television retail matches must use TheTVDB. Match the show to TheTVDB before selecting a season or episode.");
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

        var lineage = await workRepo.GetLineageByAssetAsync(context.AssetId, ct);
        if (lineage is null)
        {
            return ItemCanonicalOutcome.NotFound($"No work lineage found for {entityId}.");
        }
        var selectedFields = GetSelectedRetailFields(policy, request.RequiredFields, request.SuggestedFields);
        var selectedBridgeIds = GetSelectedRetailBridgeIds(policy, request.BridgeIds);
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
            policy, request.ProviderName, selectedBridgeIds, lineage, bridgeIdRepo, context,
            musicBrainz, apple, externalProviders, ct);
        if (relationVerification is not null)
        {
            return relationVerification.Value;
        }

        var identityTarget = ResolvePolicyIdentityTarget(context.AssetId, lineage, policy);
        var currentRevision = await GetIdentityRevisionAsync(canonicalRepo, identityTarget, ct);
        if (HasStaleExpectedRevision(request.ExpectedIdentityRevision, currentRevision))
        {
            return ItemCanonicalOutcome.Conflict("This retail match changed while the item was open. Reload and review it again.");
        }

        var alignmentEntityId = await itemCanonicalData.ResolveWorkIdForAssetAsync(context.AssetId, ct) ?? context.AssetId;
        var hierarchyRequest = BuildHierarchyAlignmentRequest(policy, selectedFields, request.ProviderName, request.ProviderItemId, request.BridgeIds)
            ?? new MembershipPreviewRequest(null, null, null, null);
        var hierarchy = await hierarchyAlignment.PreviewAsync(alignmentEntityId, hierarchyRequest, ct);
        if (hierarchy is null)
        {
            return ItemCanonicalOutcome.NotFound($"No hierarchy target found for {entityId}.");
        }
        if (RequiresExpectedRevision(hierarchy) && string.IsNullOrWhiteSpace(request.ExpectedIdentityRevision))
        {
            return ItemCanonicalOutcome.BadRequest("Include expected_identity_revision before confirming a parent move.");
        }

        return ToRetailMatchMovePreview(entityId, identityTarget, currentRevision, request.ExpectedIdentityRevision, lineage, hierarchy);
    }
}
