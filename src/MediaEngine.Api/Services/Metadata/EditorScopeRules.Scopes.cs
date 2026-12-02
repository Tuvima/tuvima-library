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

internal static partial class EditorScopeRules
{
    internal static List<EditorScopeResolution> BuildEditorScopes(
        EditorLaunchContext launch,
        LibraryItemDetail? detail,
        IReadOnlyDictionary<string, string> canonicalMap,
        LibraryItemDetail? rootDetail,
        IReadOnlyDictionary<string, string> rootCanonicalMap)
    {
        var scopes = new List<EditorScopeResolution>();
        var mediaType = NormalizeEditorMediaType(launch.MediaType);
        var itemTitle = StringHelpers.FirstNonBlankOr(string.Empty, detail?.Title, GetCanonicalValue(canonicalMap, "title"), "Item");
        var rootTitle = StringHelpers.FirstNonBlankOr(string.Empty, rootDetail?.Title, GetCanonicalValue(rootCanonicalMap, "title"), itemTitle);
        var itemYear = StringHelpers.FirstNonBlankOr(string.Empty, detail?.Year, GetCanonicalValue(canonicalMap, "year"));
        var rootYear = StringHelpers.FirstNonBlankOr(string.Empty, rootDetail?.Year, GetCanonicalValue(rootCanonicalMap, "year"), itemYear);
        var showName = StringHelpers.FirstNonBlankOr(string.Empty, GetCanonicalValue(rootCanonicalMap, "title"), GetCanonicalValue(canonicalMap, "show_name"), detail?.ShowName, rootTitle, itemTitle);
        var seasonNumber = StringHelpers.FirstNonBlankOr(string.Empty, GetCanonicalValue(canonicalMap, "season_number"), detail?.SeasonNumber);
        var episodeNumber = StringHelpers.FirstNonBlankOr(string.Empty, GetCanonicalValue(canonicalMap, "episode_number"), detail?.EpisodeNumber);
        var episodeTitle = StringHelpers.FirstNonBlankOr(string.Empty,
            detail?.EpisodeTitle,
            GetCanonicalValue(canonicalMap, "episode_title"),
            GetCanonicalValue(canonicalMap, "title"),
            itemTitle,
            "Episode");
        // Credits are multi-valued, so they live only in canonical_value_arrays. The library detail's Artist is
        // read from there on the album (album_artist, then artist, then performer, by ordinal).
        var artistName = StringHelpers.FirstNonBlankOr(string.Empty,
            rootDetail?.Artist,
            detail?.Artist,
            itemTitle);
        var albumName = StringHelpers.FirstNonBlankOr(string.Empty,
            GetCanonicalValue(canonicalMap, "album"),
            GetCanonicalValue(rootCanonicalMap, "album"),
            rootTitle,
            itemTitle,
            "Album");
        var seriesName = StringHelpers.FirstNonBlankOr(string.Empty, GetCanonicalValue(canonicalMap, "series"), rootTitle, detail?.Series);
        var seasonLabel = string.IsNullOrWhiteSpace(seasonNumber) ? "Season" : $"Season {seasonNumber}";
        var episodeLabel = !string.IsNullOrWhiteSpace(episodeNumber)
            ? $"Episode {episodeNumber}"
            : "Episode";
        var rootWorkId = launch.RootWorkId == Guid.Empty ? launch.WorkId : launch.RootWorkId;
        var hasParentScope = launch.ParentWorkId.HasValue && launch.ParentWorkId.Value != Guid.Empty;
        var hasDistinctRoot = rootWorkId != Guid.Empty && rootWorkId != launch.WorkId;
        var launchWorkKind = launch.WorkKind.Trim().ToLowerInvariant();
        var isParentLaunch = string.Equals(launchWorkKind, "parent", StringComparison.OrdinalIgnoreCase);
        var containerFolder = ArtworkScopeService.GetContainerFolderPath(launch.RepresentativeMediaFilePath);
        var seriesFolder = ArtworkScopeService.GetSeriesFolderPath(launch.RepresentativeMediaFilePath);
        var seasonFolder = ArtworkScopeService.GetSeasonFolderPath(launch.RepresentativeMediaFilePath);
        var artistFolder = ArtworkScopeService.GetArtistFolderPath(launch.RepresentativeMediaFilePath);

        switch (mediaType)
        {
            case "TV":
                // An episode always gets its own scope, whose field id is the episode's work id (the id the item dropdown asks
                // for). Episodes filed straight under the show, with no season level, have the show as their parent: that parent is
                // the Series scope, so they get no Season scope.
                var isEpisodeLaunch = string.Equals(launchWorkKind, "child", StringComparison.OrdinalIgnoreCase)
                    && hasParentScope;
                var isSeasonLaunch = isParentLaunch && hasParentScope;
                var seasonWorkId = isSeasonLaunch
                    ? launch.WorkId
                    : isEpisodeLaunch && launch.ParentWorkId!.Value != rootWorkId
                        ? launch.ParentWorkId!.Value
                        : Guid.Empty;

                scopes.Add(new EditorScopeResolution(
                    "series",
                    "Series",
                    0,
                    hasDistinctRoot ? rootWorkId : launch.WorkId,
                    "Work",
                    hasDistinctRoot ? rootWorkId : launch.WorkId,
                    "Work",
                    showName,
                    rootYear,
                    showName,
                    "show",
                    "Series metadata and show artwork live here.",
                    null,
                    CanEditFields: true,
                    CanEditArtwork: true,
                    MediaType: mediaType,
                    ArtworkFolderPath: seriesFolder ?? containerFolder,
                    RepresentativeMediaFilePath: launch.RepresentativeMediaFilePath));

                if (seasonWorkId != Guid.Empty)
                {
                    scopes.Add(new EditorScopeResolution(
                        "season",
                        "Season",
                        1,
                        seasonWorkId,
                        "Work",
                        seasonWorkId,
                        "Work",
                        seasonLabel,
                        showName,
                        seasonLabel,
                        "show",
                        "Season metadata and season artwork live here.",
                        "Series artwork is managed on the Series scope.",
                        CanEditFields: true,
                        CanEditArtwork: true,
                        MediaType: mediaType,
                        ArtworkFolderPath: seasonFolder ?? containerFolder,
                        RepresentativeMediaFilePath: launch.RepresentativeMediaFilePath));
                }

                if (isEpisodeLaunch)
                {
                    scopes.Add(new EditorScopeResolution(
                        "episode",
                        "Episode",
                        2,
                        launch.WorkId,
                        "Work",
                        launch.WorkId,
                        "Work",
                        episodeTitle,
                        string.Join(" · ", new[] { showName, seasonLabel, episodeLabel }
                            .Where(value => !string.IsNullOrWhiteSpace(value))),
                        episodeTitle,
                        "show_episode",
                        "Episode metadata and episode still artwork live here.",
                        "Series posters and backdrops remain managed on the Series scope.",
                        CanEditFields: true,
                        CanEditArtwork: true,
                        MediaType: mediaType,
                        ArtworkFolderPath: null,
                        RepresentativeMediaFilePath: launch.RepresentativeMediaFilePath));
                }
                break;

            case "Music":
                scopes.Add(new EditorScopeResolution(
                    "album",
                    "Album",
                    0,
                    rootWorkId,
                    "Work",
                    rootWorkId,
                    "Work",
                    albumName,
                    artistName,
                    albumName,
                    "album",
                    "Album metadata and cover artwork live here.",
                    null,
                    CanEditFields: true,
                    CanEditArtwork: true,
                    MediaType: mediaType,
                    ArtworkFolderPath: containerFolder,
                    RepresentativeMediaFilePath: launch.RepresentativeMediaFilePath));

                if (launch.WorkId != rootWorkId || hasParentScope)
                {
                    scopes.Add(new EditorScopeResolution(
                        "track",
                        "Track",
                        1,
                        launch.WorkId,
                        "Work",
                        null,
                        null,
                        itemTitle,
                        albumName,
                        itemTitle,
                        "track",
                        "Track metadata lives here. Artwork is inherited from the album.",
                        "Track artwork is inherited from the album.",
                        CanEditFields: true,
                        CanEditArtwork: false,
                        MediaType: mediaType,
                        ArtworkFolderPath: null,
                        RepresentativeMediaFilePath: launch.RepresentativeMediaFilePath));
                }
                break;

            case "Movies":
                if (hasDistinctRoot || isParentLaunch)
                {
                    scopes.Add(new EditorScopeResolution(
                        "series", "Film series", 0, rootWorkId, "Work", rootWorkId, "Work",
                        seriesName, rootYear, seriesName, "series",
                        "Series appearance and ordered movies live here.", null,
                        CanEditFields: true, CanEditArtwork: true, MediaType: mediaType,
                        ArtworkFolderPath: seriesFolder ?? containerFolder,
                        RepresentativeMediaFilePath: launch.RepresentativeMediaFilePath));
                }
                if (!isParentLaunch)
                {
                    scopes.Add(new EditorScopeResolution(
                        "item", "Movie", hasDistinctRoot ? 1 : 0, launch.WorkId, "Work", launch.WorkId, "Work",
                        itemTitle, StringHelpers.FirstNonBlankOr(string.Empty, detail?.Director, itemYear), itemTitle,
                        "movie_identity", "Movie metadata and artwork live here.", null,
                        CanEditFields: true, CanEditArtwork: true, MediaType: mediaType,
                        ArtworkFolderPath: containerFolder,
                        RepresentativeMediaFilePath: launch.RepresentativeMediaFilePath));
                }
                break;

            case "Comics":
            case "Audiobooks":
            case "Books":
                var leafScopeId = mediaType switch
                {
                    "Comics" => "issue",
                    "Audiobooks" => "audiobook",
                    _ => "book",
                };
                var leafLabel = mediaType switch
                {
                    "Comics" => "Issue",
                    "Audiobooks" => "Audiobook",
                    _ => "Book",
                };
                var hasStructuralSeries = hasDistinctRoot || isParentLaunch;

                if (hasStructuralSeries)
                {
                    scopes.Add(new EditorScopeResolution(
                        "series",
                        "Series",
                        0,
                        rootWorkId,
                        "Work",
                        rootWorkId,
                        "Work",
                        seriesName,
                        StringHelpers.FirstNonBlankOr(string.Empty, detail?.Author, rootYear),
                        seriesName,
                        "series",
                        $"{mediaType.TrimEnd('s')} series details and ordered works live here.",
                        null,
                        CanEditFields: true,
                        CanEditArtwork: true,
                        MediaType: mediaType,
                        ArtworkFolderPath: seriesFolder ?? containerFolder,
                        RepresentativeMediaFilePath: launch.RepresentativeMediaFilePath));
                }

                if (!isParentLaunch || !hasStructuralSeries)
                {
                    scopes.Add(new EditorScopeResolution(
                        leafScopeId,
                        leafLabel,
                        hasStructuralSeries ? 1 : 0,
                        launch.WorkId,
                        "Work",
                        launch.WorkId,
                        "Work",
                        itemTitle,
                        StringHelpers.FirstNonBlankOr(string.Empty, seriesName, itemYear),
                        itemTitle,
                        mediaType switch
                        {
                            "Comics" => "issue",
                            "Audiobooks" => "audiobook_identity",
                            _ => "book_identity",
                        },
                        $"{leafLabel} metadata and owned artwork live here.",
                        hasStructuralSeries ? $"Series-owned information is inherited from {seriesName}." : null,
                        CanEditFields: true,
                        CanEditArtwork: true,
                        MediaType: mediaType,
                        ArtworkFolderPath: containerFolder,
                        RepresentativeMediaFilePath: launch.RepresentativeMediaFilePath));
                }
                break;

            case "Videos":
                // A folder of Other videos (a course, a saved channel): a series, its sections (sub-folders) and its videos. Every
                // scope's field id is the work it edits, so the id a page or the item dropdown passes is the id the scope answers to.
                // The words are the folder's own (VideoFolderWording): never Season, Episode or S01E02.
                var isVideoSectionLaunch = isParentLaunch && hasParentScope;
                var videoSectionWorkId = isVideoSectionLaunch
                    ? launch.WorkId
                    : !isParentLaunch && hasParentScope && launch.ParentWorkId!.Value != rootWorkId
                        ? launch.ParentWorkId!.Value
                        : Guid.Empty;
                var hasVideoSeries = hasDistinctRoot || isParentLaunch;
                var videoSeriesTitle = StringHelpers.FirstNonBlankOr(string.Empty, rootTitle, seriesName, itemTitle);

                if (hasVideoSeries)
                {
                    scopes.Add(new EditorScopeResolution(
                        "series", "Series", 0, rootWorkId, "Work", rootWorkId, "Work",
                        videoSeriesTitle, VideoFolderWording.KindLabel, videoSeriesTitle, "item",
                        "Series details and its picture live here.", null,
                        CanEditFields: true, CanEditArtwork: true, MediaType: mediaType,
                        ArtworkFolderPath: seriesFolder ?? containerFolder,
                        RepresentativeMediaFilePath: launch.RepresentativeMediaFilePath));
                }

                if (videoSectionWorkId != Guid.Empty)
                {
                    var sectionTitle = isVideoSectionLaunch ? itemTitle : VideoFolderWording.SectionLabel;
                    scopes.Add(new EditorScopeResolution(
                        "section", VideoFolderWording.SectionLabel, 1, videoSectionWorkId, "Work", videoSectionWorkId, "Work",
                        sectionTitle, videoSeriesTitle, sectionTitle, "item",
                        "Section details and its picture live here.",
                        "The Series picture is managed on the Series scope.",
                        CanEditFields: true, CanEditArtwork: true, MediaType: mediaType,
                        ArtworkFolderPath: containerFolder,
                        RepresentativeMediaFilePath: launch.RepresentativeMediaFilePath));
                }

                if (!isParentLaunch)
                {
                    scopes.Add(new EditorScopeResolution(
                        "video", VideoFolderWording.ItemLabel, hasVideoSeries ? (videoSectionWorkId != Guid.Empty ? 2 : 1) : 0,
                        launch.WorkId, "Work", launch.WorkId, "Work",
                        itemTitle, hasVideoSeries ? videoSeriesTitle : itemYear, itemTitle, "item",
                        "Video details and its picture live here.",
                        hasVideoSeries ? $"The Series picture is managed on {videoSeriesTitle}." : null,
                        CanEditFields: true, CanEditArtwork: true, MediaType: mediaType,
                        ArtworkFolderPath: containerFolder,
                        RepresentativeMediaFilePath: launch.RepresentativeMediaFilePath));
                }
                break;

            default:
                scopes.Add(new EditorScopeResolution(
                    "item",
                    "Item",
                    0,
                    launch.WorkId,
                    "Work",
                    launch.WorkId,
                    "Work",
                    itemTitle,
                    StringHelpers.FirstNonBlankOr(string.Empty, seriesName, itemYear),
                    itemTitle,
                    "item",
                    "Item metadata and artwork live here.",
                    null,
                    CanEditFields: true,
                    CanEditArtwork: true,
                    MediaType: mediaType,
                    ArtworkFolderPath: containerFolder,
                    RepresentativeMediaFilePath: launch.RepresentativeMediaFilePath));
                break;
        }

        return scopes;
    }
}
