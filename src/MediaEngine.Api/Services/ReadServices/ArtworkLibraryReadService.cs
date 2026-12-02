using System.Globalization;
using MediaEngine.Api.Services.Artwork;
using MediaEngine.Api.Services.Display;
using MediaEngine.Application.Artwork;
using MediaEngine.Contracts.Artwork;
using MediaEngine.Contracts.Display;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Display;
using MediaEngine.Storage.ReadServices;
using static MediaEngine.Domain.Services.StringHelpers;

namespace MediaEngine.Api.Services.ReadServices;

public sealed class ArtworkLibraryReadService(
    IDatabaseConnection database,
    DisplayWorkProjectionReader workReader,
    DisplayCardBuilder cardBuilder)
{
    private static readonly HashSet<string> SupportedArtworkTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "CoverArt", "Headshot", "Banner", "Logo", "NetworkLogo", "StudioLogo",
        "Background", "SeasonPoster", "SeasonThumb", "EpisodeStill", "CharacterPortrait",
    };

    private static readonly HashSet<string> SupportedBrowseModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "all", "titles", "series", "tvshows", "albums",
    };

    public async Task<ArtworkBrowsePageDto> BrowseAsync(
        string? entityKind,
        string? artworkType,
        string? search,
        string? browseAs,
        string? mediaType,
        string? artworkState,
        string? sort,
        int offset,
        int limit,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var normalizedKind = entityKind?.Trim().ToLowerInvariant() switch
        {
            "media" or "work" => "media",
            "people" or "person" => "person",
            "universes" or "universe" => "universe",
            _ => null,
        };
        var normalizedBrowse = SupportedBrowseModes.Contains(browseAs?.Trim() ?? string.Empty)
            ? browseAs!.Trim().ToLowerInvariant()
            : "all";
        var normalizedMediaType = NormalizeMediaType(mediaType);
        var normalizedArtworkType = SupportedArtworkTypes.Contains(artworkType?.Trim() ?? string.Empty)
            ? artworkType!.Trim()
            : null;
        var normalizedSearch = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        var normalizedArtworkState = artworkState?.Trim().ToLowerInvariant() switch
        {
            "has" or "missing" => artworkState.Trim().ToLowerInvariant(),
            _ => "all",
        };
        var normalizedSort = sort?.Trim().ToLowerInvariant() switch
        {
            "title-desc" or "year-newest" or "images-most" => sort.Trim().ToLowerInvariant(),
            _ => "title-asc",
        };
        offset = Math.Max(0, offset);
        limit = Math.Clamp(limit, 1, 100);

        using var connection = database.CreateConnection();
        if (string.Equals(normalizedKind, "universe", StringComparison.OrdinalIgnoreCase))
        {
            var universes = LoadUniverseItems(connection, normalizedSearch, ct)
                .Where(item => MatchesArtworkState(item, normalizedArtworkState));
            var orderedUniverses = OrderItems(universes, normalizedSort)
                .ToList();
            return new ArtworkBrowsePageDto(
                orderedUniverses.Skip(offset).Take(limit).ToList(), offset, limit, orderedUniverses.Count);
        }

        var baseRows = ArtworkLibraryReadRepository.ReadBaseRows(connection, normalizedKind, normalizedArtworkType, ct);
        var characterPerformerIds = ArtworkLibraryReadRepository.LoadCharacterPerformerMatches(connection, normalizedSearch, ct);

        var items = baseRows
            .Where(row => MatchesBrowse(row, normalizedBrowse))
            .Where(row => MatchesMediaType(row.MediaType, normalizedMediaType))
            .Where(row => MatchesSearch(row.DisplayTitle, normalizedSearch)
                || (string.Equals(row.EntityType, "Person", StringComparison.OrdinalIgnoreCase)
                    && characterPerformerIds.Contains(row.EntityId)))
            .Select(MapBaseItem)
            .Where(item => MatchesArtworkState(item, normalizedArtworkState))
            .ToList();

        if (!string.Equals(normalizedKind, "person", StringComparison.OrdinalIgnoreCase)
            && normalizedBrowse != "titles"
            && IsStructuralArtworkType(normalizedArtworkType))
        {
            var works = await workReader.LoadAsync(ct);
            var structuralItems = BuildStructuralItems(connection, works, ct)
                .Where(item => MatchesStructuralBrowse(item.GroupKind, normalizedBrowse))
                .Where(item => MatchesMediaType(item.MediaType, normalizedMediaType))
                .Where(item => MatchesSearch(item.DisplayTitle, normalizedSearch));
            items.AddRange(structuralItems);
        }

        var distinct = items
            .GroupBy(item => (item.EntityId, item.EntityType, item.GroupKind), ArtworkItemKeyComparer.Instance)
            .Select(group => group.First())
            .Where(item => MatchesArtworkState(item, normalizedArtworkState));
        var ordered = OrderItems(distinct, normalizedSort).ToList();

        return new ArtworkBrowsePageDto(
            ordered.Skip(offset).Take(limit).ToList(),
            offset,
            limit,
            ordered.Count);
    }

    private static IEnumerable<ArtworkLibraryItemDto> LoadUniverseItems(
        System.Data.IDbConnection connection,
        string? search,
        CancellationToken ct)
    {
        var rows = ArtworkLibraryReadRepository.ReadUniverseRows(connection, search, ct);

        foreach (var row in rows)
        {
            var hasCover = row.PreferredAssetId.HasValue || !string.IsNullOrWhiteSpace(row.CoverPath);
            var hasBackground = !string.IsNullOrWhiteSpace(row.BackgroundPath);
            var hasLogo = !string.IsNullOrWhiteSpace(row.LogoPath);
            var types = new[] { hasCover ? "CoverArt" : null, hasBackground ? "Background" : null, hasLogo ? "Logo" : null }
                .Where(value => value is not null).Cast<string>().ToList();
            yield return new ArtworkLibraryItemDto(
                row.EntityId,
                "Collection",
                row.DisplayTitle,
                null,
                null,
                "Universe",
                row.PreferredAssetId is Guid preferredAssetId
                    ? $"/api/v1/display/artwork/assets/{preferredAssetId:D}/content?size=s"
                    : hasCover ? $"/collections/{row.EntityId:D}/artwork/poster" : null,
                hasCover ? "CoverArt" : null,
                types,
                types.Count,
                row.OwnedWorkCount,
                false)
            {
                IsStructural = true,
                GroupKind = "Universe",
                ResolutionMode = hasCover ? ArtworkResolutionMode.Explicit : ArtworkResolutionMode.None,
                BackgroundImageUrl = hasBackground ? $"/collections/{row.EntityId:D}/artwork/background" : null,
                LogoImageUrl = hasLogo ? $"/collections/{row.EntityId:D}/artwork/logo" : null,
                CanonicalId = row.CanonicalId,
            };
        }
    }

    public IReadOnlyList<ArtworkLibraryItemDto> LoadUniverseHierarchy(
        Guid collectionId,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var universeQid = ArtworkLibraryReadRepository.ReadUniverseQid(connection, collectionId);
        if (string.IsNullOrWhiteSpace(universeQid))
        {
            return [];
        }

        var rows = ArtworkLibraryReadRepository.ReadUniverseEntityRows(connection, universeQid, ct);

        return rows.Select(row =>
        {
            var primaryRole = string.Equals(row.EntitySubType, "Character", StringComparison.OrdinalIgnoreCase)
                ? "Portrait"
                : "Primary";
            var roles = string.IsNullOrWhiteSpace(row.RolesCsv)
                ? Array.Empty<string>()
                : row.RolesCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return new ArtworkLibraryItemDto(
                row.EntityId,
                "FictionalEntity",
                row.DisplayTitle,
                null,
                null,
                row.EntitySubType,
                row.PreferredAssetId is Guid assetId
                    ? $"/api/v1/display/artwork/assets/{assetId:D}/content?size=s"
                    : row.LegacyImageUrl,
                primaryRole,
                roles,
                row.VariantCount,
                0,
                false)
            {
                GroupKind = row.EntitySubType,
                ResolutionMode = row.PreferredAssetId.HasValue || !string.IsNullOrWhiteSpace(row.LegacyImageUrl)
                    ? ArtworkResolutionMode.Explicit
                    : ArtworkResolutionMode.None,
                CanonicalId = row.CanonicalId,
            };
        }).ToList();
    }

    private IEnumerable<ArtworkLibraryItemDto> BuildStructuralItems(
        System.Data.IDbConnection connection,
        IReadOnlyList<DisplayWorkRow> works,
        CancellationToken ct)
    {
        var seriesWorks = works
            .Where(work => string.Equals(work.CollectionType, "Series", StringComparison.OrdinalIgnoreCase)
                || string.Equals(work.CollectionGroupByField, "series", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var seriesCards = cardBuilder.BuildCollectionCards(seriesWorks, "view");
        var tvCards = cardBuilder.BuildTvShowCards(works);

        var structuralIds = seriesCards.Select(card => card.Id)
            .Concat(tvCards.Select(card => card.Id))
            .Concat(works.Where(work => IsMediaType(work.MediaType, "Music")).Select(work => work.RootWorkId))
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToArray();
        var managedAssets = ArtworkLibraryReadRepository.LoadManagedAssets(connection, structuralIds, ct);
        var collectionArtwork = ArtworkLibraryReadRepository.LoadCollectionArtwork(connection, seriesCards.Select(card => card.Id).Distinct().ToArray(), ct);

        foreach (var card in seriesCards)
        {
            var groupKind = card.MediaType switch
            {
                "Movie" => "MovieSeries",
                "Book" => "BookSeries",
                "Audiobook" => "AudiobookSeries",
                "Comic" => "ComicSeries",
                _ => "SeriesGroup",
            };
            var mediaType = NormalizeMediaType(card.MediaType);
            var previews = MapPreviews(card.PreviewItems);
            collectionArtwork.TryGetValue(card.Id, out var explicitCollectionArtwork);
            var imageUrl = explicitCollectionArtwork?.PreferredCoverId is Guid preferredCoverId
                ? $"/api/v1/display/artwork/assets/{preferredCoverId:D}/content?size=s"
                : explicitCollectionArtwork?.HasCover == true
                    ? $"/collections/{card.Id:D}/artwork/poster"
                    : null;
            yield return CreateStructuralItem(
                card.Id,
                "Collection",
                card.Title,
                mediaType,
                card.Facts.FirstOrDefault(IsLikelyYear),
                GroupLabel(groupKind),
                imageUrl,
                groupKind,
                previews,
                card.GroupSummary?.OwnedCount ?? card.PreviewTotalCount ?? previews.Count,
                explicitCollectionArtwork?.VariantCount ?? 0,
                explicitCollectionArtwork?.AssetTypes ?? [],
                explicitCollectionArtwork?.HasBackground == true ? $"/collections/{card.Id:D}/artwork/background" : null,
                explicitCollectionArtwork?.HasLogo == true ? $"/collections/{card.Id:D}/artwork/logo" : null);
        }

        foreach (var card in tvCards)
        {
            managedAssets.TryGetValue(card.Id, out var assets);
            var explicitUrl = ExplicitRootImage(card.Id, "tvshow", assets, works
                .Where(work => work.RootWorkId == card.Id)
                .Select(work => FirstNonBlank(work.RootCoverMediumUrl, work.RootCoverUrl, work.RootSquareMediumUrl, work.RootSquareUrl)));
            var previews = MapPreviews(card.PreviewItems);
            yield return CreateStructuralItem(
                card.Id,
                "Work",
                card.Title,
                "TV",
                card.Facts.FirstOrDefault(IsLikelyYear),
                "TV show",
                explicitUrl,
                "TvShow",
                previews,
                card.GroupSummary?.OwnedCount ?? card.PreviewTotalCount ?? previews.Count,
                assets?.VariantCount ?? 0,
                assets?.AssetTypes ?? []);
        }

        foreach (var album in works
                     .Where(work => IsMediaType(work.MediaType, "Music") && work.RootWorkId != Guid.Empty)
                     .GroupBy(work => work.RootWorkId))
        {
            var albumWorks = album
                .OrderBy(work => ParsePosition(work.TrackNumber) ?? double.MaxValue)
                .ThenBy(work => work.Title, StringComparer.OrdinalIgnoreCase)
                .ThenBy(work => work.CreatedAt)
                .ToList();
            var representative = albumWorks
                .OrderByDescending(work => !string.IsNullOrWhiteSpace(work.RootSquareUrl) || !string.IsNullOrWhiteSpace(work.RootCoverUrl))
                .ThenBy(work => work.CreatedAt)
                .First();
            managedAssets.TryGetValue(album.Key, out var assets);
            var explicitUrl = ExplicitRootImage(album.Key, "musicalbum", assets, albumWorks
                .Select(work => FirstNonBlank(work.RootSquareMediumUrl, work.RootSquareUrl, work.RootCoverMediumUrl, work.RootCoverUrl)));
            var previews = albumWorks
                .Select(MapWorkPreview)
                .Where(preview => preview is not null)
                .Cast<ArtworkLibraryPreviewItemDto>()
                .GroupBy(preview => preview.ImageUrl, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .Take(4)
                .ToList();
            var title = FirstNonBlank(representative.Album, representative.Title) ?? "Music Album";
            yield return CreateStructuralItem(
                album.Key,
                "Work",
                title,
                "Music",
                representative.Year,
                "Music album",
                explicitUrl,
                "MusicAlbum",
                previews,
                albumWorks.Select(work => work.WorkId).Distinct().Count(),
                assets?.VariantCount ?? 0,
                assets?.AssetTypes ?? []);
        }
    }

    private static ArtworkLibraryItemDto CreateStructuralItem(
        Guid entityId,
        string entityType,
        string title,
        string? mediaType,
        string? year,
        string subtitle,
        string? imageUrl,
        string groupKind,
        IReadOnlyList<ArtworkLibraryPreviewItemDto> previews,
        int ownedCount,
        int variantCount,
        IReadOnlyList<string> assetTypes,
        string? backgroundImageUrl = null,
        string? logoImageUrl = null)
    {
        var resolutionMode = !string.IsNullOrWhiteSpace(imageUrl)
            ? ArtworkResolutionMode.Explicit
            : previews.Count > 0
                ? ArtworkResolutionMode.AutomaticGroup
                : ArtworkResolutionMode.None;
        return new ArtworkLibraryItemDto(
            entityId,
            entityType,
            title,
            mediaType,
            year,
            subtitle,
            imageUrl,
            string.IsNullOrWhiteSpace(imageUrl) ? null : "CoverArt",
            assetTypes,
            variantCount,
            ownedCount,
            false)
        {
            IsStructural = true,
            GroupKind = groupKind,
            ResolutionMode = resolutionMode,
            PreviewItems = previews,
            BackgroundImageUrl = backgroundImageUrl,
            LogoImageUrl = logoImageUrl,
        };
    }

    private static ArtworkLibraryItemDto MapBaseItem(ArtworkLibraryRow row)
    {
        var imageUrl = BuildBaseImageUrl(row);
        return new ArtworkLibraryItemDto(
            row.EntityId,
            row.EntityType,
            string.IsNullOrWhiteSpace(row.DisplayTitle) ? "Untitled" : row.DisplayTitle,
            NormalizeMediaType(row.MediaType),
            row.Year,
            row.Subtitle,
            imageUrl,
            row.PrimaryAssetType,
            Split(row.AssetTypesCsv),
            row.VariantCount,
            row.OwnedWorkCount,
            row.UsesLegacyPersonImage)
        {
            ResolutionMode = string.IsNullOrWhiteSpace(imageUrl)
                ? ArtworkResolutionMode.None
                : ArtworkResolutionMode.Explicit,
        };
    }

    private static string? BuildBaseImageUrl(ArtworkLibraryRow row)
    {
        if (string.Equals(row.EntityType, "Person", StringComparison.OrdinalIgnoreCase))
        {
            if (row.PreferredAssetId.HasValue)
            {
                return $"/stream/artwork/{row.PreferredAssetId.Value:D}?size=s";
            }

            var canonicalHeadshot = ApiImageUrls.BuildPersonHeadshotUrl(
                row.EntityId,
                row.LocalHeadshotPath,
                row.RemoteHeadshotUrl,
                "s");
            if (!string.IsNullOrWhiteSpace(canonicalHeadshot))
            {
                return canonicalHeadshot;
            }
        }

        if (row.PreferredAssetId.HasValue)
        {
            return $"/stream/artwork/{row.PreferredAssetId.Value:D}?size=s";
        }

        if (row.UsesLegacyPersonImage)
        {
            return ApiImageUrls.BuildPersonHeadshotUrl(row.EntityId, row.LocalHeadshotPath, row.RemoteHeadshotUrl, "s");
        }

        return row.HasCanonicalPrimary
            ? $"/stream/entity/work/{row.EntityId:D}/cover?size=s"
            : null;
    }

    private static IReadOnlyList<ArtworkLibraryPreviewItemDto> MapPreviews(
        IReadOnlyList<DisplayCardPreviewItemDto> previews) => previews
        .Where(preview => preview.WorkId.HasValue && !string.IsNullOrWhiteSpace(preview.ImageUrl))
        .Take(4)
        .Select(preview => new ArtworkLibraryPreviewItemDto(
            preview.WorkId!.Value,
            preview.AssetId,
            preview.Title,
            preview.ImageUrl,
            preview.Shape,
            preview.Position,
            NormalizeMediaType(preview.MediaType)))
        .ToList();

    private static ArtworkLibraryPreviewItemDto? MapWorkPreview(DisplayWorkRow work)
    {
        var imageUrl = FirstNonBlank(
            work.SquareMediumUrl,
            work.SquareUrl,
            work.CoverMediumUrl,
            work.CoverUrl);
        if (string.IsNullOrWhiteSpace(imageUrl))
        {
            return null;
        }

        return new ArtworkLibraryPreviewItemDto(
            work.WorkId,
            work.AssetId,
            work.Title,
            imageUrl,
            "Square",
            work.TrackNumber,
            "Music");
    }

    private static string? ExplicitRootImage(
        Guid entityId,
        string routeType,
        ManagedAssetSummary? assets,
        IEnumerable<string?> canonicalUrls)
    {
        if (assets?.PreferredCoverId is Guid preferredId)
        {
            return $"/stream/artwork/{preferredId:D}?size=s";
        }

        return canonicalUrls.Any(url => !string.IsNullOrWhiteSpace(url))
            ? $"/stream/entity/{routeType}/{entityId:D}/cover?size=s"
            : null;
    }

    private static bool MatchesBrowse(ArtworkLibraryRow row, string browseAs) => browseAs switch
    {
        "titles" => row.EntityType == "Work",
        "series" or "tvshows" or "albums" => false,
        _ => true,
    };

    private static bool MatchesStructuralBrowse(string? groupKind, string browseAs) => browseAs switch
    {
        "series" => groupKind is "MovieSeries" or "BookSeries" or "AudiobookSeries" or "ComicSeries" or "SeriesGroup",
        "tvshows" => groupKind == "TvShow",
        "albums" => groupKind == "MusicAlbum",
        "titles" => false,
        _ => true,
    };

    private static bool IsStructuralArtworkType(string? artworkType) => artworkType is null
        or "CoverArt" or "Background" or "Logo";

    private static bool MatchesMediaType(string? value, string? expected) =>
        expected is null || string.Equals(NormalizeMediaType(value), expected, StringComparison.OrdinalIgnoreCase);

    private static bool MatchesSearch(string? value, string? search) =>
        search is null || (value?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false);

    private static bool MatchesArtworkState(ArtworkLibraryItemDto item, string state)
    {
        var hasArtwork = item.VariantCount > 0 || item.UsesLegacyPersonImage
            || item.ResolutionMode is ArtworkResolutionMode.Explicit or ArtworkResolutionMode.AutomaticGroup
            || !string.IsNullOrWhiteSpace(item.ImageUrl);
        return state switch { "has" => hasArtwork, "missing" => !hasArtwork, _ => true };
    }

    private static IOrderedEnumerable<ArtworkLibraryItemDto> OrderItems(
        IEnumerable<ArtworkLibraryItemDto> items, string sort) => sort switch
        {
            "title-desc" => items.OrderByDescending(item => item.DisplayTitle, StringComparer.OrdinalIgnoreCase).ThenBy(item => item.EntityId),
            "year-newest" => items.OrderByDescending(item => item.Year, StringComparer.OrdinalIgnoreCase).ThenBy(item => item.DisplayTitle, StringComparer.OrdinalIgnoreCase),
            "images-most" => items.OrderByDescending(item => item.VariantCount).ThenBy(item => item.DisplayTitle, StringComparer.OrdinalIgnoreCase),
            _ => items.OrderBy(item => item.DisplayTitle, StringComparer.OrdinalIgnoreCase).ThenBy(item => item.EntityId),
        };

    private static bool IsMediaType(string? value, string expected) =>
        string.Equals(NormalizeMediaType(value), NormalizeMediaType(expected), StringComparison.OrdinalIgnoreCase);

    private static string GroupLabel(string groupKind) => groupKind switch
    {
        "MovieSeries" => "Movie series",
        "BookSeries" => "Book series",
        "AudiobookSeries" => "Audiobook series",
        "ComicSeries" => "Comic series / volume",
        _ => "Series / group",
    };

    private static bool IsLikelyYear(string value) =>
        value.Length >= 4 && int.TryParse(value.AsSpan(0, 4), NumberStyles.Integer, CultureInfo.InvariantCulture, out var year)
                          && year is >= 1000 and <= 9999;

    private static double? ParsePosition(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;

    private static string? NormalizeMediaType(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "movie" or "movies" => "Movies",
        "tv" or "television" or "tv shows" => "TV",
        "book" or "books" => "Books",
        "audiobook" or "audiobooks" => "Audiobooks",
        "music" or "album" or "albums" => "Music",
        "comic" or "comics" => "Comics",
        _ => string.IsNullOrWhiteSpace(value) ? null : value.Trim(),
    };

    private static IReadOnlyList<string> Split(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(item => item, StringComparer.OrdinalIgnoreCase)
                .ToList();

    private sealed class ArtworkItemKeyComparer : IEqualityComparer<(Guid EntityId, string EntityType, string? GroupKind)>
    {
        public static readonly ArtworkItemKeyComparer Instance = new();

        public bool Equals((Guid EntityId, string EntityType, string? GroupKind) x, (Guid EntityId, string EntityType, string? GroupKind) y) =>
            x.EntityId == y.EntityId
            && string.Equals(x.EntityType, y.EntityType, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.GroupKind, y.GroupKind, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((Guid EntityId, string EntityType, string? GroupKind) obj) =>
            HashCode.Combine(
                obj.EntityId,
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.EntityType),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.GroupKind ?? string.Empty));
    }
}
