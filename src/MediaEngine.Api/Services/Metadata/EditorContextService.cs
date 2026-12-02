using MediaEngine.Api.Services;
using MediaEngine.Api.Services.EditSession;
using MediaEngine.Api.Services.ReadServices;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Collections;
using MediaEngine.Contracts.Metadata;
using MediaEngine.Domain;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Services;
using MediaEngine.Providers.Workers;
using MediaEngine.Storage.Contracts;
using static MediaEngine.Api.Services.Metadata.EditorScopeRules;
using ArtworkEditorEnvelope = MediaEngine.Contracts.Metadata.ArtworkEditorDto;
using ArtworkSlotEnvelope = MediaEngine.Contracts.Metadata.ArtworkSlotDto;
using ArtworkVariantEnvelope = MediaEngine.Contracts.Metadata.ArtworkVariantDto;
using ProviderArtworkRefreshEnvelope = MediaEngine.Contracts.Metadata.ProviderArtworkRefreshDto;

namespace MediaEngine.Api.Services.Metadata;

/// <summary>
/// Builds the universal editor's context for one launch entity: its scopes, each scope's field snapshot (canonical values with
/// who supplied them, people links, display overrides) and the header. Moved out of <c>MetadataEndpoints.cs</c> unchanged
/// (health pass WP19); the viewer's profile is looked up by the connection point and handed over as a function so the lookup
/// still happens at the same step.
/// </summary>
internal sealed class EditorContextService(
    ICanonicalValueRepository canonicalRepo,
    ICanonicalValueArrayRepository canonicalArrayRepo,
    IPersonRepository personRepo,
    IMetadataClaimRepository claimRepo,
    ILibraryItemRepository libraryItemRepo,
    IMetadataEditorRepository metadataData,
    IEnumerable<IExternalMetadataProvider> providers,
    IWorkDetailReadService workDetailReadService,
    EditorHeaderReadService editorHeader,
    EditorProviderNames editorProviderNames)
{
    public async Task<MetadataOutcome<MediaEditorContextDto>> GetAsync(
        Guid entityId,
        Func<CancellationToken, Task<Guid?>> resolveViewerProfileId,
        CancellationToken ct)
    {
        var context = await ResolveEditorScopeContextAsync(entityId, canonicalRepo, libraryItemRepo, metadataData, ct);
        if (context is null)
        {
            return MetadataOutcome.NotFound($"Editor context for {entityId} not found.");
        }

        // The header (universal editor v5): the way around the family, the cover's colours, the editor's numbers and the file facts.
        var header = await editorHeader.GetHeaderAsync(context.LaunchWorkId, await resolveViewerProfileId(ct), ct);

        var fieldScopes = context.Scopes
            .Where(scope => !string.Equals(scope.FieldEntityKind, "File", StringComparison.OrdinalIgnoreCase))
            .DistinctBy(scope => scope.FieldEntityId)
            .ToList();
        var workDetailsByEntity = new Dictionary<Guid, WorkDetailDto>();
        foreach (var scope in fieldScopes)
        {
            var workDetail = await workDetailReadService.GetAsync(scope.FieldEntityId, ct);
            if (workDetail is not null)
            {
                workDetailsByEntity[scope.FieldEntityId] = workDetail;
            }
        }

        var canonicalEntries = workDetailsByEntity.Values
            .SelectMany(EnumerateAllScopedCanonicalValues)
            .ToList();
        var claimsByEntity = await claimRepo.GetByEntitiesAsync(
            canonicalEntries.Select(entry => entry.OwnerEntityId).Distinct().ToList(), ct);
        var providerNames = providers.ToDictionary(provider => provider.ProviderId, provider => provider.Name);
        var fieldSnapshots = new Dictionary<Guid, MediaEditorScopeFieldSnapshotDto>();
        foreach (var scope in fieldScopes)
        {
            var selectedEditionId = context.LaunchWorkId == scope.FieldEntityId ? context.SelectedEditionId : null;
            var selectedAssetId = context.LaunchWorkId == scope.FieldEntityId ? context.SelectedAssetId : null;
            var eligibleCanonical = workDetailsByEntity.TryGetValue(scope.FieldEntityId, out var workDetail)
                ? EnumerateScopedCanonicalValues(
                        workDetail,
                        selectedEditionId,
                        selectedAssetId)
                    .Where(field => !string.IsNullOrWhiteSpace(field.Value.Key)
                        && !string.IsNullOrWhiteSpace(field.Value.Value))
                    .OrderBy(field => field.Value.Key, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(field => field.OwnerEntityKind, StringComparer.OrdinalIgnoreCase)
                    .ToList()
                : [];
            var scopedOwners = workDetail is not null
                ? EnumerateScopedCanonicalOwners(workDetail, selectedEditionId, selectedAssetId).ToList()
                : [];
            var scopedArrays = scopedOwners.Count == 0
                ? new List<MediaEditorScopedFieldArrayDto>()
                : (await canonicalArrayRepo.GetAllByEntitiesAsync(scopedOwners.Select(owner => owner.OwnerEntityId).ToList(), ct))
                    .SelectMany(ownerArrays => ownerArrays.Value.Select(field => new MediaEditorScopedFieldArrayDto
                    {
                        OwnerEntityId = ownerArrays.Key,
                        OwnerEntityKind = scopedOwners.First(owner => owner.OwnerEntityId == ownerArrays.Key).OwnerEntityKind,
                        Key = field.Key,
                        Entries = field.Value
                            .OrderBy(entry => entry.Ordinal)
                            .Select(entry => new MediaEditorScopedArrayEntryDto
                            {
                                Ordinal = entry.Ordinal,
                                Value = entry.Value,
                                ValueQid = entry.ValueQid,
                            })
                            .ToList(),
                    }))
                    .OrderBy(field => scopedOwners.FindIndex(owner => owner.OwnerEntityId == field.OwnerEntityId))
                    .ThenBy(field => field.Key, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            var contributorQids = scopedArrays
                .Where(field => IsCanonicalContributorKey(field.Key))
                .SelectMany(field => field.Entries)
                .Select(entry => entry.ValueQid?.Trim())
                .Where(qid => !string.IsNullOrWhiteSpace(qid))
                .Select(qid => qid!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (contributorQids.Count > 0)
            {
                var peopleByQid = (await personRepo.FindByQidsAsync(contributorQids, ct))
                    .Where(person => !string.IsNullOrWhiteSpace(person.WikidataQid))
                    .GroupBy(person => person.WikidataQid!, StringComparer.OrdinalIgnoreCase)
                    .Where(group => group.Select(person => person.Id).Distinct().Count() == 1)
                    .ToDictionary(group => group.Key, group => group.First().Id, StringComparer.OrdinalIgnoreCase);
                ApplyCanonicalContributorIds(scopedArrays, peopleByQid);
            }
            var values = new List<MediaEditorScopedFieldValueDto>(eligibleCanonical.Count);
            foreach (var entry in eligibleCanonical)
            {
                claimsByEntity.TryGetValue(entry.OwnerEntityId, out var claims);
                claims ??= [];
                var fieldClaims = claims
                    .Where(claim => claim.IsCurrent
                        && string.Equals(claim.ClaimKey, entry.Value.Key, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                var matchingClaims = fieldClaims
                    .Where(claim => string.Equals(claim.ClaimValue, entry.Value.Value, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                var hasWinningProviderId = Guid.TryParse(entry.Value.WinningProviderId, out var winningProviderId);
                values.Add(new MediaEditorScopedFieldValueDto
                {
                    OwnerEntityId = entry.OwnerEntityId,
                    OwnerEntityKind = entry.OwnerEntityKind,
                    Key = entry.Value.Key,
                    Value = entry.Value.Value,
                    ProviderName = hasWinningProviderId && providerNames.TryGetValue(winningProviderId, out var providerName)
                        ? providerName
                        : null,
                    IsUserLocked = matchingClaims.Any(claim => claim.IsUserLocked
                        && (!hasWinningProviderId || claim.ProviderId == winningProviderId)),
                });
            }

            fieldSnapshots[scope.FieldEntityId] = new MediaEditorScopeFieldSnapshotDto
            {
                CanonicalFields = values,
                CanonicalArrays = scopedArrays,
                DisplayOverrides = (await metadataData.GetDisplayOverridesAsync(scope.FieldEntityId, ct))
                    .Where(pair => DetailDisplayOverrideCatalog.IsAllowed(pair.Key))
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase),
                AllowedOverrideKeys = DetailDisplayOverrideCatalog.AllowedKeys.ToList(),
                ParentFieldScopeId = ResolveParentFieldScopeId(context.MediaType, scope.ScopeId, context.Scopes),
            };
        }

        return new MediaEditorContextDto
        {
            LaunchEntityId = context.LaunchEntityId,
            LaunchEntityKind = context.LaunchEntityKind,
            MediaType = context.MediaType,
            EditorMode = context.EditorMode,
            AvailableTabs = context.AvailableTabs.ToList(),
            ContentTabLabel = context.ContentTabLabel,
            SupportsFileTab = context.SupportsFileTab,
            FileMetadataSyncStatus = context.FileMetadataSyncStatus,
            CurrentTargetSummary = ToContract(context.CurrentTargetSummary),
            IdentitySummary = ToContract(context.IdentitySummary, editorProviderNames, header?.Kind),
            IdentityStatus = context.IdentityStatus,
            ArtworkSource = context.ArtworkSource,
            FieldLockMap = new Dictionary<string, bool>(context.FieldLockMap, StringComparer.OrdinalIgnoreCase),
            DisplayOverrideKeys = context.DisplayOverrideKeys.ToList(),
            DisplayOverrides = new Dictionary<string, string>(context.DisplayOverrides, StringComparer.OrdinalIgnoreCase),
            InitialScope = context.InitialScope,
            Header = header,
            Scopes = context.Scopes.Select(scope =>
            {
                var scopeIdentity = context.ScopeIdentitySummaries.TryGetValue(scope.FieldEntityId, out var resolvedScopeIdentity)
                    ? resolvedScopeIdentity
                    : context.IdentitySummary;
                var capabilities = BuildEditorScopeCapabilities(scope, scopeIdentity.QidResolutionMethod);
                return new MediaEditorScopeDto
                {
                    ScopeId = scope.ScopeId,
                    Label = scope.Label,
                    Order = scope.Order,
                    FieldEntityId = scope.FieldEntityId,
                    FieldEntityKind = scope.FieldEntityKind,
                    ArtworkOwnerEntityId = scope.ArtworkOwnerEntityId,
                    ArtworkOwnerEntityKind = scope.ArtworkOwnerEntityKind,
                    DisplayTitle = scope.DisplayTitle,
                    DisplaySubtitle = scope.DisplaySubtitle,
                    BreadcrumbLabel = scope.BreadcrumbLabel,
                    CanonicalTargetGroup = scope.CanonicalTargetGroup,
                    IdentitySummary = ToContract(scopeIdentity, editorProviderNames, header?.Kind),
                    ScopeSummary = scope.ScopeSummary,
                    ReadOnlyHint = scope.ReadOnlyHint,
                    CanEditFields = scope.CanEditFields,
                    CanEditArtwork = scope.CanEditArtwork,
                    ArtworkSlots = ArtworkScopeService.GetScopedArtworkSlots(scope.MediaType, scope.ScopeId).ToList(),
                    ArtworkPresentation = ArtworkScopeService.IsAutomaticGroupScope(scope.ScopeId, scope.MediaType) ? "automatic_group" : "single",
                    AvailableTabs = capabilities.AvailableTabs.ToList(),
                    ContentTabLabel = capabilities.ContentTabLabel,
                    RetailIdentityMode = capabilities.RetailIdentityMode,
                    CanonicalIdentityMode = capabilities.CanonicalIdentityMode,
                    CanonicalIdentityOwnerScopeId = capabilities.CanonicalIdentityOwnerScopeId,
                    IdentityMatchOptional = scope.ScopeId is "episode" or "track",
                    ArtworkMode = capabilities.ArtworkMode,
                    ArtworkOwnerScopeId = capabilities.ArtworkOwnerScopeId,
                    FilesMode = capabilities.FilesMode,
                    HistoryOwnerScopeId = capabilities.HistoryOwnerScopeId,
                    FieldSnapshot = fieldSnapshots.TryGetValue(scope.FieldEntityId, out var fieldSnapshot)
                        ? fieldSnapshot
                        : new MediaEditorScopeFieldSnapshotDto
                        {
                            AllowedOverrideKeys = DetailDisplayOverrideCatalog.AllowedKeys.ToList(),
                        },
                };
            }).ToList(),
        };
    }

    private static MediaEditorTargetSummaryDto ToContract(MediaEditorTargetSummaryEnvelope source) => new()
    {
        Label = source.Label,
        Title = source.Title,
        Subtitle = source.Subtitle,
    };

    // The provider is named the way a person knows it ("Apple Books", "TMDB"), never by its key (universal editor v7 D4).
    private static MediaEditorIdentitySummaryDto ToContract(MediaEditorIdentitySummaryEnvelope source, EditorProviderNames productNames, string? editorKind) => new()
    {
        ProviderName = productNames.ProductName(source.ProviderName, editorKind),
        ProviderItemId = source.ProviderItemId,
        MatchSource = source.MatchSource,
        MatchMethod = source.MatchMethod,
        WikidataQid = source.WikidataQid,
        WikidataStatus = source.WikidataStatus,
        QidResolutionMethod = source.QidResolutionMethod,
        MatchLevel = source.MatchLevel,
        UniverseName = source.UniverseName,
        UniverseQid = source.UniverseQid,
        Stage3Status = source.Stage3Status,
    };
}
