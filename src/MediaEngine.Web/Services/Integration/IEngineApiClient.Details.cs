using System.Text.Json;
using MediaEngine.Contracts.Details;
using MediaEngine.Contracts.Display;
using MediaEngine.Contracts.Items;
using MediaEngine.Contracts.Metadata;
using MediaEngine.Contracts.Paging;
using MediaEngine.Contracts.Playback;
using MediaEngine.Contracts.Settings;
using MediaEngine.Domain.Models;
using MediaEngine.Web.Models.ViewDTOs;

namespace MediaEngine.Web.Services.Integration;

public partial interface IEngineApiClient
{
    /// <summary>GET /collections — full collection list with works and canonical values.</summary>
    Task<List<CollectionViewModel>> GetCollectionsAsync(CancellationToken ct = default);

    /// <summary>GET /library/works — paged flat list of works with canonical values (excludes staging).</summary>
    Task<List<WorkViewModel>> GetLibraryWorksAsync(int offset = 0, int limit = 500, CancellationToken ct = default);

    /// <summary>GET /works/{id} — one work with editions and assets.</summary>
    Task<WorkDetailViewModel?> GetWorkDetailAsync(Guid workId, CancellationToken ct = default);

    /// <summary>GET /works/{id}/editions — editions and assets for one work.</summary>
    Task<List<EditionViewModel>> GetWorkEditionsAsync(Guid workId, CancellationToken ct = default);

    /// <summary>GET /api/details/{entityType}/{id}?context=... - unified detail-page model.</summary>
    Task<DetailPageViewModel?> GetDetailPageAsync(
        DetailEntityType entityType,
        Guid id,
        DetailPresentationContext context = DetailPresentationContext.Default,
        string? containerId = null,
        SequenceWindowQuery? sequence = null,
        CancellationToken ct = default);

    /// <summary>
    /// Same request as <see cref="GetDetailPageAsync"/>, but says why a load failed (not found, not allowed,
    /// or the Engine could not be reached) so the detail route can show a distinct state for each.
    /// </summary>
    Task<DetailPageLoadResult> LoadDetailPageAsync(
        DetailEntityType entityType,
        Guid id,
        DetailPresentationContext context = DetailPresentationContext.Default,
        string? containerId = null,
        SequenceWindowQuery? sequence = null,
        CancellationToken ct = default);

    Task<MusicAlbumCompanionViewModel?> GetAlbumMoreByAsync(Guid albumId, CancellationToken ct);

    Task<bool> SetDefaultSequenceAsync(
        DetailEntityType entityType,
        Guid id,
        string containerId,
        string? containerTitle = null,
        CancellationToken ct = default);

    // ── Item preferences (/library/items/{entityId}/preferences) ────────────

    /// <summary>PUT /library/items/{entityId}/preferences - save user-preferred fields without replacing external IDs.</summary>
    Task<bool> SaveItemPreferencesAsync(Guid entityId, Dictionary<string, string> fields, CancellationToken ct = default);

    // ── Cover Art Upload ───────────────────────────────────────────────────

    /// <summary>POST /metadata/{entityId}/cover — upload cover art for a media asset.</summary>
    Task<bool> UploadCoverAsync(Guid entityId, Stream fileStream, string fileName, CancellationToken ct = default);

    /// <summary>GET /metadata/{entityId}/editor-context — resolve scope-aware editor context.</summary>
    Task<MediaEditorContextDto?> GetMediaEditorContextAsync(Guid entityId, CancellationToken ct = default);

    /// <summary>GET /metadata/{entityId}/navigator — resolve a series-aware media editor navigator. <paramref name="structureOnly"/> asks for just the root and its parents (seasons, albums, series), each with its matched state, so the family tree can page the files in itself.</summary>
    Task<MediaEditorNavigatorDto?> GetMediaEditorNavigatorAsync(Guid entityId, bool structureOnly = false, CancellationToken ct = default);

    /// <summary>GET /metadata/{entityId}/work-versions — bounded Work/Edition/Asset selector preserving launch identity.</summary>
    Task<MediaEditorWorkVersionSelectorDto?> GetMediaEditorWorkVersionsAsync(Guid entityId, CancellationToken ct = default);

    /// <summary>GET /metadata/{entityId}/owned-children — page local children for parent identity correction.</summary>
    Task<MediaEditorOwnedChildSearchDto?> GetMediaEditorOwnedChildrenAsync(
        Guid entityId, string? query = null, int page = 1, int pageSize = 50,
        int? season = null, int? disc = null, int? volume = null,
        string? matchStatus = null, string? fileStatus = null, bool directOnly = false, CancellationToken ct = default);

    /// <summary>Freeze every matching authorized owned-file ID and revision for explicit selection.</summary>
    Task<MediaEditorOwnedChildSelectionSnapshotDto?> GetMediaEditorOwnedChildSelectionSnapshotAsync(
        Guid entityId, string? query = null, int? season = null, int? disc = null, int? volume = null,
        string? matchStatus = null, string? fileStatus = null, CancellationToken ct = default);

    /// <summary>Read-only parent-first episode or exact-release track pairing preview.</summary>
    Task<MediaEditorPairingPreviewDto?> PreviewMediaEditorPairingAsync(
        Guid entityId, MediaEditorPairingPreviewRequestDto request, CancellationToken ct = default);

    /// <summary>Search the reviewed TV show's frozen episode catalogue for one selected file.</summary>
    Task<MediaEditorPairingChildSearchDto?> SearchMediaEditorPairingChildrenAsync(
        Guid entityId, MediaEditorPairingChildSearchRequestDto request, CancellationToken ct = default);

    /// <summary>Save an explicitly reviewed, token-backed TV pairing plan.</summary>
    Task<MediaEditorPairingSaveResultDto?> SaveMediaEditorPairingAsync(
        Guid entityId, MediaEditorPairingSaveRequestDto request, CancellationToken ct = default);

    /// <summary>Episodes a TV file covers, plus the other episodes of its season it could cover.</summary>
    Task<MediaEditorFileCoverageDto?> GetMediaEditorFileCoverageAsync(
        Guid entityId, Guid assetId, CancellationToken ct = default);

    /// <summary>Replace the full list of episodes one TV file covers.</summary>
    Task<MediaEditorFileCoverageDto?> SaveMediaEditorFileCoverageAsync(
        Guid entityId, MediaEditorFileCoverageSaveRequestDto request, CancellationToken ct = default);

    /// <summary>Review one managed episode still and the complete post-pairing file impact.</summary>
    Task<MediaEditorPairingArtworkPreviewDto?> PreviewMediaEditorPairingArtworkAsync(
        Guid entityId, MediaEditorPairingArtworkPreviewRequestDto request, CancellationToken ct = default);

    /// <summary>Review one same-show TV show/season preference and its full affected-file set.</summary>
    Task<MediaEditorPairingSharedArtworkPreviewDto?> PreviewMediaEditorPairingSharedArtworkAsync(
        Guid entityId, MediaEditorPairingSharedArtworkPreviewRequestDto request, CancellationToken ct = default);

    /// <summary>Review an Edition-level cover preference and its complete inheriting file set.</summary>
    Task<MediaEditorEditionCoverPreviewDto?> PreviewMediaEditorEditionCoverAsync(
        Guid entityId, MediaEditorEditionCoverPreviewRequestDto request, CancellationToken ct = default);

    /// <summary>Save a previously reviewed Edition-level cover preference.</summary>
    Task<MediaEditorEditionCoverSaveResultDto?> SaveMediaEditorEditionCoverAsync(
        Guid entityId, MediaEditorEditionCoverSaveRequestDto request, CancellationToken ct = default);

    /// <summary>GET /metadata/{entityId}/series-placement — the Series a Work is on, the Series that list it, and a search over other Series of its media type.</summary>
    Task<SeriesPlacementDto?> GetSeriesPlacementAsync(Guid entityId, string? query = null, CancellationToken ct = default);

    /// <summary>PUT /metadata/{entityId}/series-placement — save a person's Series choice as a lock (null collection = "Not in a Series"), or release it so the Library decides again.</summary>
    Task<SeriesPlacementDto?> SaveSeriesPlacementAsync(Guid entityId, Guid? collectionId, bool locked, CancellationToken ct = default);

    /// <summary>POST /metadata/{entityId}/membership-preview — preview hierarchy changes before applying them.</summary>
    Task<MediaEditorMembershipPreviewDto?> PreviewMediaEditorMembershipAsync(
        Guid entityId,
        MediaEditorMembershipPreviewRequestDto request,
        CancellationToken ct = default);

    /// <summary>PUT /library/items/{entityId}/display-overrides — save presentation-only display overrides.</summary>
    Task<bool> SaveItemDisplayOverridesAsync(Guid entityId, Dictionary<string, string> fields, CancellationToken ct = default);
    /// <summary>GET /library/items/{entityId}/explicit — whether the item is marked Explicit, and whether it can be at all.</summary>
    Task<MediaEngine.Contracts.Items.ItemExplicitResponse?> GetItemExplicitAsync(Guid entityId, CancellationToken ct = default);
    /// <summary>PUT /library/items/{entityId}/explicit — mark an item or series Explicit, or remove the mark.</summary>
    Task<bool> SaveItemExplicitAsync(Guid entityId, bool isExplicit, CancellationToken ct = default);
    /// <summary>GET /library/items/{entityId}/video-order — the videos of a series (or each section) in their shown order.</summary>
    Task<MediaEngine.Contracts.Items.VideoOrderResponse?> GetVideoOrderAsync(Guid entityId, CancellationToken ct = default);
    /// <summary>PUT /library/items/{entityId}/video-order — put the videos of a series in a new order; files are never renamed.</summary>
    Task<bool> SaveVideoOrderAsync(Guid entityId, Guid parentId, IReadOnlyList<Guid> orderedIds, CancellationToken ct = default);
    /// <summary>POST /library/items/{entityId}/video-rename — rename the files of a series to match its order. Managed folders only; null when refused.</summary>
    Task<MediaEngine.Contracts.Items.VideoRenameResponse?> RenameVideoFilesToOrderAsync(Guid entityId, Guid parentId, CancellationToken ct = default);
    /// <summary>GET /library/items/{entityId}/video-series — whether a video stands alone or is in a series, and the series it could join.</summary>
    Task<MediaEngine.Contracts.Items.VideoSeriesStateResponse?> GetVideoSeriesAsync(Guid entityId, CancellationToken ct = default);

    /// <summary>Where a video's file goes when it joins <paramref name="targetId"/>, starts the series named by <paramref name="token"/> or stands alone (universal editor v6, D24). A read; null when the Engine cannot say.</summary>
    Task<MediaEngine.Contracts.Editing.EditorVideoSeriesPlacementDto?> GetVideoSeriesPlacementAsync(Guid entityId, string? targetId, string? token, CancellationToken ct = default);
    /// <summary>PUT /library/items/{entityId}/video-series — put a standalone video in a series (existing, or new with a name); files never move.</summary>
    Task<bool> PromoteVideoToSeriesAsync(Guid entityId, Guid? seriesId, string? newSeriesName, CancellationToken ct = default);
    /// <summary>GET /library/items/{entityId}/video-identify — whether a video has been matched online, and whether its library allows the lookup.</summary>
    Task<MediaEngine.Contracts.Items.VideoIdentifyStateResponse?> GetVideoIdentifyStateAsync(Guid entityId, CancellationToken ct = default);
    /// <summary>POST /library/items/{entityId}/video-identify — look a video up on YouTube from a pasted link or ID; null when nothing matched or it is switched off.</summary>
    Task<MediaEngine.Contracts.Items.VideoIdentifyResponse?> IdentifyVideoFromLinkAsync(Guid entityId, string link, CancellationToken ct = default);
    /// <summary>POST /library/items/{entityId}/video-series/remove — take a video out of its series; files never move.</summary>
    Task<bool> RemoveVideoFromSeriesAsync(Guid entityId, CancellationToken ct = default);
    /// <summary>GET /library/items/recycle-bin — the files waiting in the recycle bin.</summary>
    /// <summary>The Recycle bin as the signed-in profile may see it; <paramref name="mediaType"/> narrows it to one library type.</summary>
    Task<RecycleBinSummaryDto?> GetRecycleBinSummaryAsync(string? mediaType = null, CancellationToken ct = default);

    /// <summary>Asks the administrators to keep an item that is in the Recycle bin.</summary>
    Task<bool> AskToKeepFromRecycleBinAsync(Guid id, CancellationToken ct = default);

    /// <summary>Removes one item in the Recycle bin from the disk for good (administrators).</summary>
    Task<bool> DeleteFromRecycleBinNowAsync(Guid id, CancellationToken ct = default);
    /// <summary>POST /library/items/recycle-bin/{id}/restore — put a file back where it was.</summary>
    Task<bool> RestoreFromRecycleBinAsync(Guid id, CancellationToken ct = default);
    /// <summary>POST /library/items/recycle-bin/empty — remove every file in the bin from the disk for good.</summary>
    Task<bool> EmptyRecycleBinAsync(CancellationToken ct = default);
    Task<bool> SaveCollectionDisplayOverridesAsync(Guid collectionId, Dictionary<string, string> fields, CancellationToken ct = default);
    Task<MediaEngine.Contracts.Items.ItemEditorPreferencesResponse?> GetItemEditorPreferencesAsync(Guid entityId, Guid profileId, CancellationToken ct = default);
    Task<ItemEditorPreferencesSaveResultDto> SaveItemEditorPreferencesAsync(Guid entityId, Guid profileId, MediaEngine.Contracts.Items.ItemEditorPreferencesRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<string>> GetItemEditorSuggestionsAsync(string field, Guid? profileId = null, CancellationToken ct = default);

    /// <summary>GET /metadata/{entityId}/artwork/{scopeId} — load exact artwork for one editor scope.</summary>
    Task<ArtworkEditorDto?> GetScopeArtworkAsync(Guid entityId, string scopeId, CancellationToken ct = default);

    Task<ProviderArtworkRefreshDto?> RefreshScopeProviderArtworkAsync(Guid entityId, string scopeId, CancellationToken ct = default);

    /// <summary>POST /metadata/{entityId}/artwork/{scopeId}/{assetType} — append a new artwork variant for a scope owner.</summary>
    Task<bool> UploadScopeArtworkVariantAsync(Guid entityId, string scopeId, string assetType, Stream fileStream, string fileName, CancellationToken ct = default);

    /// <summary>POST /metadata/{entityId}/artwork/{scopeId}/{assetType}/from-url — append a new artwork variant for a scope owner from a remote image URL.</summary>
    Task<bool> UploadScopeArtworkFromUrlAsync(Guid entityId, string scopeId, string assetType, string imageUrl, CancellationToken ct = default);

    /// <summary>PUT /metadata/artwork/{variantId}/preferred — set the preferred artwork variant.</summary>
    Task<bool> SetPreferredArtworkAsync(Guid variantId, CancellationToken ct = default);

    /// <summary>DELETE /metadata/artwork/{variantId} — remove an artwork variant from the current item.</summary>
    Task<bool> DeleteArtworkAsync(Guid variantId, CancellationToken ct = default);

    // ── Parent Collection hierarchy (/collections/parents, /collections/{id}/children, /collections/{id}/parent) ──

    /// <summary>GET /collections/parents — returns all Parent Collections (franchise-level groupings).</summary>
    Task<List<CollectionViewModel>> GetParentCollectionsAsync(CancellationToken ct = default);

    /// <summary>GET /collections/{id}/children — returns child Collections of the given Parent Collection.</summary>
    Task<List<CollectionViewModel>> GetChildCollectionsAsync(Guid parentCollectionId, CancellationToken ct = default);

    /// <summary>GET /collections/{id}/parent — returns the Parent Collection of the given Collection, if any.</summary>
    Task<CollectionViewModel?> GetParentCollectionAsync(Guid collectionId, CancellationToken ct = default);

    // ── Library Overview ──

    /// <summary>GET /library/overview - aggregated operational health summary.</summary>
    Task<LibraryOverviewDto?> GetLibraryOverviewAsync(CancellationToken ct = default);

}
