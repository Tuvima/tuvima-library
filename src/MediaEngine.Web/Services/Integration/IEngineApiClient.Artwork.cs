using MediaEngine.Contracts.Artwork;

namespace MediaEngine.Web.Services.Integration;

public partial interface IEngineApiClient
{
    Task<ProviderArtworkDiscoveryDto?> DiscoverProviderArtworkAsync(Guid entityId, string scope, string role, CancellationToken ct = default);
    Task<ProviderArtworkDiscoveryDto?> DiscoverProviderArtworkAsync(Guid entityId, string scope, string role,
        ProviderArtworkDiscoveryRequestDto request, CancellationToken ct = default);
    Task<ProviderArtworkImportResultDto?> ImportProviderArtworkAsync(Guid entityId, string scope, string role, IReadOnlyList<string> ids, CancellationToken ct = default);
    Task<ArtworkBrowsePageDto?> GetArtworkLibraryAsync(
        string? entityKind = null,
        string? artworkType = null,
        string? search = null,
        string? browseAs = null,
        string? mediaType = null,
        string? artworkState = null,
        string? sort = null,
        int offset = 0,
        int limit = 48,
        CancellationToken ct = default);

    Task<ArtworkAssetPageDto?> GetArtworkAssetsAsync(string? search = null, string? role = null, string? aspect = null, Guid? targetEntityId = null, int offset = 0, int limit = 48, CancellationToken ct = default);
    Task<ArtworkAssetPageDto?> GetArtworkAssetsAsync(ArtworkAssetQuery request, CancellationToken ct = default);
    Task<IReadOnlyList<ArtworkLibraryItemDto>> GetUniverseArtworkHierarchyAsync(Guid collectionId, CancellationToken ct = default);
    Task<ArtworkSearchDto?> SearchArtworkAsync(Guid entityId, string query, string sourceType, string role, CancellationToken ct = default, string? provider = null);
    Task<bool> SetLogoVisibleAsync(Guid entityId, bool visible, CancellationToken ct = default);
    Task<ArtworkEntityWorkspaceDto?> GetEntityArtworkAsync(string entityType, Guid entityId, string? mediaType = null, string? groupKind = null, IReadOnlyList<string>? assetTypes = null, CancellationToken ct = default);
    Task<EffectiveArtworkSelection?> GetEffectiveWorkArtworkAsync(Guid workId, string role, string? sourceAssetType = null, CancellationToken ct = default);
    Task<EffectiveArtworkSelection?> GetEffectiveOwnedAssetCoverAsync(Guid assetId, CancellationToken ct = default);
    Task<ArtworkWritebackStatusDto?> GetArtworkWritebackStatusAsync(Guid mediaAssetId, CancellationToken ct = default);
    Task<IReadOnlyList<ArtworkWritebackStatusDto>> GetArtworkWritebackStatusesAsync(IReadOnlyList<Guid> mediaAssetIds, CancellationToken ct = default);
    Task<ArtworkWritebackStatusDto?> RetryArtworkWritebackAsync(Guid mediaAssetId, CancellationToken ct = default);
    Task<ArtworkWritebackSettingsDto?> GetArtworkWritebackSettingsAsync(CancellationToken ct = default);
    Task<ArtworkWritebackSettingsDto?> UpdateArtworkWritebackSettingsAsync(UpdateArtworkWritebackSettingsDto settings, CancellationToken ct = default);
    Task<ArtworkEntityWorkspaceDto?> LinkArtworkAssetAsync(string entityType, Guid entityId, ArtworkLinkRequest request, CancellationToken ct = default);
    Task<ArtworkAssetDto?> AddArtworkFromUrlAsync(string entityType, Guid entityId, ArtworkFromUrlRequest request, CancellationToken ct = default);
    Task<ArtworkAssetDto?> UploadCanonicalArtworkAsync(string entityType, Guid entityId, string role, Stream stream, string fileName, string? entityLabel = null, string? mediaType = null, string? year = null, string? sourceAssetType = null, bool preferred = true, CancellationToken ct = default);
    Task<bool> RemoveArtworkLinkAsync(Guid linkId, CancellationToken ct = default);

    /// <summary>The frames taken from the item's video, for the Artwork tab's "Frames from the video" strip; null when the Engine did not answer.</summary>
    Task<VideoFramesDto?> GetVideoFramesAsync(Guid entityId, string scope, CancellationToken ct = default);

    /// <summary>Saves one frame of the item's video as an unchosen picture of the item for a slot; the picker then chooses it. Null when it could not be saved.</summary>
    Task<ArtworkAssetDto?> UseVideoFrameAsync(Guid entityId, string scope, string frameId, string slot, CancellationToken ct = default);
}
