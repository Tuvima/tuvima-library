using MediaEngine.Application.ReadModels;
using MediaEngine.Contracts.Collections;
using MediaEngine.Contracts.Search;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Models;
using MediaEngine.Storage.Display;

namespace MediaEngine.Application.Services;

public sealed record MusicAlbumSelection(ContentGroupDto Group, IReadOnlyList<Guid> TrackIds, IReadOnlySet<Guid> RootIds);

public interface ICollectionBrowseReadService
{
    Task<List<CollectionDto>> GetAllAsync(CancellationToken ct);
    Task<Guid?> GetRootWorkIdAsync(Guid workId, CancellationToken ct);
    Task<Guid?> GetRepresentativeAssetIdAsync(Guid workId, CancellationToken ct);
    Task<Dictionary<Guid, Guid?>> GetPrimaryAssetIdsAsync(IEnumerable<Guid> workIds, CancellationToken ct);
    Task<CollectionPaletteReadModel?> GetAssetPaletteAsync(Guid entityId, CancellationToken ct);
    Task<IReadOnlyList<CollectionArtistWorkReadModel>> GetArtistWorksAsync(string artistName, CancellationToken ct);
    Task<IReadOnlyList<CollectionSystemViewDetailWorkReadModel>> GetSystemViewDetailWorksAsync(
        string groupField,
        string groupValue,
        string? mediaType,
        string? artistName,
        CancellationToken ct, Guid? rootWorkId = null);
    IReadOnlyList<Guid> EvaluateRules(
        CollectionRuleDefinition definition,
        string? sortField = null,
        string sortDirection = "desc",
        int limit = 0,
        string? query = null,
        string? secondarySortField = null,
        string? secondarySortDirection = null,
        Guid? viewerProfileId = null);
    Task<IReadOnlyList<string>> GetFieldValuesAsync(string field, string? query, int limit, CancellationToken ct);
    /// <summary>The same distinct values, limited to those used by titles of the given media types (null or empty means every type).</summary>
    Task<IReadOnlyList<string>> GetFieldValuesAsync(string field, string? query, int limit, IReadOnlyList<string>? mediaTypes, CancellationToken ct)
        => GetFieldValuesAsync(field, query, limit, ct);
    Task<IReadOnlyList<CollectionRuleValueDto>> GetEntityFieldValuesAsync(string field, string? query, int limit, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<CollectionRuleValueDto>>([]);
    /// <summary>The same entity values, limited to those used by titles of the given media types (null or empty means every type).</summary>
    Task<IReadOnlyList<CollectionRuleValueDto>> GetEntityFieldValuesAsync(string field, string? query, int limit, IReadOnlyList<string>? mediaTypes, CancellationToken ct)
        => GetEntityFieldValuesAsync(field, query, limit, ct);
    Task<List<ContentGroupDto>> GetSystemViewGroupsAsync(
        string? mediaType,
        string? groupField,
        CancellationToken ct,
        IReadOnlySet<Guid>? allowedWorkIds = null);

    /// <summary>
    /// Finds the Music album group that contains the album root <paramref name="rootWorkId"/>.
    /// Album groups merge roots that share a name (one album split across roots), so a root that is not
    /// the group's representative id still resolves to its group. Returns <c>null</c> when no album group holds it.
    /// </summary>
    async Task<ContentGroupDto?> GetMusicAlbumGroupForRootAsync(Guid rootWorkId, CancellationToken ct) =>
        (await SelectMusicAlbumAsync(rootWorkId, null, ct))?.Group;

    Task<MusicAlbumSelection?> SelectMusicAlbumAsync(Guid rootWorkId, IReadOnlySet<Guid>? allowedWorkIds, CancellationToken ct,
        IReadOnlyList<DisplayWorkRow>? scopedTracks = null)
        => Task.FromResult<MusicAlbumSelection?>(null);

    Task<IReadOnlyList<CollectionSystemViewDetailWorkReadModel>> GetMusicAlbumTracksAsync(IReadOnlyList<Guid> trackIds, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<CollectionSystemViewDetailWorkReadModel>>([]);

    Task<List<ContentGroupDto>> GetMusicAlbumsForRootsAsync(IReadOnlySet<Guid> roots, IReadOnlyList<DisplayWorkRow>? allowedTracks, CancellationToken ct)
        => Task.FromResult(new List<ContentGroupDto>());
}

public interface ICollectionMediaLookupReadService
{
    Task<List<CollectionMediaLookupDto>> LookupAsync(
        string? query,
        string? mediaTypes,
        IReadOnlySet<Guid> existingWorkIds,
        IReadOnlySet<Guid> allowedWorkIds,
        int? offset,
        int? limit,
        CancellationToken ct);

    /// <param name="allowedWorkIds">
    /// When given, the file that stands in for a root (its cover, title and creator fallbacks) comes only from works in
    /// this set, so a restricted child never shows through its parent's tile. Null leaves every work eligible.
    /// </param>
    /// <param name="songsAreMembers">True for a playlist: a song is listed as itself, never folded into its album.</param>
    Task<List<CollectionItemDto>> ResolveItemsAsync(
        Guid collectionId,
        IReadOnlyList<CollectionItem> items,
        CancellationToken ct,
        IReadOnlySet<Guid>? allowedWorkIds = null,
        bool songsAreMembers = false);

    Task<List<CollectionResolvedItemDto>> ResolveMetadataAsync(
        IReadOnlyList<Guid> workIds,
        CancellationToken ct);

    Task<Dictionary<string, int>> CountMediaTypesAsync(
        IReadOnlyList<Guid> workIds,
        CancellationToken ct);
}

public interface ICollectionSearchReadService
{
    Task<List<SearchResultDto>> SearchAsync(string? query, CancellationToken ct);
}
