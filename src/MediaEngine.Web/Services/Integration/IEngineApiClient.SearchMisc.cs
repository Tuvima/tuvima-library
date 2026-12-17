using System.Text.Json;
using MediaEngine.Contracts.Collections;
using MediaEngine.Contracts.Details;
using MediaEngine.Contracts.Display;
using MediaEngine.Contracts.Paging;
using MediaEngine.Contracts.Playback;
using MediaEngine.Contracts.Settings;
using MediaEngine.Domain.Models;
using MediaEngine.Web.Models.ViewDTOs;

namespace MediaEngine.Web.Services.Integration;

public partial interface IEngineApiClient
{
    /// <summary>GET /api/v1/display/search - ranked universal search across local media and entities.</summary>
    Task<UniversalSearchResponseDto?> GetUniversalSearchAsync(
        string query,
        int? limit = null,
        CancellationToken ct = default);

    /// <summary>GET /collections/search?q= — full-text search across all works (min 2 chars).</summary>
    Task<List<SearchResultDto>> SearchWorksAsync(
        string query,
        CancellationToken ct = default);

    // ── Metadata search (/metadata/search) ───────────────────────────────

    /// <summary>POST /metadata/search — multi-result metadata search against a specific provider.</summary>
    Task<MetadataSearchResponse?> SearchMetadataAsync(
        string providerName, string query, string? mediaType = null,
        int limit = 25, CancellationToken ct = default);

    // -- Fan-out metadata search (/metadata/search-all) ------------------

    /// <summary>POST /metadata/search-all  -  fan-out search across all eligible providers.</summary>
    Task<FanOutSearchResponse?> SearchMetadataFanOutAsync(
        string query, string? mediaType = null, string? providerId = null,
        int maxResultsPerProvider = 5, CancellationToken ct = default);


    // ── Search results cache (/metadata/{entityId}/search-cache) ────────

    /// <summary>GET /metadata/{entityId}/search-cache — cached fan-out search results (30-day TTL).</summary>
    Task<string?> GetSearchResultsCacheAsync(Guid entityId, CancellationToken ct = default);

    /// <summary>PUT /metadata/{entityId}/search-cache — store fan-out search results.</summary>
    Task SaveSearchResultsCacheAsync(Guid entityId, string resultsJson, CancellationToken ct = default);
    // -- Canonical values (/metadata/canonical/{entityId}) ---------------

    /// <summary>GET /metadata/canonical/{entityId}  -  get all canonical values with provenance.</summary>
    Task<List<CanonicalFieldDto>> GetCanonicalValuesAsync(
        Guid entityId, CancellationToken ct = default);

    // -- Cover from URL (/metadata/{entityId}/cover-from-url) ------------

    /// <summary>POST /metadata/{entityId}/cover-from-url  -  download cover from provider URL.</summary>
    Task<bool> ApplyCoverFromUrlAsync(
        Guid entityId, string imageUrl, CancellationToken ct = default);

    // ── Managed Collections (managed collections surface) ────────────────────────────────────────

    /// <summary>GET /collections/{collectionId}/group-detail — full drill-down view of a content group (album, TV show, book series, movie series).</summary>
    Task<CollectionGroupDetailViewModel?> GetCollectionGroupDetailAsync(Guid collectionId, CancellationToken ct = default);

    /// <summary>GET /collections/artist-detail-by-name?artistName=X — artist drill-down by name (system-view mode).</summary>
    Task<CollectionGroupDetailViewModel?> GetArtistDetailByNameAsync(string artistName, CancellationToken ct = default);

    /// <summary>GET /collections/system-view-detail?groupField=&amp;groupValue=&amp;mediaType=&amp;artistName= — grouped detail for non-routed system views such as music albums/artists.</summary>
    Task<CollectionGroupDetailViewModel?> GetSystemViewGroupDetailAsync(string groupField, string groupValue, string? mediaType = null, string? artistName = null, CancellationToken ct = default);

    /// <summary>GET /collections/managed — all non-Universe collections for the managed collections surface.</summary>
    Task<List<ManagedCollectionViewModel>> GetManagedCollectionsAsync(Guid? profileId = null, CancellationToken ct = default);

    Task<List<CollectionManagementCatalogViewModel>> GetVisibilityCatalogAsync(Guid? profileId = null, CancellationToken ct = default) => GetCollectionCatalogAsync(profileId, ct);
    Task<bool> ChangeCollectionPresentationAsync(Guid id, CollectionPresentationChange change, CancellationToken ct = default) => Task.FromResult(false);
    Task<Guid[]> GetHomeExclusionsAsync(CancellationToken ct = default) => Task.FromResult(Array.Empty<Guid>());
    Task<bool> SetHomeExclusionAsync(Guid id, bool remove, CancellationToken ct = default) => Task.FromResult(false);

    /// <summary>GET /collections/catalog — classified collection data for the Collections hub.</summary>
    Task<List<CollectionManagementCatalogViewModel>> GetCollectionCatalogAsync(Guid? profileId = null, CancellationToken ct = default);

    /// <summary>GET /collections/{id}/summary — one collection's summary for its detail header.</summary>
    Task<CollectionManagementCatalogViewModel?> GetCollectionSummaryAsync(Guid collectionId, Guid? profileId = null, CancellationToken ct = default);

    /// <summary>GET /collections/content-groups — structural collections (albums, TV series, book series, movie series) for grouped browse surfaces.</summary>
    /// <remarks><paramref name="libraryId"/> and <paramref name="unmatched"/> narrow the groups to one library's works and to its Unmatched files, after authorization (the browse tabs).</remarks>
    Task<List<ContentGroupViewModel>> GetContentGroupsAsync(CancellationToken ct = default, Guid? libraryId = null, bool? unmatched = null, string? folder = null);

    /// <summary>GET /collections/system-views?mediaType=&amp;groupField= — system-view collections resolved as grouped content groups where no routed collection detail exists.</summary>
    /// <remarks><paramref name="libraryId"/> and <paramref name="unmatched"/> narrow the groups to one library's works and to its Unmatched files, after authorization (the browse tabs).</remarks>
    Task<List<ContentGroupViewModel>> GetSystemViewGroupsAsync(string? mediaType = null, string? groupField = null, CancellationToken ct = default, Guid? libraryId = null, bool? unmatched = null, string? folder = null);

    /// <summary>GET /collections/{id}/items?limit= — curated items for a collection.</summary>
    Task<List<CollectionItemDto>> GetCollectionItemsAsync(Guid collectionId, int limit = 20, Guid? profileId = null, CancellationToken ct = default);

    /// <summary>GET /collections/media-lookup - search local visible media for collection membership.</summary>
    Task<List<CollectionMediaLookupDto>> LookupCollectionMediaAsync(string? query, Guid? collectionId = null, string? mediaTypes = null, int offset = 0, int limit = 24, Guid? profileId = null, CancellationToken ct = default);

    /// <summary>POST /collections/{id}/items — add a work to a playlist.</summary>
    Task<bool> AddCollectionItemAsync(Guid collectionId, Guid workId, Guid? profileId = null, CancellationToken ct = default);

    /// <summary>DELETE /collections/{id}/items/{itemId} — remove a work from a playlist.</summary>
    Task<bool> RemoveCollectionItemAsync(Guid collectionId, Guid itemId, Guid? profileId = null, CancellationToken ct = default);

    /// <summary>POST /collections/{id}/items with work_ids — add several works at once; null on failure, else how many were added and how many were already there.</summary>
    Task<CollectionItemsAddedResponse?> AddCollectionItemsAsync(Guid collectionId, IReadOnlyList<Guid> workIds, Guid? profileId = null, CancellationToken ct = default);

    /// <summary>PUT /collections/{id}/items/{itemId}/move - move one playlist item to a position (1 is the top), to the top or to the bottom, at any playlist size.</summary>
    Task<bool> MoveCollectionItemAsync(Guid collectionId, Guid itemId, CollectionItemMoveRequest move, Guid? profileId = null, CancellationToken ct = default);

    /// <summary>
    /// Brings a playlist to <paramref name="newOrder"/> (from <paramref name="currentOrder"/>, both item ids) with the fewest
    /// <see cref="MoveCollectionItemAsync"/> calls: one for a drag or Move to top, more for a larger rearrangement.
    /// </summary>
    Task<bool> ApplyCollectionItemOrderAsync(Guid collectionId, IReadOnlyList<Guid> currentOrder, IReadOnlyList<Guid> newOrder, Guid? profileId = null, CancellationToken ct = default);

    /// <summary>POST /collections/{id}/duplicate - copy a playlist with its items in order; returns the new playlist, or null on failure.</summary>
    Task<ManagedCollectionDto?> DuplicateCollectionAsync(Guid collectionId, string? name = null, Guid? profileId = null, CancellationToken ct = default);

    /// <summary>PUT /collections/{id}/pinned - pin or unpin a playlist for the active profile only.</summary>
    Task<bool> SetCollectionPinnedAsync(Guid collectionId, bool pinned, Guid? profileId = null, CancellationToken ct = default);

    /// <summary>PUT /collections/{id}/enabled — toggle collection enabled state.</summary>
    Task<bool> UpdateCollectionEnabledAsync(Guid collectionId, bool enabled, CancellationToken ct = default);

    /// <summary>PUT /collections/{id}/featured — toggle collection featured state.</summary>
    Task<bool> UpdateCollectionFeaturedAsync(Guid collectionId, bool featured, CancellationToken ct = default);

    /// <summary>POST /collections/preview — evaluate rules without saving.</summary>
    Task<CollectionPreviewResult?> PreviewCollectionRulesAsync(CollectionRuleDefinitionViewModel definition, string? sortField, string sortDirection, string? query = null, int limit = 20, CancellationToken ct = default, string? secondarySortField = null, string? secondarySortDirection = null);

    Task<IReadOnlyList<CollectionRuleValueDto>> GetCollectionEntityFieldValuesAsync(string field, string? query = null, int limit = 100, CancellationToken ct = default, IReadOnlyList<string>? mediaTypes = null);
    Task<IReadOnlyList<string>> GetCollectionFieldValuesAsync(string field, string? query = null, int limit = 100, CancellationToken ct = default, IReadOnlyList<string>? mediaTypes = null);

    /// <summary>POST /collections — create a new collection.</summary>
    Task<Guid?> CreateCollectionAndReturnIdAsync(string name, string? description, string? iconName, string collectionType, CollectionRuleDefinitionViewModel definition, string? sortField, string sortDirection, string visibility, Guid? profileId = null, CancellationToken ct = default, string? secondarySortField = null, string? secondarySortDirection = null, string membershipMode = "Manual", string primaryArea = "Mixed", string ownerKind = "Profile", string audience = "Private", IReadOnlyList<Guid>? selectedProfileIds = null, IReadOnlyList<Guid>? workIds = null, int minItems = 0, int maxItems = 0, string? seasonFrom = null, string? seasonTo = null, IReadOnlyList<string>? showOn = null, Guid[][]? positions = null);

    Task<Guid?> CreateCollectionWithItemsAsync(string name, string? description, string? iconName, string collectionType, CollectionRuleDefinitionViewModel definition, string? sortField, string sortDirection, string visibility, IReadOnlyList<Guid> workIds, Guid? profileId = null, CancellationToken ct = default, string? secondarySortField = null, string? secondarySortDirection = null);

    Task<bool> CreateCollectionAsync(string name, string? description, string? iconName, string collectionType, CollectionRuleDefinitionViewModel definition, string? sortField, string sortDirection, string visibility, Guid? profileId = null, CancellationToken ct = default, string? secondarySortField = null, string? secondarySortDirection = null);

    /// <summary>PUT /collections/{id} — update a collection.</summary>
    Task<bool> UpdateCollectionAsync(Guid collectionId, string? name, string? description, string? iconName, CollectionRuleDefinitionViewModel? definition, string? visibility, string? sortField, string? sortDirection, bool? isEnabled, bool? isFeatured, Guid? profileId = null, CancellationToken ct = default, string? secondarySortField = null, string? secondarySortDirection = null, string? membershipMode = null, string? primaryArea = null, string? ownerKind = null, string? audience = null, IReadOnlyList<Guid>? selectedProfileIds = null, IReadOnlyList<Guid>? workIds = null, int? minItems = null, int? maxItems = null, string? seasonFrom = null, string? seasonTo = null, IReadOnlyList<string>? showOn = null, Guid[][]? positions = null);

    /// <summary>
    /// GET /collections/{id}/placements — the places (home, watch, read, listen) the collection is shown as a lane.
    /// Null when the Engine could not be read, so a save never mistakes a failed read for "shown nowhere".
    /// </summary>
    Task<IReadOnlyList<string>?> GetCollectionShowOnAsync(Guid collectionId, CancellationToken ct = default);

    Task<bool> DeleteCollectionAsync(Guid collectionId, Guid? profileId = null, CancellationToken ct = default);

    /// <summary>GET /collections/packs - the starter packs and what each would create from this library.</summary>
    Task<IReadOnlyList<CollectionPackSummaryDto>> GetCollectionPacksAsync(IReadOnlyList<string>? mediaTypes = null, CancellationToken ct = default);

    /// <summary>POST /collections/packs - create the collections of the chosen packs.</summary>
    Task<CollectionPackCreateResponse?> CreateCollectionPacksAsync(CollectionPackCreateRequest request, Guid? profileId = null, CancellationToken ct = default);

    /// <summary>POST /collections/packs/preview-file - what a pack file would create here.</summary>
    Task<CollectionPackSummaryDto?> PreviewCollectionPackFileAsync(string content, CancellationToken ct = default);

    /// <summary>GET /collections/{id}/pack-file - a set written out as a pack file.</summary>
    Task<CollectionPackExportResponse?> ExportCollectionSetAsync(Guid setId, Guid? profileId = null, CancellationToken ct = default);

    /// <summary>DELETE /collections/{id}/set - remove a set with its collections and where they were shown.</summary>
    Task<CollectionSetRemovedResponse?> RemoveCollectionSetAsync(Guid setId, Guid? profileId = null, CancellationToken ct = default);

    Task<bool> UploadCollectionArtworkAsync(Guid collectionId, string slot, Stream fileStream, string fileName, Guid? profileId = null, CancellationToken ct = default);
    Task<bool> DeleteCollectionArtworkAsync(Guid collectionId, string slot, Guid? profileId = null, CancellationToken ct = default);

}
