using MediaEngine.Application.Artwork;
using MediaEngine.Application.Collections;
using MediaEngine.Application.ReadModels;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Collections;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Display;
using MediaEngine.Storage.ReadServices;
using BuiltInBrowseCollectionCatalog = MediaEngine.Application.Collections.BuiltInBrowseCollectionCatalog;

namespace MediaEngine.Application.ReadServices;

public sealed class CollectionBrowseReadService(
    ICollectionRepository collectionRepo,
    IDatabaseConnection db,
    ILogger<CollectionBrowseReadService> logger) : ICollectionBrowseReadService
{
    private readonly CollectionRuleEvaluator _ruleEvaluator = new(db);
    private readonly CollectionBrowseReadRepository _reads = new(db);

    public async Task<List<CollectionDto>> GetAllAsync(CancellationToken ct)
    {
        var collections = await collectionRepo.GetAllAsync(ct);

        var libraryWorkIds = await _reads.ReadLibraryWorkIdsAsync(ct);

        var filtered = new List<CollectionDto>();
        foreach (var collection in collections)
        {
            var libraryWorks = collection.Works.Where(work => libraryWorkIds.Contains(work.Id)).ToList();
            if (libraryWorks.Count == 0)
            {
                continue;
            }

            var filteredCollection = new Collection
            {
                Id = collection.Id,
                UniverseId = collection.UniverseId,
                DisplayName = collection.DisplayName,
                CreatedAt = collection.CreatedAt,
                ParentCollectionId = collection.ParentCollectionId,
                WikidataQid = collection.WikidataQid,
            };
            filteredCollection.RestoreDefinition(
                collection.CollectionType,
                collection.Scope,
                collection.Resolution,
                collection.MatchMode,
                collection.SortDirection,
                collection.UniverseStatus);

            foreach (var work in libraryWorks)
            {
                filteredCollection.AddWork(work);
            }

            foreach (var relationship in collection.Relationships)
            {
                filteredCollection.AddRelationship(relationship);
            }

            filtered.Add(filteredCollection.ToContract());
        }

        return filtered;
    }

    public Task<Guid?> GetRootWorkIdAsync(Guid workId, CancellationToken ct) => _reads.GetRootWorkIdAsync(workId, ct);

    public Task<Guid?> GetRepresentativeAssetIdAsync(Guid workId, CancellationToken ct) => _reads.GetRepresentativeAssetIdAsync(workId, ct);

    public Task<Dictionary<Guid, Guid?>> GetPrimaryAssetIdsAsync(
        IEnumerable<Guid> workIds,
        CancellationToken ct) => _reads.GetPrimaryAssetIdsAsync(workIds, ct);

    public Task<CollectionPaletteReadModel?> GetAssetPaletteAsync(Guid entityId, CancellationToken ct) =>
        _reads.GetAssetPaletteAsync<CollectionPaletteReadModel>(entityId, ct);

    public Task<IReadOnlyList<CollectionArtistWorkReadModel>> GetArtistWorksAsync(
        string artistName,
        CancellationToken ct) => _reads.GetArtistWorksAsync<CollectionArtistWorkReadModel>(artistName, ct);

    public Task<IReadOnlyList<CollectionSystemViewDetailWorkReadModel>> GetSystemViewDetailWorksAsync(
        string groupField,
        string groupValue,
        string? mediaType,
        string? artistName,
        CancellationToken ct, Guid? rootWorkId = null) =>
        _reads.GetSystemViewDetailWorksAsync<CollectionSystemViewDetailWorkReadModel>(groupField, groupValue, mediaType, artistName, ct, rootWorkId);

    public IReadOnlyList<Guid> EvaluateRules(
        CollectionRuleDefinition definition,
        string? sortField = null,
        string sortDirection = "desc",
        int limit = 0,
        string? query = null,
        string? secondarySortField = null,
        string? secondarySortDirection = null,
        Guid? viewerProfileId = null) =>
        _ruleEvaluator.Evaluate(definition, sortField, sortDirection, limit, query, secondarySortField, secondarySortDirection, viewerProfileId);

    public Task<IReadOnlyList<string>> GetFieldValuesAsync(
        string field,
        string? query,
        int limit,
        CancellationToken ct) =>
        GetFieldValuesAsync(field, query, limit, null, ct);

    public Task<IReadOnlyList<string>> GetFieldValuesAsync(
        string field,
        string? query,
        int limit,
        IReadOnlyList<string>? mediaTypes,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var take = Math.Clamp(limit, 1, 500);
        var types = NormalizeMediaTypes(mediaTypes);
        return Task.FromResult(_reads.ReadFieldValues(field, query, take, types, ct));
    }

    public Task<IReadOnlyList<CollectionRuleValueDto>> GetEntityFieldValuesAsync(
        string field,
        string? query,
        int limit,
        CancellationToken ct) =>
        GetEntityFieldValuesAsync(field, query, limit, null, ct);

    public async Task<IReadOnlyList<CollectionRuleValueDto>> GetEntityFieldValuesAsync(
        string field,
        string? query,
        int limit,
        IReadOnlyList<string>? mediaTypes,
        CancellationToken ct)
    {
        var take = Math.Clamp(limit, 1, 500);
        var types = NormalizeMediaTypes(mediaTypes);
        var rows = await _reads.ReadEntityFieldValuesAsync(field, query, take, types, ct).ConfigureAwait(false);
        return rows
            .Select(row => new CollectionRuleValueDto(row.Value, row.Label, checked((int)row.LocalCount), RuleOptionGroup(field)))
            .ToList();
    }

    private static string[] NormalizeMediaTypes(IReadOnlyList<string>? mediaTypes) =>
        (mediaTypes ?? []).Where(type => !string.IsNullOrWhiteSpace(type)).Select(type => type.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private static string RuleOptionGroup(string field) => field.ToLowerInvariant() switch
    {
        "award_received" or "award_nominated" or "award_family" or "nomination_family" or "director" or "cast_member" or "screenwriter" or "production_company" or "filming_location" or "network" => "Movies & TV",
        "author" or "illustrator" or "publisher" => "Books & Comics",
        "narrator" => "Audiobooks",
        "artist" or "composer" or "record_label" => "Music",
        _ => "Cross-media",
    };

    public async Task<List<ContentGroupDto>> GetSystemViewGroupsAsync(
        string? mediaType,
        string? groupField,
        CancellationToken ct,
        IReadOnlySet<Guid>? allowedWorkIds = null)
    {
        var definitions = BuiltInBrowseCollectionCatalog
            .GetSystemViewDefinitions(mediaType, groupField)
            .Select(definition => definition.ToCollection())
            .ToList();
        if (definitions.Count == 0)
        {
            return [];
        }

        var result = new List<ContentGroupDto>();
        foreach (var collection in definitions)
        {
            ct.ThrowIfCancellationRequested();
            var definition = CollectionRuleEvaluator.ParseDefinition(collection.RuleJson);
            var predicates = definition.AllConditions;
            if (predicates.Count == 0 || string.IsNullOrWhiteSpace(collection.GroupByField))
            {
                continue;
            }

            var workIds = EvaluateRules(
                definition,
                collection.SortField,
                collection.SortDirection.ToStorageValue(),
                secondarySortField: collection.SecondarySortField,
                secondarySortDirection: collection.SecondarySortDirection?.ToStorageValue())
                .Where(workId => allowedWorkIds is null || allowedWorkIds.Contains(workId))
                .ToList();
            var primaryMediaType = predicates
                .FirstOrDefault(predicate => predicate.Field.Equals("media_type", StringComparison.OrdinalIgnoreCase))
                ?.Value ?? "Unknown";
            var rows = await _reads.QuerySystemViewGroupsAsync(workIds, collection.GroupByField, primaryMediaType, ct)
                .ConfigureAwait(false);
            var previews = await QuerySystemViewPreviewsAsync(workIds, collection.GroupByField, primaryMediaType, ct)
                .ConfigureAwait(false);
            await AddSystemViewRowsAsync(result, rows, previews, collection, primaryMediaType, collection.GroupByField, ct)
                .ConfigureAwait(false);
        }

        if (result.Count == 0
            && string.Equals(mediaType, "Music", StringComparison.OrdinalIgnoreCase)
            && (string.Equals(groupField, "album", StringComparison.OrdinalIgnoreCase)
                || string.Equals(groupField, "artist", StringComparison.OrdinalIgnoreCase)))
        {
            var musicWorkIds = (await _reads.ReadReadyMusicWorkIdsAsync(ct).ConfigureAwait(false))
                .Where(workId => allowedWorkIds is null || allowedWorkIds.Contains(workId))
                .ToList();
            var fallbackRows = await _reads.QuerySystemViewGroupsAsync(musicWorkIds, groupField!, "Music", ct)
                .ConfigureAwait(false);
            var fallbackPreviews = await QuerySystemViewPreviewsAsync(musicWorkIds, groupField!, "Music", ct)
                .ConfigureAwait(false);
            await AddSystemViewRowsAsync(result, fallbackRows, fallbackPreviews, definitions[0], "Music", groupField!, ct)
                .ConfigureAwait(false);
        }

        logger.LogInformation(
            "Resolved {Count} system-view groups for media type {MediaType} and field {GroupField}",
            result.Count,
            mediaType ?? "(none)",
            groupField ?? "(none)");
        return result;
    }

    /// <summary>
    /// Music album groups merge album roots that share a name (one album can be split across roots when
    /// its tracks carry different artist credits), and the group exposes only one representative root id.
    /// Home tiles link to each root's own id, so a root that is not the representative must still resolve
    /// to the group carrying its album name.
    /// </summary>
    public async Task<ContentGroupDto?> GetMusicAlbumGroupForRootAsync(Guid rootWorkId, CancellationToken ct) =>
        (await SelectMusicAlbumAsync(rootWorkId, null, ct))?.Group;

    public async Task<MusicAlbumSelection?> SelectMusicAlbumAsync(
        Guid rootWorkId, IReadOnlySet<Guid>? allowedWorkIds, CancellationToken ct, IReadOnlyList<DisplayWorkRow>? scopedTracks = null)
    {
        IReadOnlyList<(Guid WorkId, Guid RootWorkId)> members;
        if (scopedTracks is not null)
        {
            members = scopedTracks.Where(track => allowedWorkIds is null || allowedWorkIds.Contains(track.WorkId))
                .Select(track => (track.WorkId, track.RootWorkId)).Distinct().ToList();
        }
        else
        {
            using var conn = db.CreateConnection();
            members = CollectionBrowseReadRepository.ReadAlbumMembers(conn, rootWorkId, ct)
                .Where(track => allowedWorkIds is null || allowedWorkIds.Contains(track.WorkId)).ToList();
        }
        var roots = members.Select(track => track.RootWorkId).ToHashSet();
        if (!roots.Contains(rootWorkId))
        {
            return null;
        }
        var tracks = members.Select(track => track.WorkId).ToList();
        var groups = await MusicGroupsAsync(tracks, includePreviews: scopedTracks is null && allowedWorkIds is null, ct);
        var group = groups.FirstOrDefault(group => group.RootWorkId == rootWorkId) ?? groups.FirstOrDefault();
        return group is null ? null : new MusicAlbumSelection(group, tracks, roots);
    }

    public Task<IReadOnlyList<CollectionSystemViewDetailWorkReadModel>> GetMusicAlbumTracksAsync(
        IReadOnlyList<Guid> trackIds, CancellationToken ct) =>
        _reads.GetSystemViewDetailWorksAsync<CollectionSystemViewDetailWorkReadModel>(
            "album", string.Empty, "Music", null, ct, albumTracks: trackIds);

    public async Task<List<ContentGroupDto>> GetMusicAlbumsForRootsAsync(
        IReadOnlySet<Guid> roots, IReadOnlyList<DisplayWorkRow>? allowedTracks, CancellationToken ct)
    {
        var tracks = allowedTracks is null
            ? await _reads.ReadReadyMusicWorkIdsAsync(ct, roots)
            : allowedTracks.Where(track => track.MediaType == "Music" && roots.Contains(track.RootWorkId))
                .Select(track => track.WorkId).Distinct().ToList();
        return await MusicGroupsAsync(tracks, includePreviews: false, ct);
    }

    private async Task<List<ContentGroupDto>> MusicGroupsAsync(
        IReadOnlyList<Guid> tracks, bool includePreviews, CancellationToken ct)
    {
        if (tracks.Count == 0)
        {
            return [];
        }

        var definition = BuiltInBrowseCollectionCatalog.GetSystemViewDefinitions("Music", "album").First();
        var rows = await _reads.QuerySystemViewGroupsAsync(tracks, "album", "Music", ct);
        var previews = includePreviews
            ? await QuerySystemViewPreviewsAsync(tracks, "album", "Music", ct)
            : new Dictionary<string, IReadOnlyList<ContentGroupPreviewItemDto>>();
        var result = new List<ContentGroupDto>();
        await AddSystemViewRowsAsync(result, rows, previews, definition.ToCollection(), "Music", "album", ct);
        return result;
    }

    private static string SystemViewPreviewKey(string groupName, string? albumArtistKey, Guid? shelfId)
        => shelfId?.ToString("D") ?? $"{groupName}\u001F{albumArtistKey}";

    private async Task<IReadOnlyDictionary<string, IReadOnlyList<ContentGroupPreviewItemDto>>> QuerySystemViewPreviewsAsync(
        IReadOnlyList<Guid> workIds,
        string groupField,
        string primaryMediaType,
        CancellationToken ct)
    {
        if (workIds.Count == 0)
        {
            return new Dictionary<string, IReadOnlyList<ContentGroupPreviewItemDto>>(StringComparer.OrdinalIgnoreCase);
        }

        var isTvShowGroup = string.Equals(primaryMediaType, "TV", StringComparison.OrdinalIgnoreCase)
            && string.Equals(groupField, "show_name", StringComparison.OrdinalIgnoreCase);
        var isTvNetworkGroup = string.Equals(primaryMediaType, "TV", StringComparison.OrdinalIgnoreCase)
            && string.Equals(groupField, "network", StringComparison.OrdinalIgnoreCase);
        var isTvAggregateGroup = isTvShowGroup || isTvNetworkGroup;
        var rows = await _reads.QuerySystemViewPreviewsAsync(workIds, groupField, primaryMediaType, ct).ConfigureAwait(false);

        var previewShape = string.Equals(primaryMediaType, "Music", StringComparison.OrdinalIgnoreCase)
            ? "square"
            : "portrait";
        return rows
            .Where(row => !string.IsNullOrWhiteSpace(row.GroupName) && row.AssetId.HasValue)
            .GroupBy(row => SystemViewPreviewKey(row.GroupName, row.AlbumArtistKey, row.SeriesShelfId), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<ContentGroupPreviewItemDto>)(isTvAggregateGroup
                    ? group.GroupBy(row => row.RootWorkId).Select(show => show.First())
                    : group)
                    .OrderBy(row => ParseSequencePosition(row.Position))
                    .ThenBy(row => row.Title, StringComparer.OrdinalIgnoreCase)
                    .Select(row => new ContentGroupPreviewItemDto(
                        isTvAggregateGroup ? row.RootWorkId : row.WorkId,
                        row.Title ?? "Untitled",
                        $"/stream/{row.AssetId!.Value:D}/cover",
                        previewShape,
                        row.Position))
                    .ToList(),
                StringComparer.OrdinalIgnoreCase);
    }

    private async Task AddSystemViewRowsAsync(
        List<ContentGroupDto> result,
        IReadOnlyList<CollectionSystemViewGroupReadModel> rows,
        IReadOnlyDictionary<string, IReadOnlyList<ContentGroupPreviewItemDto>> previews,
        Collection collection,
        string primaryMediaType,
        string groupByField,
        CancellationToken ct)
    {
        var personRole = CollectionBrowseReadRepository.ResolvePersonRole(groupByField);
        foreach (var row in rows)
        {
            string? personPhotoUrl = null;
            Guid? personId = null;
            IReadOnlyList<string> personRoles = [];
            if (personRole is not null)
            {
                try
                {
                    var person = await ResolvePreferredPersonAsync(
                        row.GroupName,
                        groupByField,
                        ct).ConfigureAwait(false);
                    if (person is not null)
                    {
                        personId = person.Id;
                        personRoles = BuildPersonRoles(
                            ResolvePersonDisplayRole(primaryMediaType, groupByField),
                            person.StoredRoles);
                        personPhotoUrl = ApiImageUrls.BuildPersonHeadshotUrl(
                            person.Id,
                            person.LocalHeadshotPath,
                            person.HeadshotUrl);
                    }
                }
                catch (Exception ex)
                {
                    logger.LogDebug(
                        ex,
                        "Person lookup failed for {GroupField} system-view group {PersonName}",
                        groupByField,
                        row.GroupName);
                }
            }

            var assetRoute = row.FirstAssetId?.ToString("D");
            // A Series the person chose a picture for shows it (v8 D5); with none chosen it stays the automatic stack of its members' covers.
            var ownCover = groupByField == "series" && row.SeriesCoverArtworkId is not null;
            var usesRootTvArtwork = string.Equals(primaryMediaType, "TV", StringComparison.OrdinalIgnoreCase)
                && string.Equals(groupByField, "show_name", StringComparison.OrdinalIgnoreCase);
            result.Add(new ContentGroupDto
            {
                CollectionId = groupByField == "series" ? row.SeriesShelfId ?? Guid.Empty : collection.Id,
                RootWorkId = row.RootWorkId,
                DisplayName = groupByField == "series" ? row.DisplayTitleOverride ?? row.GroupName : row.GroupName,
                PrimaryMediaType = primaryMediaType,
                WorkCount = row.WorkCount,
                DistinctTitleCount = row.DistinctTitleCount,
                // Without a chosen cover a Series' tile is the automatic stack of its members' covers (universal editor v5 D24, amended by v8 D5).
                PreviewItems = ownCover ? [] : previews.GetValueOrDefault(SystemViewPreviewKey(row.GroupName, row.AlbumArtistKey, row.SeriesShelfId)) ?? [],
                CoverUrl = ownCover
                    ? SeriesPictureUrl(row.SeriesCoverArtworkId!.Value)
                    : usesRootTvArtwork
                    ? row.RootCoverAssetId is { } rootCoverId ? $"/stream/artwork/{rootCoverId:D}" : null
                    : assetRoute is null ? null : $"/stream/{assetRoute}/cover",
                BackgroundUrl = groupByField == "series" && row.SeriesBackgroundArtworkId is { } ownBackgroundId
                    ? SeriesPictureUrl(ownBackgroundId)
                    : usesRootTvArtwork
                    ? row.RootBackgroundAssetId is { } rootBackgroundId ? $"/stream/artwork/{rootBackgroundId:D}" : null
                    : assetRoute is null ? null : $"/stream/{assetRoute}/background",
                BannerUrl = null,
                LogoUrl = groupByField == "series" && row.SeriesLogoArtworkId is { } ownLogoId
                    ? SeriesPictureUrl(ownLogoId)
                    : usesRootTvArtwork
                    ? row.RootLogoAssetId is { } rootLogoId ? $"/stream/artwork/{rootLogoId:D}" : null
                    : assetRoute is null ? null : $"/stream/{assetRoute}/logo",
                CoverAspectClass = row.CoverAspectClass,
                SquareAspectClass = row.SquareAspectClass,
                BackgroundAspectClass = row.BackgroundAspectClass,
                BannerAspectClass = row.BannerAspectClass,
                CoverWidthPx = ToInt32(row.CoverWidthPx),
                CoverHeightPx = ToInt32(row.CoverHeightPx),
                SquareWidthPx = ToInt32(row.SquareWidthPx),
                SquareHeightPx = ToInt32(row.SquareHeightPx),
                BackgroundWidthPx = ToInt32(row.BackgroundWidthPx),
                BackgroundHeightPx = ToInt32(row.BackgroundHeightPx),
                BannerWidthPx = ToInt32(row.BannerWidthPx),
                BannerHeightPx = ToInt32(row.BannerHeightPx),
                Description = groupByField == "series" ? row.DescriptionOverride ?? row.Description : row.Description,
                Tagline = row.Tagline,
                Creator = row.Creator ?? (CollectionBrowseReadRepository.ResolvePersonRole(groupByField) is not null ? row.GroupName : null),
                UniverseStatus = "Complete",
                CreatedAt = collection.CreatedAt,
                ArtistPhotoUrl = string.Equals(groupByField, "artist", StringComparison.OrdinalIgnoreCase) ? personPhotoUrl : null,
                ArtistPersonId = string.Equals(groupByField, "artist", StringComparison.OrdinalIgnoreCase) ? personId : null,
                PersonPhotoUrl = personPhotoUrl,
                PersonId = personId,
                PersonRoles = personRoles,
                Network = row.Network,
                Year = row.Year,
                EarliestYear = row.EarliestYear,
                LatestYear = row.LatestYear,
                SeasonCount = row.SeasonCount is > 0 ? ToInt32(row.SeasonCount) : null,
                AlbumCount = row.AlbumCount > 0 ? row.AlbumCount : null,
            });
        }
    }

    private static string SeriesPictureUrl(Guid artworkAssetId) => $"/api/v1/display/artwork/assets/{artworkAssetId:D}/content";

    private Task<CollectionBrowseReadRepository.PreferredPersonRouteReadModel?> ResolvePreferredPersonAsync(
        string personName,
        string groupByField,
        CancellationToken ct) => _reads.ResolvePreferredPersonAsync(personName, groupByField, ct);

    private static int? ToInt32(long? value) =>
        value is >= int.MinValue and <= int.MaxValue ? (int)value.Value : null;

    private static decimal ParseSequencePosition(string? value) =>
        decimal.TryParse(value, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var position)
            ? position
            : decimal.MaxValue;

    private static IReadOnlyList<string> BuildPersonRoles(string primaryRole, IEnumerable<string> storedRoles) =>
        new[] { primaryRole }
            .Concat(storedRoles)
            .Where(role => !string.IsNullOrWhiteSpace(role))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static string ResolvePersonDisplayRole(string primaryMediaType, string groupField)
    {
        if (string.Equals(primaryMediaType, "Comics", StringComparison.OrdinalIgnoreCase)
            && string.Equals(groupField, "author", StringComparison.OrdinalIgnoreCase))
        {
            return "Creator";
        }

        return groupField.Trim().ToLowerInvariant() switch
        {
            "artist" => "Artist",
            "author" => "Author",
            "director" => "Director",
            "narrator" => "Narrator",
            _ => "Creator",
        };
    }
}
