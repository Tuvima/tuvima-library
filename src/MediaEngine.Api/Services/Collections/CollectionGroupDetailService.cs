using MediaEngine.Api.Http;
using MediaEngine.Api.Models;
using MediaEngine.Api.Services.Artwork;
using MediaEngine.Api.Services.Display;
using MediaEngine.Api.Services.ReadServices;
using MediaEngine.Application.Artwork;
using MediaEngine.Application.Collections;
using MediaEngine.Application.Display;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Collections;
using MediaEngine.Contracts.Persons;
using MediaEngine.Domain;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Services;
using Microsoft.Extensions.Logging;
using static MediaEngine.Application.Collections.CollectionResponseFormatting;
using static MediaEngine.Api.Services.Collections.CollectionStreamUrls;

namespace MediaEngine.Api.Services.Collections;

/// <summary>
/// Builds the detail answer for one collection (its header, seasons or tracks and top cast) and for an artist looked up by name.
/// Moved out of <c>CollectionEndpoints</c> unchanged (health pass WP19).
/// </summary>
internal sealed class CollectionGroupDetailService(
    ICollectionRepository collectionRepo,
    ICanonicalValueRepository canonicalRepo,
    ICanonicalValueArrayRepository canonicalArrayRepo,
    IPersonRepository personRepo,
    IPersonCreditReadService personCreditReadService,
    ICollectionBrowseReadService browseReadService,
    IDisplayProjectionReadService display,
    AlbumTrackManifestService manifestService,
    ILoggerFactory loggerFactory)
{
    public async Task<CollectionOutcome<CollectionGroupDetailDto>> GetGroupDetailAsync(Guid collectionId, CancellationToken ct)
    {
        var collection = await collectionRepo.GetCollectionWithWorksAsync(collectionId, ct);
        if (collection is null)
        {
            return CollectionOutcome.NotFound($"Collection '{collectionId}' not found.");
        }

        var visibleProjection = await display.LoadWorksAsync(ct);
        var visibleWorkIds = visibleProjection.Select(work => work.WorkId).ToHashSet();
        var visibleWorks = collection.Works
            .Where(work => visibleWorkIds.Contains(work.Id))
            .ToList();
        if (visibleWorks.Count == 0)
        {
            return CollectionOutcome.NotFound($"Collection '{collectionId}' not found.");
        }

        // Determine primary media type from the works.
        var primaryMediaType = visibleWorks
            .GroupBy(w => w.MediaType.ToString())
            .OrderByDescending(g => g.Count())
            .FirstOrDefault()?.Key;

        bool isTv = string.Equals(primaryMediaType, "TV", StringComparison.OrdinalIgnoreCase);
        bool isMusic = string.Equals(primaryMediaType, "Music", StringComparison.OrdinalIgnoreCase);

        // Phase 4 — resolve the topmost Work id for the collection by walking the
        // parent_work_id chain from any of the collection's works (they all share
        // the same root parent in a ContentGroup collection). Parent-scope canonical
        // values (author, cover, genre, network, year) live on this row.
        Guid? rootParentWorkId = null;
        IReadOnlyList<CanonicalValue> parentCvs = [];
        if (visibleWorks.Count > 0)
        {
            var rid = await browseReadService.GetRootWorkIdAsync(visibleWorks[0].Id, ct);
            if (rid.HasValue)
            {
                rootParentWorkId = rid.Value;
                parentCvs = await canonicalRepo.GetByEntityAsync(rid.Value, ct);
            }
        }

        string? ParentCv(string key) =>
            parentCvs.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase))?.Value;

        var rootWorkQid = collection.WikidataQid ?? ParentCv(BridgeIdKeys.WikidataQid);
        var primaryAssetIds = visibleProjection
            .Where(work => visibleWorkIds.Contains(work.WorkId))
            .GroupBy(work => work.WorkId)
            .ToDictionary(group => group.Key, group => (Guid?)group.First().AssetId);

        // Subtitle languages are multi-valued, so they are array rows on the primary asset
        // rather than scalar canonical values on the work.
        var assetArrays = await canonicalArrayRepo.GetAllByEntitiesAsync(
            primaryAssetIds.Values.Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList(),
            ct);
        IReadOnlyList<string> SubtitleLanguagesFor(Guid? assetId) =>
            assetId is { } id
            && assetArrays.TryGetValue(id, out var arrays)
            && arrays.TryGetValue(MetadataFieldConstants.SubtitleLanguages, out var entries)
                ? entries.OrderBy(entry => entry.Ordinal).Select(entry => entry.Value).ToList()
                : [];

        // Build per-work DTOs.
        var workDtos = visibleWorks
            .OrderBy(w => w.Ordinal ?? int.MaxValue)
            .ThenBy(w => w.Id)
            .Select(w =>
            {
                var workDto = w.ToContract();
                string? title = (isTv ? GetCanonical(workDto, "episode_title") : null)
                                     ?? GetCanonical(workDto, "title")
                                     ?? $"Work {w.Id.ToString("N")[..8]}";
                string? year = GetCanonical(workDto, "release_year")
                                     ?? GetCanonical(workDto, "year");
                string? duration = GetCanonical(workDto, "duration_seconds")
                                     ?? GetCanonical(workDto, "duration_sec")
                                     ?? GetCanonical(workDto, "duration")
                                     ?? GetCanonical(workDto, "runtime");
                var durationSeconds = isMusic ? NormalizeAudioDurationSeconds(duration) : null;
                var displayDuration = isMusic ? FormatAudioDuration(durationSeconds, duration) : duration;
                var primaryAssetId = primaryAssetIds.GetValueOrDefault(w.Id);
                string? coverUrl = BuildCoverStreamUrl(w, primaryAssetId);
                string? backgroundUrl = BuildBackgroundStreamUrl(w, primaryAssetId);
                string? bannerUrl = null;
                string? season = GetCanonical(workDto, "season_number");
                string? episode = GetCanonical(workDto, "episode_number");
                string? trackNumber = GetCanonical(workDto, "track_number");
                string? discNumber = GetCanonical(workDto, "disc_number");
                string? appleMusicId = GetCanonical(workDto, BridgeIdKeys.AppleMusicId);
                string? description = GetCanonical(workDto, "description");
                string? director = GetCanonical(workDto, "director");
                string? writer = GetCanonical(workDto, "writer");
                string? releaseDate = NormalizeReleaseDate(
                    GetCanonical(workDto, "release_date")
                    ?? GetCanonical(workDto, "date")
                    ?? GetCanonical(workDto, "year"));

                // Derive a display status from wikidata_status / match_level.
                string status = w.WikidataStatus switch
                {
                    WikidataLinkStatus.Confirmed => "Verified",
                    WikidataLinkStatus.Skipped => "Unlinked",
                    _ => "Provisional",
                };

                // Pipeline stage stubs — state is derived from match/wikidata status.
                var stage1 = new LibraryPipelineStageDto
                {
                    State = w.MatchLevel is WorkMatchLevel.RetailOnly
                        or WorkMatchLevel.Work
                        or WorkMatchLevel.Edition
                        ? "done"
                        : "pending",
                    Label = "Retail",
                };
                var stage2 = new LibraryPipelineStageDto
                {
                    State = w.WikidataStatus == WikidataLinkStatus.Confirmed ? "done" : "pending",
                    Label = "Wikidata",
                };
                var stage3 = new LibraryPipelineStageDto
                {
                    State = "pending",
                    Label = "Universe",
                };

                return new CollectionGroupWorkDto
                {
                    WorkId = w.Id,
                    AssetId = primaryAssetIds.GetValueOrDefault(w.Id),
                    Title = title,
                    Ordinal = w.Ordinal,
                    Year = year,
                    Duration = displayDuration,
                    DurationSeconds = durationSeconds,
                    CoverUrl = coverUrl,
                    BackgroundUrl = backgroundUrl,
                    BannerUrl = bannerUrl,
                    HeroUrl = null,
                    WikidataQid = w.WikidataQid,
                    Season = season,
                    Episode = episode,
                    TrackNumber = trackNumber,
                    DiscNumber = ParseNullableInt(discNumber),
                    AppleMusicId = appleMusicId,
                    Status = status,
                    Description = description,
                    Director = director,
                    Writer = writer,
                    ReleaseDate = releaseDate,
                    PlaybackSummary = BuildPlaybackSummaryFromWork(workDto, SubtitleLanguagesFor(primaryAssetId)),
                    Stage1 = stage1,
                    Stage2 = stage2,
                    Stage3 = stage3,
                };
            })
            .ToList();

        // Collection-level header canonical values come from the topmost Work row.
        // Phase 4 — parent-scoped fields (author, director, artist, genre, cover,
        // network) live on the root parent Work, not on individual child works.
        string? collectionCreator = await ResolveGroupCreatorAsync(canonicalArrayRepo, rootParentWorkId, isMusic, ct);
        string? collectionDirector = isTv ? null : ParentCv("director");
        string? collectionWriter = ParentCv("writer");
        string? collectionGenre = ParentCv("genre");
        string? collectionNetwork = isTv ? ParentCv("network") : null;
        string? collectionDescription = ParentCv("description");
        string? collectionTagline = ParentCv("tagline");
        string? collectionReleaseDate = NormalizeReleaseDate(
            ParentCv("release_date")
            ?? ParentCv("date")
            ?? ParentCv("year"));
        var paletteRow = rootParentWorkId.HasValue
            ? await browseReadService.GetAssetPaletteAsync(rootParentWorkId.Value, ct)
            : null;
        var collectionPalette = ResolvePalette(parentCvs, paletteRow);

        // Resolve cover URL as a /stream/ endpoint. Cover art is downloaded
        // to disk by CoverArtWorker and served via StreamEndpoints. We need
        // the root parent work's asset_id to build the URL.
        string? collectionCover = null;
        string? collectionBackground = null;
        string? collectionBanner = null;
        if (rootParentWorkId.HasValue)
        {
            if (await browseReadService.GetRepresentativeAssetIdAsync(rootParentWorkId.Value, ct) is { } rootAssetId)
            {
                var rootAssetStr = rootAssetId.ToString("D");
                collectionCover = $"/stream/{rootAssetStr}/cover";
                collectionBackground = $"/stream/{rootAssetStr}/background";
            }
        }

        // Year range from all works.
        var years = workDtos
            .Where(w => !string.IsNullOrWhiteSpace(w.Year))
            .Select(w => w.Year!)
            .Distinct()
            .OrderBy(y => y)
            .ToList();
        string? yearRange = years.Count switch
        {
            0 => null,
            1 => years[0],
            _ => $"{years[0]}–{years[^1]}",
        };

        // Build the response — TV uses seasons grouping, Music uses album grouping, others use flat works list.
        List<CollectionGroupSeasonDto> seasons = [];
        List<CollectionGroupWorkDto> flatWorks = [];
        var collectionChildJson = ParentCv(MetadataFieldConstants.ChildEntitiesJson);

        if (isTv)
        {
            seasons = workDtos
                .GroupBy(w => int.TryParse(w.Season, out var sn) ? sn : 0)
                .OrderBy(g => g.Key)
                .Select(g => new CollectionGroupSeasonDto
                {
                    SeasonNumber = g.Key,
                    SeasonLabel = $"Season {g.Key}",
                    Episodes = g.OrderBy(e => int.TryParse(e.Episode, out var en) ? en : e.Ordinal ?? int.MaxValue).ToList(),
                })
                .ToList();
        }
        else if (isMusic)
        {
            collectionChildJson = await manifestService.EnsureAlbumTrackManifestAsync(
                rootParentWorkId,
                collectionCreator,
                StringHelpers.FirstNonBlank(ParentCv(MetadataFieldConstants.Album), ParentCv(MetadataFieldConstants.Title), collection.DisplayName),
                collectionChildJson,
                parentCvs,
                ct);

            // Music: tracks are already within one album collection, show as flat list with track ordering
            var ownedTracks = workDtos
                .OrderBy(w => int.TryParse(w.TrackNumber, out var tn) ? tn : w.Ordinal ?? int.MaxValue)
                .ToList();
            flatWorks = AlbumTrackManifestService.MergeUnownedMusicTracks(ownedTracks, collectionChildJson, collectionCover);
        }
        else
        {
            flatWorks = workDtos;
        }

        // Top billed cast for TV and Movies — read the Parent-scoped
        // cast_member array (P161) and resolve each entry to a Person
        // record so the Dashboard can open the people drawer on click.
        // Capped at 10 entries to match the design.
        var topCast = new List<CastCreditDto>();
        bool hasCast = (isTv || string.Equals(primaryMediaType, "Movies", StringComparison.OrdinalIgnoreCase))
                       && rootParentWorkId.HasValue;
        if (hasCast)
        {
            topCast = await personCreditReadService.BuildForCollectionRootAsync(
                rootParentWorkId!.Value,
                rootWorkQid,
                ct);
        }

        var response = new CollectionGroupDetailDto
        {
            CollectionId = collection.Id,
            DisplayName = collection.DisplayName ?? $"Collection {collection.Id.ToString("N")[..8]}",
            RootWorkId = rootParentWorkId,
            WikidataQid = rootWorkQid,
            PrimaryMediaType = primaryMediaType,
            CoverUrl = collectionCover,
            BackgroundUrl = collectionBackground,
            BannerUrl = collectionBanner,
            DominantColors = collectionPalette.DominantColors,
            PrimaryColor = collectionPalette.PrimaryColor,
            SecondaryColor = collectionPalette.SecondaryColor,
            AccentColor = collectionPalette.AccentColor,
            Description = collectionDescription,
            Tagline = collectionTagline,
            Creator = collectionCreator,
            Director = collectionDirector,
            Writer = collectionWriter,
            ReleaseDate = collectionReleaseDate,
            YearRange = yearRange,
            Genre = collectionGenre,
            Network = collectionNetwork,
            SeasonCount = isTv ? seasons.Count : null,
            TopCast = topCast,
            TotalItems = isMusic ? flatWorks.Count : collection.Works.Count,
            Seasons = seasons,
            Works = flatWorks,
        };

        return response;
    }

    public async Task<CollectionOutcome<CollectionGroupDetailDto>> GetArtistDetailByNameAsync(string? artistName, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(artistName))
        {
            return CollectionOutcome.BadRequest("artistName parameter is required");
        }

        var visibleWorkIds = await display.LoadVisibleWorkIdsAsync(ct);
        var rows = (await browseReadService.GetArtistWorksAsync(artistName, ct))
            .Where(row => visibleWorkIds.Contains(row.WorkId))
            .ToList();
        var albumMap = new Dictionary<string, List<CollectionGroupWorkDto>>(StringComparer.OrdinalIgnoreCase);
        var albumCovers = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var albumYears = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var albumChildJson = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        string? combinedCreator = null;
        string? combinedGenre = null;
        var allYears = new List<string>();

        foreach (var row in rows)
        {
            var rawDuration = row.DurationSecondsValue ?? row.Duration ?? row.Runtime;
            var durationSeconds = NormalizeAudioDurationSeconds(rawDuration);
            var displayDuration = FormatAudioDuration(durationSeconds, rawDuration);

            combinedCreator ??= row.Artist;
            combinedGenre ??= row.Genre;

            var year = row.ReleaseYear ?? row.YearValue;
            if (!string.IsNullOrWhiteSpace(year))
            {
                allYears.Add(year);
            }

            var albumKey = row.Album ?? "Unknown Album";
            if (!albumMap.TryGetValue(albumKey, out var tracks))
            {
                tracks = [];
                albumMap[albumKey] = tracks;
            }
            if (!albumCovers.ContainsKey(albumKey))
            {
                albumCovers[albumKey] = row.Cover;
            }

            if (!albumYears.ContainsKey(albumKey) || string.IsNullOrWhiteSpace(albumYears[albumKey]))
            {
                albumYears[albumKey] = year;
            }

            if (!albumChildJson.ContainsKey(albumKey) || string.IsNullOrWhiteSpace(albumChildJson[albumKey]))
            {
                albumChildJson[albumKey] = row.ChildEntitiesJson;
            }

            tracks.Add(new CollectionGroupWorkDto
            {
                WorkId = row.WorkId,
                AssetId = row.AssetId,
                Title = row.Title ?? $"Track {row.WorkId.ToString("N")[..8]}",
                Year = year,
                Duration = displayDuration,
                DurationSeconds = durationSeconds,
                CoverUrl = row.Cover,
                TrackNumber = row.TrackNumber,
                DiscNumber = ParseNullableInt(row.DiscNumber),
                AppleMusicId = row.AppleMusicId,
                Status = "Provisional",
                IsOwned = true,
            });
        }

        var years = allYears.Distinct().OrderBy(y => y).ToList();
        string? yearRange = years.Count switch
        {
            0 => null,
            1 => years[0],
            _ => $"{years[0]}–{years[^1]}",
        };

        int totalItems = 0;
        var seasons = albumMap.Select((kvp, idx) =>
        {
            var albumKey = kvp.Key;
            var albumCover = albumCovers.TryGetValue(albumKey, out var c) ? c : null;
            var albumYear = albumYears.TryGetValue(albumKey, out var y) ? y : null;
            var childJson = albumChildJson.TryGetValue(albumKey, out var j) ? j : null;
            var merged = AlbumTrackManifestService.MergeUnownedMusicTracks(kvp.Value, childJson, albumCover);
            totalItems += merged.Count(t => t.IsOwned);
            return new CollectionGroupSeasonDto
            {
                SeasonNumber = idx,
                SeasonLabel = albumKey,
                CoverUrl = albumCover,
                Year = albumYear,
                AlbumCollectionId = null, // by-name lookup has no concrete collection id
                Episodes = merged,
            };
        }).ToList();

        // Resolve artist photo via the persons table. The panel is for artistName, so that
        // person is looked up first; the picked track credit is only a fallback.
        string? artistPhotoUrl = null;
        Guid? artistPersonId = null;
        try
        {
            var person = await FindArtistPersonAsync(personRepo, artistName, combinedCreator, ct);
            if (person is not null)
            {
                artistPersonId = person.Id;
                artistPhotoUrl = ApiImageUrls.BuildPersonHeadshotUrl(
                    person.Id,
                    person.LocalHeadshotPath,
                    person.HeadshotUrl);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            loggerFactory.CreateLogger("CollectionArtistDetail")
                .LogWarning(ex, "Could not look up the person for artist {ArtistName}", artistName);
        }

        var response = new CollectionGroupDetailDto
        {
            CollectionId = Guid.Empty,
            DisplayName = artistName,
            PrimaryMediaType = "Music",
            CoverUrl = null,
            Creator = combinedCreator,
            YearRange = yearRange,
            Genre = combinedGenre,
            TotalItems = totalItems,
            Seasons = seasons,
            Works = [],
            ArtistPhotoUrl = artistPhotoUrl,
            ArtistPersonId = artistPersonId,
        };

        return response;
    }

    /// <summary>
    /// The person an artist panel shows: the artist the panel is for, or, when nobody has that name,
    /// the credit picked from its tracks.
    /// </summary>
    internal static async Task<Person?> FindArtistPersonAsync(
        IPersonRepository personRepo,
        string artistName,
        string? pickedName,
        CancellationToken ct)
    {
        var person = await personRepo.FindByNameAsync(artistName, ct);
        if (person is null
            && !string.IsNullOrWhiteSpace(pickedName)
            && !string.Equals(pickedName, artistName, StringComparison.OrdinalIgnoreCase))
        {
            person = await personRepo.FindByNameAsync(pickedName, ct);
        }

        return person;
    }

    /// <summary>
    /// The credit a group's header names: an album's artist (album_artist, then artist) or, for any other
    /// group, its first author. Those credits are multi-valued, so they live only in canonical_value_arrays on
    /// the root Work, and within a key the first by ordinal wins. A group with no author falls back to its
    /// creators, which are multi-valued too (Wikidata can name several): all of them, in order, joined by ", ".
    /// </summary>
    internal static async Task<string?> ResolveGroupCreatorAsync(
        ICanonicalValueArrayRepository canonicalArrayRepo,
        Guid? rootWorkId,
        bool isMusic,
        CancellationToken ct)
    {
        if (rootWorkId is not { } workId)
        {
            return null;
        }

        string[] arrayKeys = isMusic ? ["album_artist", MetadataFieldConstants.Artist] : [MetadataFieldConstants.Author];
        foreach (var key in arrayKeys)
        {
            var credit = (await canonicalArrayRepo.GetValuesAsync(workId, key, ct))
                .OrderBy(entry => entry.Ordinal)
                .Select(entry => entry.Value)
                .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
            if (credit is not null)
            {
                return credit.Trim();
            }
        }

        if (isMusic)
        {
            return null;
        }

        var creators = (await canonicalArrayRepo.GetValuesAsync(workId, "creator", ct))
            .OrderBy(entry => entry.Ordinal)
            .Select(entry => entry.Value?.Trim())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return creators.Count == 0 ? null : string.Join(", ", creators);
    }
}
