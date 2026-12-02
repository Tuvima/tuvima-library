using MediaEngine.Api.Http;
using MediaEngine.Api.Services.Display;
using MediaEngine.Api.Services.ReadServices;
using MediaEngine.Application.Display;
using MediaEngine.Contracts.Collections;
using MediaEngine.Domain;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using static MediaEngine.Api.Services.Collections.CollectionResponseFormatting;
using static MediaEngine.Api.Services.Collections.CollectionStreamUrls;

namespace MediaEngine.Api.Services.Collections;

/// <summary>
/// Reads the browse views that group works by a field (by show, by artist, by album): the drill-down detail of one group and the
/// list of groups. Moved out of <c>CollectionEndpoints</c> unchanged (health pass WP19).
/// </summary>
internal sealed class CollectionSystemViewService(
    ICanonicalValueRepository canonicalRepo,
    ICollectionBrowseReadService browseReadService,
    IDisplayProjectionReadService display,
    IUnmatchedAssetRepository unmatchedAssets,
    BrowseFolderScope folderScope,
    AlbumTrackManifestService manifestService)
{
    public async Task<CollectionOutcome<CollectionGroupDetailDto>> GetSystemViewDetailAsync(
        string? groupField,
        string? groupValue,
        string? mediaType,
        string? artistName,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(groupField) || string.IsNullOrWhiteSpace(groupValue))
        {
            return CollectionOutcome.BadRequest("groupField and groupValue parameters are required");
        }

        // Determine the secondary grouping field and sort fields based on the primary group
        var (secondaryGroup, sortFields) = groupField.ToLowerInvariant() switch
        {
            "show_name" => ("season_number", "season_number, episode_number, title"),
            "artist" => ("album", "album, CAST(track_number AS INTEGER), title"),
            "album" => ((string?)null, "CAST(track_number AS INTEGER), title"),
            "series" => ((string?)null, "CAST(series_index AS INTEGER), title"),
            _ => ((string?)null, "title"),
        };

        // Label for secondary groups
        var secondaryLabelPrefix = groupField.ToLowerInvariant() switch
        {
            "show_name" => "Season ",
            "artist" => (string?)null, // use album name directly
            _ => null,
        };

        var visibleWorkIds = await display.LoadVisibleWorkIdsAsync(ct);
        var rows = (await browseReadService.GetSystemViewDetailWorksAsync(
            groupField,
            groupValue,
            mediaType,
            artistName,
            ct))
            .Where(row => visibleWorkIds.Contains(row.WorkId))
            .ToList();
        // sectionKey → owned CollectionGroupWorkDtos. Unowned items are merged after
        // the reader loop using child_entities_json from the parent.
        var sectionMap = new Dictionary<string, List<CollectionGroupWorkDto>>(StringComparer.OrdinalIgnoreCase);
        string? combinedCreator = null;
        string? combinedCover = null;
        string? combinedBackground = null;
        string? combinedBanner = null;
        string? combinedHero = null;
        string? combinedLogo = null;
        string? combinedPrimaryColor = null;
        string? combinedSecondaryColor = null;
        string? combinedAccentColor = null;
        string? combinedGenre = null;
        string? combinedNetwork = null;
        Guid? combinedRootWorkId = null;
        var allYears = new List<string>();
        int totalItems = 0;
        // Collect child_entities_json from any owned work that carries it.
        string? collectedChildJson = null;
        var isMusicAlbumGroup = string.Equals(mediaType, "Music", StringComparison.OrdinalIgnoreCase)
            && string.Equals(groupField, "album", StringComparison.OrdinalIgnoreCase);

        foreach (var row in rows)
        {
            var workId = row.WorkId;
            var assetId = row.AssetId;
            var rootWorkId = row.RootWorkId;
            var title = row.Title;
            var episodeTitle = row.EpisodeTitle;
            // A provider's web link never reaches the browser: the file's cover route serves the Engine's copy.
            var cover = assetId.HasValue
                ? DisplayArtworkUrlResolver.Resolve(row.Cover, assetId.Value, "cover", state: "present")
                : DisplayArtworkUrlResolver.IsExternalProviderUrl(row.Cover) ? null : row.Cover;
            var background = row.Background;
            string? banner = null;
            var hero = row.Hero;
            var logo = row.Logo;
            var primaryColor = row.PrimaryColor;
            var secondaryColor = row.SecondaryColor;
            var accentColor = row.AccentColor;
            var genre = row.Genre;
            var durationSecondsValue = row.DurationSecondsValue;
            var duration = row.Duration;
            var runtime = row.Runtime;
            var rawDuration = durationSecondsValue ?? duration ?? runtime;
            var durationSeconds = isMusicAlbumGroup ? NormalizeAudioDurationSeconds(rawDuration) : null;
            var displayDuration = isMusicAlbumGroup ? FormatAudioDuration(durationSeconds, rawDuration) : rawDuration;
            var releaseYear = row.ReleaseYear;
            var yearVal = row.YearValue;
            var episodeNum = row.EpisodeNumber;
            var trackNum = row.TrackNumber;
            var discNum = row.DiscNumber;
            var appleMusicId = row.AppleMusicId;
            var seqIndex = row.SeriesIndex;
            var childJson = row.ChildEntitiesJson;

            // Accumulate the first non-null child_entities_json we encounter —
            // it may appear on any owned sibling in the same group.
            collectedChildJson ??= string.IsNullOrWhiteSpace(childJson) ? null : childJson;

            // Determine creator (author, director, artist, or network for TV)
            var creator = row.Author;
            var directorVal = row.Director;
            var artistVal = row.Artist;
            var networkVal = row.Network;
            // For TV, prefer network over director as the header creator
            if (mediaType == "TV")
            {
                creator ??= networkVal ?? directorVal ?? artistVal;
            }
            else
            {
                creator ??= directorVal ?? artistVal;
            }

            combinedCreator ??= creator;
            combinedCover ??= cover;
            combinedBackground ??= background;
            combinedBanner ??= banner;
            combinedHero ??= hero;
            combinedLogo ??= logo;
            combinedPrimaryColor ??= primaryColor;
            combinedSecondaryColor ??= secondaryColor;
            combinedAccentColor ??= accentColor;
            combinedGenre ??= genre;
            combinedRootWorkId ??= rootWorkId;

            combinedNetwork ??= networkVal;

            var year = releaseYear ?? yearVal;
            if (!string.IsNullOrWhiteSpace(year))
            {
                allYears.Add(year);
            }

            // Build group key for sections
            string sectionKey;
            if (secondaryGroup is not null)
            {
                var secVal = secondaryGroup switch
                {
                    "season_number" => row.SeasonNumber,
                    "album" => row.Album,
                    _ => null,
                };
                sectionKey = secVal ?? "Unknown";
            }
            else
            {
                sectionKey = "_flat";
            }

            if (!sectionMap.TryGetValue(sectionKey, out var items))
            {
                items = [];
                sectionMap[sectionKey] = items;
            }

            items.Add(new CollectionGroupWorkDto
            {
                WorkId = workId,
                AssetId = assetId,
                Title = episodeTitle ?? title ?? $"Item {workId.ToString("N")[..8]}",
                Year = year,
                Duration = displayDuration,
                DurationSeconds = durationSeconds,
                CoverUrl = cover,
                BackgroundUrl = background,
                BannerUrl = banner,
                HeroUrl = hero,
                Episode = episodeNum,
                TrackNumber = trackNum,
                DiscNumber = ParseNullableInt(discNum),
                AppleMusicId = appleMusicId,
                Ordinal = int.TryParse(seqIndex, out var si) ? si : null,
                Status = "Provisional",
                IsOwned = true,
            });

            totalItems++;
        }

        // M-083: Merge unowned items from child_entities_json.
        // For TV shows the JSON has an "episodes" array grouped by season;
        // for music it has "tracks"; for comics "issues". We use the same
        // child-entity parsing used by MergeUnownedMusicTracks.
        IReadOnlyList<CanonicalValue> rootCanonicals = [];
        if (isMusicAlbumGroup && combinedRootWorkId.HasValue)
        {
            rootCanonicals = await canonicalRepo.GetByEntityAsync(combinedRootWorkId.Value, ct);
            collectedChildJson ??= FirstCanonicalValue(rootCanonicals, MetadataFieldConstants.ChildEntitiesJson);
            collectedChildJson = await manifestService.EnsureAlbumTrackManifestAsync(
                combinedRootWorkId,
                combinedCreator,
                groupValue,
                collectedChildJson,
                rootCanonicals,
                ct);
        }

        if (!string.IsNullOrWhiteSpace(collectedChildJson))
        {
            manifestService.MergeUnownedChildEntities(
                sectionMap,
                collectedChildJson,
                groupField,
                secondaryGroup,
                combinedCover);
        }

        var paletteRow = combinedRootWorkId.HasValue
            ? await browseReadService.GetAssetPaletteAsync(combinedRootWorkId.Value, ct)
            : null;
        var palette = ResolvePalette(rootCanonicals, paletteRow);
        combinedPrimaryColor ??= palette.PrimaryColor;
        combinedSecondaryColor ??= palette.SecondaryColor;
        combinedAccentColor ??= palette.AccentColor;
        var rootWikidataQid = FirstCanonicalValue(rootCanonicals, BridgeIdKeys.WikidataQid);
        var rootDescription = FirstCanonicalValue(rootCanonicals, MetadataFieldConstants.Description);
        var rootTagline = FirstCanonicalValue(rootCanonicals, MetadataFieldConstants.Tagline);
        var rootReleaseDate = NormalizeReleaseDate(
            FirstCanonicalValue(rootCanonicals, "release_date", "date", "year"));

        var years = allYears.Distinct().OrderBy(y => y).ToList();
        string? yearRange = years.Count switch
        {
            0 => null,
            1 => years[0],
            _ => $"{years[0]}–{years[^1]}",
        };

        // Build seasons/sections if we have a secondary group
        List<CollectionGroupSeasonDto> seasons;
        List<CollectionGroupWorkDto> flatWorks;

        // Recalculate totalItems to include unowned rows added during merge.
        totalItems = sectionMap.Values.Sum(v => v.Count);

        if (secondaryGroup is not null && sectionMap.Count > 0 && !sectionMap.ContainsKey("_flat"))
        {
            seasons = sectionMap
                .OrderBy(kvp => int.TryParse(kvp.Key, out var n) ? n : int.MaxValue)
                .ThenBy(kvp => kvp.Key)
                .Select((kvp, idx) => new CollectionGroupSeasonDto
                {
                    SeasonNumber = int.TryParse(kvp.Key, out var sn) ? sn : idx,
                    SeasonLabel = secondaryLabelPrefix is not null
                        ? $"{secondaryLabelPrefix}{kvp.Key}"
                        : kvp.Key,
                    Episodes = kvp.Value,
                })
                .ToList();
            flatWorks = [];
        }
        else
        {
            seasons = [];
            flatWorks = sectionMap.Values.SelectMany(v => v).ToList();
            if (isMusicAlbumGroup)
            {
                flatWorks = flatWorks
                    .OrderBy(item => int.TryParse(item.TrackNumber, out var trackNumber) ? trackNumber : item.Ordinal ?? int.MaxValue)
                    .ThenBy(item => item.Title, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
        }

        var response = new CollectionGroupDetailDto
        {
            CollectionId = Guid.Empty,
            DisplayName = groupValue,
            RootWorkId = combinedRootWorkId,
            WikidataQid = rootWikidataQid,
            PrimaryMediaType = mediaType ?? "Unknown",
            CoverUrl = combinedCover,
            BackgroundUrl = combinedBackground,
            BannerUrl = combinedBanner,
            HeroUrl = combinedHero,
            LogoUrl = combinedLogo,
            DominantColors = palette.DominantColors,
            PrimaryColor = combinedPrimaryColor,
            SecondaryColor = combinedSecondaryColor,
            AccentColor = combinedAccentColor,
            Description = rootDescription,
            Tagline = rootTagline,
            Creator = combinedCreator,
            ReleaseDate = rootReleaseDate,
            YearRange = yearRange,
            Genre = combinedGenre,
            Network = combinedNetwork,
            TotalItems = totalItems,
            Seasons = seasons,
            Works = flatWorks,
        };

        return response;
    }

    public async Task<List<ContentGroupDto>> GetSystemViewGroupsAsync(
        string? mediaType,
        string? groupField,
        Guid? libraryId,
        bool? unmatched,
        string? folder,
        CancellationToken ct)
    {
        // libraryId and unmatched narrow the works after authorization, exactly as /display/browse does (BrowseNarrowing); folder narrows them to one folder of the library.
        var visibleWorkIds = BrowseFolderScope.Narrow(
            await BrowseNarrowing.VisibleWorkIdsAsync(display, unmatchedAssets, libraryId, unmatched == true, ct),
            await folderScope.WorksAsync(folder, libraryId, ct));
        var result = await browseReadService.GetSystemViewGroupsAsync(
            mediaType, groupField, ct, visibleWorkIds);
        var normalizedGroups = NormalizeSystemViewGroups(result, mediaType, groupField);
        return normalizedGroups
            .OrderBy(group => group.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
