using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using MediaEngine.Application.ReadServices;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Collections;
using MediaEngine.Contracts.Details;
using MediaEngine.Contracts.Persons;
using MediaEngine.Domain;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Details;
using MediaEngine.Storage.Display;
using static MediaEngine.Application.Details.Internals.DetailPresentationPolicy;
using SeriesManifestItemDto = MediaEngine.Domain.Models.SeriesManifestItemDto;
using SeriesManifestViewDto = MediaEngine.Domain.Models.SeriesManifestViewDto;

namespace MediaEngine.Application.Details.Internals;

internal sealed partial class DetailCompositionOrchestrator
{
    private static readonly Guid DefaultOwnerUserId = Guid.Parse("00000000-0000-0000-0000-000000000001");

    private readonly IDatabaseConnection _db;
    private readonly ILibraryItemRepository _libraryItems;
    private readonly IPersonRepository _persons;
    private readonly IEntityAssetRepository _entityAssets;
    private readonly ICanonicalValueArrayRepository _canonicalArrays;
    private readonly ISeriesManifestRepository _seriesManifests;
    private readonly IPersonCreditReadService _personCredits;
    private readonly ILogger<DetailComposerService>? _logger;
    private readonly ICollectionBrowseReadService? _collectionBrowse;
    private readonly CollectionCatalogReadService? _collectionCatalog;
    private readonly IProfileRepository? _profiles;
    private readonly DetailProjectionReader _reader;
    private readonly ProviderSourceLinkResolver _providerSourceLinks;
    private readonly IBridgeIdRepository? _bridgeIds;
    private readonly ICollectionListRepository? _collectionLists;
    private readonly IConfigurationLoader? _configurationLoader;
    private string MetadataLanguage => _configurationLoader?.LoadCore()?.Language.Metadata ?? "en";

    public DetailCompositionOrchestrator(
        IDatabaseConnection db,
        ILibraryItemRepository libraryItems,
        IPersonRepository persons,
        IEntityAssetRepository entityAssets,
        ICanonicalValueArrayRepository canonicalArrays,
        ISeriesManifestRepository seriesManifests,
        IPersonCreditReadService personCredits,
        ILogger<DetailComposerService>? logger = null,
        ICollectionBrowseReadService? collectionBrowse = null,
        CollectionCatalogReadService? collectionCatalog = null,
        IProfileRepository? profiles = null,
        IConfigurationLoader? configurationLoader = null,
        IBridgeIdRepository? bridgeIds = null,
        ICollectionListRepository? collectionLists = null)
    {
        _db = db;
        _libraryItems = libraryItems;
        _persons = persons;
        _entityAssets = entityAssets;
        _canonicalArrays = canonicalArrays;
        _seriesManifests = seriesManifests;
        _personCredits = personCredits;
        _logger = logger;
        _collectionBrowse = collectionBrowse;
        _collectionCatalog = collectionCatalog;
        _profiles = profiles;
        _reader = new DetailProjectionReader(db, entityAssets);
        _providerSourceLinks = new ProviderSourceLinkResolver(
            configurationLoader?.LoadAllProviders() ?? []);
        _bridgeIds = bridgeIds;
        _collectionLists = collectionLists;
        _configurationLoader = configurationLoader;
    }

    /// <summary>
    /// A Videos series (a course or saved-channel folder) is a show: its page is the show page. Any other address that
    /// reaches a Videos series folder (a Collection, Movie series or single-work address) names a page that has no row for it
    /// and would answer "not found", so those addresses open the show page instead. Every other id and type is unchanged.
    /// </summary>
    public async Task<DetailEntityType> ResolveVideoSeriesTypeAsync(
        DetailEntityType entityType,
        Guid id,
        CancellationToken ct = default)
    {
        if (entityType is not (DetailEntityType.Collection or DetailEntityType.MovieSeries or DetailEntityType.Work or DetailEntityType.Movie))
        {
            return entityType;
        }

        using var conn = _db.CreateConnection();
        var isVideoSeries = await DetailWorkReadRepository.IsVideoSeriesFolderAsync(conn, id, ct);
        return isVideoSeries == 1 ? DetailEntityType.TvShow : entityType;
    }

    public async Task<DetailPageViewModel?> BuildAsync(
        DetailEntityType entityType,
        Guid id,
        DetailPresentationContext context,
        CancellationToken ct = default,
        string? selectedContainerId = null,
        Guid? profileId = null,
        DetailActionAuthorizationContext actionAuthorization = default,
        IReadOnlyList<Guid>? authorizedAssetIds = null,
        IReadOnlyList<DisplayWorkRow>? authorizedWorks = null,
        SequenceWindowRequest? sequenceWindow = null,
        UniverseLinkResolver? universeLinks = null,
        ViewerCatalogue? viewerCatalogue = null,
        CharacterSpoilerService? characterSpoilers = null,
        AlbumPageRequest? album = null,
        CollectionPageSelection? collection = null)
    {
        var favoriteWorkIds = album?.Part == AlbumPart.MoreBy
            ? new HashSet<Guid>()
            : await _reader.LoadFavoriteWorkIdsAsync(profileId, ct);

        var model = entityType switch
        {
            DetailEntityType.Person => await BuildPersonAsync(id, entityType, context, actionAuthorization, authorizedWorks, viewerCatalogue ?? ViewerCatalogue.Nothing, ct),
            DetailEntityType.BookSeries => await BuildBookSeriesAsync(id, context, actionAuthorization, favoriteWorkIds, profileId, selectedContainerId, authorizedWorks, ct),
            DetailEntityType.Collection or DetailEntityType.TvShow or DetailEntityType.MovieSeries
                or DetailEntityType.ComicSeries or DetailEntityType.MusicAlbum => await BuildCollectionAsync(
                    id,
                    entityType,
                    context,
                    actionAuthorization,
                    favoriteWorkIds,
                    ct,
                    profileId: profileId,
                    selectedContainerId: selectedContainerId,
                    authorizedWorks: authorizedWorks,
                    sequenceWindow: sequenceWindow,
                    album: album,
                    collection: collection),
            DetailEntityType.TvSeason => await BuildTvSeasonAsync(id, context, actionAuthorization, favoriteWorkIds, profileId, selectedContainerId, authorizedWorks, ct, sequenceWindow),
            DetailEntityType.Universe => await BuildUniverseAsync(id, context, actionAuthorization, authorizedWorks, ct),
            _ => await BuildWorkAsync(
                id,
                entityType,
                context,
                actionAuthorization,
                selectedContainerId,
                favoriteWorkIds,
                profileId,
                authorizedAssetIds,
                authorizedWorks,
                ct,
                sequenceWindow,
                universeLinks),
        };
        if (album?.Part == AlbumPart.MoreBy)
        {
            return model;
        }
        if (model is not null && viewerCatalogue is not null && characterSpoilers is not null && authorizedAssetIds is { Count: > 0 }
            && model.EntityType is DetailEntityType.ComicIssue or DetailEntityType.Book or DetailEntityType.Audiobook or DetailEntityType.Movie)
        {
            using var connection = _db.CreateConnection();
            model.CharacterAppearances = CharacterAppearanceReader.Read(
                connection, id, authorizedAssetIds, viewerCatalogue, ct,
                await characterSpoilers.ReachedWorksAsync(profileId, viewerCatalogue, ct));
        }
        if (model is not null && profileId.HasValue)
        {
            var personalStatusAssetIds = authorizedAssetIds is not null
                ? authorizedAssetIds.ToHashSet()
                : authorizedWorks?.Select(work => work.AssetId).ToHashSet();
            await AddPersonalActionsAsync(
                model,
                profileId.Value,
                actionAuthorization,
                personalStatusAssetIds,
                ct);
        }

        if (model is not null)
        {
            await StampUnmatchedAsync(model, ct);
        }

        return model;
    }
}
