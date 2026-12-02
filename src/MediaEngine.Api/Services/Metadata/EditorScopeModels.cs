using System.Text.Json.Serialization;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Details.Internals;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Collections;
using MediaEngine.Contracts.Metadata;
using MediaEngine.Domain;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using EditorLaunchContext = MediaEngine.Domain.Models.MetadataEditorLaunchContext;
using ProviderArtworkRefreshEnvelope = MediaEngine.Contracts.Metadata.ProviderArtworkRefreshDto;

namespace MediaEngine.Api.Services.Metadata;

    internal sealed record MediaEditorTargetSummaryEnvelope(
        [property: JsonPropertyName("label")] string Label,
        [property: JsonPropertyName("title")] string Title,
        [property: JsonPropertyName("subtitle")] string? Subtitle);
    internal sealed record MediaEditorIdentitySummaryEnvelope(
        [property: JsonPropertyName("provider_name")] string? ProviderName,
        [property: JsonPropertyName("provider_item_id")] string? ProviderItemId,
        [property: JsonPropertyName("match_source")] string? MatchSource,
        [property: JsonPropertyName("match_method")] string? MatchMethod,
        [property: JsonPropertyName("wikidata_qid")] string? WikidataQid,
        [property: JsonPropertyName("wikidata_status")] string? WikidataStatus,
        [property: JsonPropertyName("qid_resolution_method")] string? QidResolutionMethod,
        [property: JsonPropertyName("match_level")] string? MatchLevel,
        [property: JsonPropertyName("universe_name")] string? UniverseName,
        [property: JsonPropertyName("universe_qid")] string? UniverseQid,
        [property: JsonPropertyName("stage3_status")] string? Stage3Status);
    internal sealed record ProviderArtworkRefreshTarget(
        Guid? RepresentativeAssetId,
        string? WorkQid,
        string? CoverUrl,
        ProviderArtworkRefreshEnvelope? Skipped)
    {
        public static ProviderArtworkRefreshTarget Skip(ProviderArtworkRefreshEnvelope envelope) =>
            new(null, null, null, envelope);
    }
    internal sealed record EditorScopeContext(
        Guid LaunchEntityId,
        string LaunchEntityKind,
        Guid LaunchWorkId,
        Guid? SelectedEditionId,
        Guid? SelectedAssetId,
        string MediaType,
        string EditorMode,
        IReadOnlyList<string> AvailableTabs,
        string? ContentTabLabel,
        bool SupportsFileTab,
        string FileMetadataSyncStatus,
        MediaEditorTargetSummaryEnvelope CurrentTargetSummary,
        MediaEditorIdentitySummaryEnvelope IdentitySummary,
        IReadOnlyDictionary<string, bool> FieldLockMap,
        IReadOnlyList<string> DisplayOverrideKeys,
        IReadOnlyDictionary<string, string> DisplayOverrides,
        string InitialScope,
        IReadOnlyList<EditorScopeResolution> Scopes,
        IReadOnlyDictionary<Guid, MediaEditorIdentitySummaryEnvelope> ScopeIdentitySummaries,
        string? IdentityStatus,
        string? ArtworkSource);
    internal sealed record EditorScopeResolution(
        string ScopeId,
        string Label,
        int Order,
        Guid FieldEntityId,
        string FieldEntityKind,
        Guid? ArtworkOwnerEntityId,
        string? ArtworkOwnerEntityKind,
        string DisplayTitle,
        string? DisplaySubtitle,
        string BreadcrumbLabel,
        string CanonicalTargetGroup,
        string? ScopeSummary,
        string? ReadOnlyHint,
        bool CanEditFields,
        bool CanEditArtwork,
        string MediaType,
        string? ArtworkFolderPath,
        string? RepresentativeMediaFilePath);
    internal sealed record EditorTargetCapabilities(
        IReadOnlyList<string> AvailableTabs,
        string? ContentTabLabel,
        string RetailIdentityMode,
        string CanonicalIdentityMode,
        string? CanonicalIdentityOwnerScopeId,
        string ArtworkMode,
        string? ArtworkOwnerScopeId,
        string FilesMode,
        string? HistoryOwnerScopeId);
