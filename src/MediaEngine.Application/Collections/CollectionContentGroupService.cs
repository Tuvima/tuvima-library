using System.Globalization;
using MediaEngine.Application.Collections;
using MediaEngine.Application.Display;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Collections;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using static MediaEngine.Application.Collections.CollectionResponseFormatting;
using static MediaEngine.Application.Collections.CollectionStreamUrls;

namespace MediaEngine.Application.Collections;

/// <summary>
/// Reads the structural collections that hold works (albums, TV series, book series, movie series) with a preview of their items.
/// Moved out of <c>CollectionEndpoints</c> unchanged (health pass WP19).
/// </summary>
internal sealed class CollectionContentGroupService(
    ICollectionRepository collectionRepo,
    ICollectionBrowseReadService browseReadService,
    IDisplayProjectionReadService display,
    IUnmatchedAssetRepository unmatchedAssets,
    BrowseFolderScope folderScope)
{
    public async Task<List<ContentGroupDto>> GetContentGroupsAsync(
        Guid? libraryId,
        bool? unmatched,
        string? folder,
        CancellationToken ct)
    {
        var collections = await collectionRepo.GetContentGroupsAsync(ct);
        // libraryId and unmatched narrow the works after authorization, exactly as /display/browse does (BrowseNarrowing); folder narrows them to one folder of the library.
        var visibleWorkIds = BrowseFolderScope.Narrow(
            await BrowseNarrowing.VisibleWorkIdsAsync(display, unmatchedAssets, libraryId, unmatched == true, ct),
            await folderScope.WorksAsync(folder, libraryId, ct));
        var primaryAssetIds = await browseReadService.GetPrimaryAssetIdsAsync(
            collections.SelectMany(collection => collection.Works)
                .Where(work => visibleWorkIds.Contains(work.Id))
                .Select(work => work.Id),
            ct);

        var dtos = collections.SelectMany(h =>
        {
            var visible = h.Works.Where(work => visibleWorkIds.Contains(work.Id)).ToList();
            var formats = visible.GroupBy(work => work.MediaType.ToString()).ToList();
            if (formats.Count <= 1)
            {
                return new[] { Project(h, visible, formats.FirstOrDefault()?.Key ?? "Unknown") };
            }

            // Retain the aggregate for cross-media consumers. A structural series can also
            // supply independently counted shelves, all under the same access boundary.
            var result = new List<ContentGroupDto> { Project(h, visible, "CrossMedia") };
            if (h.CollectionType is CollectionType.Series or CollectionType.ContentGroup)
            {
                foreach (var format in formats.Where(group => group.Key is "Books" or "Audiobooks" or "Movies"))
                {
                    var shelf = Project(h, format.ToList(), format.Key);
                    if (shelf.DistinctTitleCount >= 2)
                    {
                        result.Add(shelf);
                    }
                }
            }

            return result.ToArray();
        })
        .Where(group => group.WorkCount > 0)
        .OrderBy(group => group.DisplayName)
        .ToList();

        return dtos;

        ContentGroupDto Project(Collection h, List<Work> visibleWorks, string primaryMediaType)
        {
            // Cover from the first work that has a media asset.
            string? cover = null;
            string? background = null;
            string? banner = null;
            string? logo = null;
            foreach (var w in visibleWorks)
            {
                var primaryAssetId = primaryAssetIds.GetValueOrDefault(w.Id);
                cover = BuildCoverStreamUrl(w, primaryAssetId);
                background = BuildBackgroundStreamUrl(w, primaryAssetId);
                logo = BuildLogoStreamUrl(w, primaryAssetId);
                if (cover is not null || background is not null || banner is not null || logo is not null)
                {
                    break;
                }
            }

            // Creator from first work.
            var firstDto = visibleWorks.Count > 0 ? visibleWorks[0].ToContract() : null;
            string? creator = GetCanonical(firstDto, "author")
                              ?? GetCanonical(firstDto, "artist");
            string? releaseDate = NormalizeReleaseDate(
                GetCanonical(firstDto, "release_date")
                ?? GetCanonical(firstDto, "date")
                ?? GetCanonical(firstDto, "year"));
            var previewItems = visibleWorks
                .Select(work =>
                {
                    var dto = work.ToContract();
                    var primaryAssetId = primaryAssetIds.GetValueOrDefault(work.Id);
                    var coverUrl = BuildCoverStreamUrl(work, primaryAssetId);
                    var backgroundUrl = BuildBackgroundStreamUrl(work, primaryAssetId);
                    string? bannerUrl = null;
                    var imageUrl = string.Equals(primaryMediaType, "TV", StringComparison.OrdinalIgnoreCase)
                        ? backgroundUrl ?? bannerUrl ?? coverUrl
                        : coverUrl ?? backgroundUrl ?? bannerUrl;
                    var title = GetCanonical(dto, "title") ?? h.DisplayName ?? "Untitled";
                    var description = GetCanonical(dto, "short_description")
                        ?? GetCanonical(dto, "description");
                    var mediaKind = DisplayMediaRules.NormalizeDisplayKind(primaryMediaType);
                    return new
                    {
                        Work = work,
                        ImageUrl = imageUrl,
                        Shape = ResolveContentGroupPreviewShape(
                            primaryMediaType,
                            imageUrl,
                            coverUrl,
                            backgroundUrl,
                            bannerUrl,
                            ParseNullableInt(GetCanonical(dto, "cover_width_px")),
                            ParseNullableInt(GetCanonical(dto, "cover_height_px"))),
                        Title = title,
                        Description = description,
                        Facts = DisplayFactBuilder.Build(
                            mediaKind,
                            title,
                            year: GetCanonical(dto, "release_year") ?? GetCanonical(dto, "year"),
                            author: GetCanonical(dto, "author"),
                            artist: GetCanonical(dto, "artist"),
                            contentRating: GetCanonical(dto, "content_rating") ?? GetCanonical(dto, "certification"),
                            runtime: GetCanonical(dto, "runtime"),
                            duration: GetCanonical(dto, "duration") ?? GetCanonical(dto, "duration_seconds"),
                            pageCount: GetCanonical(dto, "page_count"),
                            starRating: GetCanonical(dto, "rating") ?? GetCanonical(dto, "star_rating")),
                        Position = GetCanonical(dto, "series_position")
                            ?? GetCanonical(dto, "episode_number")
                            ?? work.Ordinal?.ToString(CultureInfo.InvariantCulture),
                    };
                })
                .Where(item => !string.IsNullOrWhiteSpace(item.ImageUrl))
                .OrderBy(item => item.Work.Ordinal is null)
                .ThenBy(item => item.Work.Ordinal)
                .ThenBy(item => item.Title, StringComparer.OrdinalIgnoreCase)
                .Take(12)
                .Select(item => new ContentGroupPreviewItemDto(
                    item.Work.Id,
                    item.Title,
                    item.ImageUrl!,
                    item.Shape,
                    item.Position,
                    item.Description,
                    item.Facts))
                .ToList();
            var contentYears = visibleWorks
                .Select(work => ParseDisplayYear(
                    GetCanonical(work.ToContract(), "release_year")
                    ?? GetCanonical(work.ToContract(), "year")))
                .Where(year => year.HasValue)
                .Select(year => year!.Value)
                .ToList();

            return new ContentGroupDto
            {
                CollectionId = h.Id,
                DisplayName = h.DisplayName ?? $"Collection {h.Id.ToString("N")[..8]}",
                WikidataQid = h.WikidataQid,
                PrimaryMediaType = primaryMediaType,
                WorkCount = visibleWorks.Count,
                DistinctTitleCount = CountDistinctWorkTitles(visibleWorks),
                PreviewItems = previewItems,
                CoverUrl = cover,
                BackgroundUrl = background,
                BannerUrl = banner,
                HeroUrl = null,
                LogoUrl = logo,
                CoverAspectClass = GetCanonical(firstDto, "cover_aspect_class"),
                SquareAspectClass = GetCanonical(firstDto, "square_aspect_class"),
                BackgroundAspectClass = GetCanonical(firstDto, "background_aspect_class"),
                BannerAspectClass = GetCanonical(firstDto, "banner_aspect_class"),
                CoverWidthPx = ParseNullableInt(GetCanonical(firstDto, "cover_width_px")),
                CoverHeightPx = ParseNullableInt(GetCanonical(firstDto, "cover_height_px")),
                SquareWidthPx = ParseNullableInt(GetCanonical(firstDto, "square_width_px")),
                SquareHeightPx = ParseNullableInt(GetCanonical(firstDto, "square_height_px")),
                BackgroundWidthPx = ParseNullableInt(GetCanonical(firstDto, "background_width_px")),
                BackgroundHeightPx = ParseNullableInt(GetCanonical(firstDto, "background_height_px")),
                BannerWidthPx = ParseNullableInt(GetCanonical(firstDto, "banner_width_px")),
                BannerHeightPx = ParseNullableInt(GetCanonical(firstDto, "banner_height_px")),
                Description = h.Description ?? GetCanonical(firstDto, "description"),
                Tagline = GetCanonical(firstDto, "tagline"),
                Creator = creator,
                Director = string.Equals(primaryMediaType, "TV", StringComparison.OrdinalIgnoreCase)
                    ? null
                    : GetCanonical(firstDto, "director"),
                Writer = GetCanonical(firstDto, "writer"),
                ReleaseDate = releaseDate,
                UniverseStatus = h.UniverseStatus.ToStorageValue(),
                CreatedAt = h.CreatedAt,
                Network = GetCanonical(firstDto, "network"),
                Year = GetCanonical(firstDto, "release_year") ?? GetCanonical(firstDto, "year"),
                EarliestYear = contentYears.Count > 0 ? contentYears.Min() : null,
                LatestYear = contentYears.Count > 0 ? contentYears.Max() : null,
                SeasonCount = string.Equals(primaryMediaType, "TV", StringComparison.OrdinalIgnoreCase)
                    ? h.Works
                        .Select(work => GetCanonical(work.ToContract(), "season_number"))
                        .Where(value => !string.IsNullOrWhiteSpace(value))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Count()
                    : null,
            };
        }
    }
}
