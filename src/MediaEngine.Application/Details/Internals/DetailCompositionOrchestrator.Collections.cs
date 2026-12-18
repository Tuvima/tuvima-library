using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using MediaEngine.Application.Collections;
using MediaEngine.Application.Display;
using MediaEngine.Application.ReadModels;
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
using static MediaEngine.Application.Details.Internals.DetailViewModelBuilder;
using SeriesManifestItemDto = MediaEngine.Domain.Models.SeriesManifestItemDto;
using SeriesManifestViewDto = MediaEngine.Domain.Models.SeriesManifestViewDto;

namespace MediaEngine.Application.Details.Internals;

internal enum AlbumPart { Full, Main, MoreBy }

internal sealed record AlbumPageRequest(AlbumPart Part, IDisplayProjectionReadService Display, bool ScopedTracks = true);

internal sealed record CollectionPageSelection(
    IReadOnlyList<CollectionItemDto> Items,
    ContentGroupDto? AudioSeries = null,
    IReadOnlyList<CollectionSystemViewDetailWorkReadModel>? AudioRows = null,
    bool Forbidden = false,
    string? FriendlyName = null)
{
    public Guid[] MemberIds => AudioRows is null
        ? Items.Select(item => item.WorkId).Distinct().ToArray()
        : AudioRows.Select(row => row.WorkId).Distinct().ToArray();
}

internal sealed partial class DetailCompositionOrchestrator
{
    internal static (string? Text, string? Key, bool FromEpisode) SelectShowSynopsis(
        IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> episode,
        string? seasonNumber, string? episodeNumber)
    {
        var selected = FirstSelectedText(
            (MetadataFieldConstants.Description, GetValue(values, MetadataFieldConstants.Description)),
            (MetadataFieldConstants.ShowDescription, GetValue(values, MetadataFieldConstants.ShowDescription)));
        if (selected.Text is not null)
        {
            return (selected.Text, selected.SourceKey, false);
        }

        if (GetValue(episode, MetadataFieldConstants.ShowDescription) is { } showText
            && MatchesShowEpisode(values, episode, seasonNumber, episodeNumber))
        {
            return (showText, MetadataFieldConstants.ShowDescription, true);
        }

        selected = FirstSelectedText(("overview", GetValue(values, "overview")),
            (MetadataFieldConstants.ShortDescription, GetValue(values, MetadataFieldConstants.ShortDescription)));
        return (selected.Text, selected.SourceKey, false);
    }

    // The candidate is already an owned member. Reject contradictory series links
    // and playback coordinates before borrowing its series-level text.
    private static bool MatchesShowEpisode(IReadOnlyDictionary<string, string> show,
        IReadOnlyDictionary<string, string> episode, string? seasonNumber, string? episodeNumber)
    {
        foreach (var key in new[] { BridgeIdKeys.TvdbId, BridgeIdKeys.TmdbId })
        {
            if (GetValue(show, key) is not { } left || GetValue(episode, key) is not { } right)
            {
                continue;
            }

            if (left != right || !long.TryParse(left, out var id) || id <= 0)
            {
                return false;
            }
        }

        static bool Agrees(string? expected, string? actual) => expected is null || actual is null ||
            (int.TryParse(expected, out var number) && int.TryParse(actual, out var other) && number == other);

        return Agrees(seasonNumber, GetValue(episode, MetadataFieldConstants.SeasonNumber))
            && Agrees(episodeNumber, GetValue(episode, MetadataFieldConstants.EpisodeNumber));
    }

    internal static DescriptionAttributionViewModel? ShowAttribution(
        Guid? provider, string text, IReadOnlyDictionary<string, string> values)
    {
        if (provider == WellKnownProviders.UserManual)
        {
            return BuildLocalDescriptionAttribution();
        }

        if (provider == WellKnownProviders.Wikipedia)
        {
            return BuildWikipediaDescriptionAttribution(text, GetValue(values, "wikipedia_url"));
        }

        if (provider == WellKnownProviders.Wikidata)
        {
            // Reconciliation supplies both Wikidata facts and Wikipedia article extracts.
            if (text == GetValue(values, MetadataFieldConstants.Description)
                && BuildWikipediaDescriptionAttribution(text, GetValue(values, "wikipedia_url")) is { } article)
            {
                return article;
            }

            return new() { SourceName = "Wikidata", SourceUrl = OutsideLinks.Wikidata(GetValue(values, BridgeIdKeys.WikidataQid)) };
        }

        if (provider == WellKnownProviders.Tmdb)
        {
            return new()
            {
                SourceName = "TMDB",
                SourceTitle = "Series synopsis",
                SourceUrl = OutsideLinks.Tmdb(GetValue(values, BridgeIdKeys.TmdbId), "TV")
            };
        }

        if (provider == WellKnownProviders.Tvdb)
        {
            return new()
            {
                SourceName = "TheTVDB",
                SourceTitle = "Series synopsis",
                SourceUrl = OutsideLinks.TvdbSeries(GetValue(values, BridgeIdKeys.TvdbId)) ?? "https://thetvdb.com/",
                LicenseName = "TheTVDB terms",
                LicenseUrl = "https://thetvdb.com/tos"
            };
        }

        return null;
    }

    /// <summary>
    /// Adds each owned TV episode's description, still and air date. One batched read covers the whole show
    /// (not about nine statements per episode); the value maps are returned so the playback episode can reuse its own.
    /// </summary>
    private async Task<(IReadOnlyList<CollectionWorkSummary> Episodes, Dictionary<Guid, Dictionary<string, string>> ValueMaps)> EnrichTvEpisodesAsync(
        IReadOnlyList<CollectionWorkSummary> works,
        IReadOnlyDictionary<Guid, SequenceRow> actualStills,
        CancellationToken ct)
    {
        var episodeIds = works.Select(work => Guid.Parse(work.Id)).ToList();
        var episodeValueMaps = await LoadWorkAndAssetCanonicalMapsAsync(episodeIds, ct);
        var episodeOverrides = await LoadWorkDisplayOverridesBatchAsync(episodeIds, ct);
        var episodes = new List<CollectionWorkSummary>();
        foreach (var episode in works)
        {
            var episodeId = Guid.Parse(episode.Id);
            var episodeValues = episodeValueMaps[episodeId];
            var overrides = episodeOverrides[episodeId];
            episodes.Add(episode with
            {
                Description = FirstText(ResolveDisplayOverride(overrides, "description"),
                    GetValue(episodeValues, MetadataFieldConstants.EpisodeDescription)),
                // A frame Library made itself has no provider address and no canonical still value, so the stored still stands in for it:
                // the episode card draws BackgroundUrl, and without this a generated frame reads as "Artwork unavailable" (issue 999).
                BackgroundUrl = GetValue(episodeValues, "episode_still_url") is { Length: > 0 } providerStill
                    ? providerStill
                    : actualStills.GetValueOrDefault(episodeId)?.EpisodeStillAssetId is Guid storedStill ? $"/stream/artwork/{storedStill:D}" : null,
                EpisodeStillUrl = actualStills.GetValueOrDefault(episodeId)?.EpisodeStillAssetId is Guid stillId ? $"/stream/artwork/{stillId:D}" : null,
                EpisodeStillWidthPx = actualStills.GetValueOrDefault(episodeId)?.EpisodeStillWidthPx,
                EpisodeStillHeightPx = actualStills.GetValueOrDefault(episodeId)?.EpisodeStillHeightPx,
                StandInRetryAfter = actualStills.GetValueOrDefault(episodeId)?.EpisodeStillAssetId is null
                    ? GetValue(episodeValues, MetadataFieldConstants.EpisodeStillStandIn)
                    : null,
                Year = FirstText(GetValue(episodeValues, "air_date"), GetValue(episodeValues, "release_date")),
            });
        }

        return (episodes, episodeValueMaps);
    }

    // Resolve rules once for this profile. Both the access projection and composition use the same membership.
    internal async Task<CollectionPageSelection> PrepareCollectionAsync(Guid collectionId, Guid? profileId, CancellationToken ct)
    {
        if (_collectionCatalog is not null)
        {
            var profile = profileId.HasValue && _profiles is not null
                ? await _profiles.GetByIdAsync(profileId.Value, ct)
                : null;
            var result = await _collectionCatalog.GetItemsAsync(collectionId, profile, int.MaxValue, ct);
            if (result.Found)
            {
                var label = result.Forbidden ? null : await _collectionCatalog.GetDisplayNameOverrideAsync(collectionId, profile, ct);
                return new(result.Items, Forbidden: result.Forbidden, FriendlyName: label);
            }
        }

        // A virtual audiobook series has no collection row. Its id is derived from the browse group.
        var group = await LoadAudiobookSeriesSystemViewGroupAsync(collectionId, ct);
        if (group is null || _collectionBrowse is null)
        {
            return new([]);
        }

        var rows = await _collectionBrowse.GetSystemViewDetailWorksAsync(
            "series", group.DisplayName, "Audiobooks", group.Creator, ct, rootWorkId: group.RootWorkId);
        return new([], group, rows);
    }

    private async Task<DetailPageViewModel?> BuildCollectionAsync(
        Guid collectionId,
        DetailEntityType entityType,
        DetailPresentationContext context,
        DetailActionAuthorizationContext actionAuthorization,
        IReadOnlySet<Guid> favoriteWorkIds,
        CancellationToken ct,
        Guid? currentWorkId = null,
        Guid? profileId = null,
        string? selectedContainerId = null,
        IReadOnlyList<DisplayWorkRow>? authorizedWorks = null,
        SequenceWindowRequest? sequenceWindow = null,
        AlbumPageRequest? album = null,
        CollectionPageSelection? collection = null)
    {
        // Windowing is opt-in (the caller sends sequenceLimit); a request without sequence parameters gets the whole
        // list exactly as before, so older clients keep working.
        sequenceWindow ??= SequenceWindowRequest.All();
        currentWorkId ??= sequenceWindow.CurrentWorkId;
        var placementOnly = sequenceWindow.PlacementOnly;
        using var conn = _db.CreateConnection();
        var rawRow = await DetailCollectionReadRepository.FindCollectionRowAsync(conn, collectionId, ct);

        var hasCollectionRow = rawRow is not null;
        // The album projection has already merged split roots and applied the current viewer's access.
        // Reuse that membership only for a virtual album, never for a structural collection or a broad reference read.
        var scopedTracks = !hasCollectionRow && album is { ScopedTracks: true } ? authorizedWorks : null;
        if (scopedTracks is not null)
        {
            var roots = scopedTracks.Select(track => track.RootWorkId).ToHashSet();
            if (!roots.Contains(collectionId))
            {
                return null;
            }

            if (album?.Part == AlbumPart.MoreBy)
            {
                // Most albums carry their own artist. Only fall back to assembling tracks when their
                // per-file credits are needed to reproduce the primary artist chosen by the main page.
                var artistValues = await LoadCanonicalMapAsync(collectionId, ct);
                var artistCredits = await BuildCollectionTextCreditsAsync(collectionId, entityType, artistValues, ct, artistOnly: true);
                if (artistCredits.Count == 0)
                {
                    var trackIds = scopedTracks.Select(track => track.WorkId).Distinct().ToList();
                    var creditedWorks = await LoadMusicAlbumSystemViewWorksAsync(trackIds, ct);
                    artistCredits = await BuildCollectionCreditsAsync(collectionId, collectionId,
                        MergeMusicAlbumManifestTracks(creditedWorks, artistValues, null), entityType, artistValues, ct);
                }
                return new DetailPageViewModel
                {
                    Id = collectionId.ToString("D"),
                    EntityType = entityType,
                    MusicAlbumCompanion = await BuildMusicAlbumCompanionAsync(
                        collectionId, roots, artistCredits, album, scopedTracks, ct),
                };
            }
        }
        var selection = !hasCollectionRow && entityType == DetailEntityType.MusicAlbum && _collectionBrowse is not null
            ? await _collectionBrowse.SelectMusicAlbumAsync(collectionId,
                scopedTracks is null ? authorizedWorks?.Select(work => work.WorkId).ToHashSet() : null, ct, scopedTracks)
            : null;
        var musicAlbumGroup = selection?.Group;
        if (entityType == DetailEntityType.Collection)
        {
            collection ??= await PrepareCollectionAsync(collectionId, profileId, ct);
            if (collection.Forbidden)
            {
                return null;
            }
        }
        var audiobookSeriesGroup = hasCollectionRow ? null : collection?.AudioSeries;
        var row = hasCollectionRow
            ? new CollectionDetailRow(
                Guid.Parse(StringValue(rawRow!.Id) ?? collectionId.ToString("D")),
                StringValue(rawRow.DisplayName),
                StringValue(rawRow.CollectionType),
                StringValue(rawRow.WikidataQid),
                StringValue(rawRow.Description),
                StringValue(rawRow.Tagline),
                StringValue(rawRow.CoverUrl),
                StringValue(rawRow.BackgroundUrl),
                StringValue(rawRow.BannerUrl),
                StringValue(rawRow.LogoUrl),
                StringValue(rawRow.HeroBrandLabel),
                StringValue(rawRow.HeroBrandImageUrl))
            : entityType == DetailEntityType.TvShow
                ? await LoadTvShowRootDetailRowAsync(collectionId, ct)
                : musicAlbumGroup is not null
                    ? new CollectionDetailRow(
                        collectionId,
                        musicAlbumGroup.DisplayName,
                        null,
                        musicAlbumGroup.WikidataQid,
                        musicAlbumGroup.Description,
                        musicAlbumGroup.Tagline,
                        musicAlbumGroup.CoverUrl,
                        null,
                        null,
                        null,
                        null,
                        null)
                    : audiobookSeriesGroup is not null
                        ? new CollectionDetailRow(
                            collectionId,
                            audiobookSeriesGroup.DisplayName,
                            null,
                            audiobookSeriesGroup.WikidataQid,
                            audiobookSeriesGroup.Description,
                            audiobookSeriesGroup.Tagline,
                            audiobookSeriesGroup.CoverUrl,
                            null,
                            null,
                            null,
                            null,
                            null)
                    : null;

        if (row is null)
        {
            return null;
        }

        var collectionValues = hasCollectionRow
            ? await LoadCanonicalMapAsync(collectionId, ct)
            : BuildSystemViewCanonicalMap(audiobookSeriesGroup);
        var rootWorkId = hasCollectionRow
            ? await LoadCollectionRootWorkIdAsync(
                collectionId,
                requireRootWithChildren: entityType is DetailEntityType.TvShow or DetailEntityType.MusicAlbum or DetailEntityType.MovieSeries or DetailEntityType.BookSeries or DetailEntityType.ComicSeries,
                ct)
            : entityType is DetailEntityType.TvShow or DetailEntityType.MusicAlbum
                ? collectionId
                : audiobookSeriesGroup?.RootWorkId;
        IReadOnlyList<CollectionItemDto> resolvedCollectionItems = collection?.Items ?? [];

        var ownedWorks = selection is not null
            ? await LoadMusicAlbumSystemViewWorksAsync(selection.TrackIds, ct)
            : audiobookSeriesGroup is not null
                ? MapAudiobookSeriesWorks(audiobookSeriesGroup, collection!.AudioRows!)
                : await LoadCollectionWorksAsync(
                    collectionId,
                    rootWorkId,
                    ct,
                    resolvedCollectionItems.Select(item => item.WorkId).Distinct().ToList(),
                    profileId,
                    authorizedWorks?.Select(work => work.AssetId).Distinct().ToList());
        if (entityType == DetailEntityType.Collection && resolvedCollectionItems.Count > 0)
        {
            ownedWorks = NormalizeStandardCollectionWorks(ownedWorks, resolvedCollectionItems);
        }
        IReadOnlySet<Guid>? authorizedDisplayWorkIds = null;
        if (selection is null && authorizedWorks is not null && _collectionCatalog is not null)
        {
            authorizedDisplayWorkIds = (await _collectionCatalog.GetDisplayWorkIdsAsync(
                    authorizedWorks.Select(work => work.WorkId),
                    ct).ConfigureAwait(false))
                .ToHashSet();
        }
        ownedWorks = FilterAuthorizedCollectionWorks(
            ownedWorks,
            authorizedWorks,
            authorizedDisplayWorkIds);
        // Listen links to a structural audiobook shelf. The unscoped collection
        // and curated lists still resolve all of their authorized members.
        var shelfFormat = entityType switch
        {
            DetailEntityType.Collection when context == DetailPresentationContext.Listen
                && row.CollectionType is "Series" or "ContentGroup" => "Audiobooks",
            DetailEntityType.BookSeries when ownedWorks.Any(work => work.MediaType == "Books") => "Books",
            DetailEntityType.ComicSeries when ownedWorks.Any(work => work.MediaType == "Comics") => "Comics",
            DetailEntityType.MovieSeries when ownedWorks.Any(work => work.MediaType == "Movies") => "Movies",
            _ => null,
        };
        if (shelfFormat is not null)
        {
            ownedWorks = ownedWorks.Where(work => work.MediaType == shelfFormat).ToList();
            if (ownedWorks.Count == 0)
            {
                return null;
            }
        }

        if (authorizedWorks is not null && ownedWorks.Count == 0)
        {
            return null;
        }
        if (!hasCollectionRow
            && (entityType is DetailEntityType.TvShow or DetailEntityType.MusicAlbum
                || audiobookSeriesGroup is not null)
            && ownedWorks.Count == 0)
        {
            return null;
        }
        var rootValues = rootWorkId.HasValue
            ? await LoadCanonicalMapAsync(rootWorkId.Value, ct)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var displayOverrides = rootWorkId.HasValue
            ? await LoadWorkDisplayOverridesAsync(rootWorkId.Value, ct)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (hasCollectionRow)
        {
            using var overridesConnection = _db.CreateConnection();
            var collectionOverrides = ParseDisplayOverrides(await DetailCollectionReadRepository.FindCollectionDisplayOverridesAsync(overridesConnection, collectionId, ct));
            foreach (var (key, value) in collectionOverrides)
            {
                displayOverrides[key] = value;
            }
        }
        var values = MergeCanonicalMaps(collectionValues, rootValues);
        foreach (var (key, value) in displayOverrides.Where(pair => DetailDisplayOverrideCatalog.IsAllowed(pair.Key)))
        {
            values[key] = value;
        }
        var displayDescription = ResolveDisplayOverride(displayOverrides, "description");
        var works = entityType == DetailEntityType.MusicAlbum
            ? MergeMusicAlbumManifestTracks(ownedWorks, values, row.CoverUrl)
            : ownedWorks;

        // Recheck the source album and resolve the artist from its own credits on every shelf request.
        // No artist id is accepted from the browser. Skip the hero, sequence, player and file add-ons.
        if (album?.Part == AlbumPart.MoreBy)
        {
            var credits = await BuildCollectionCreditsAsync(collectionId, rootWorkId, works, entityType, values, ct);
            return new DetailPageViewModel
            {
                Id = collectionId.ToString("D"),
                EntityType = entityType,
                MusicAlbumCompanion = await BuildMusicAlbumCompanionAsync(
                    rootWorkId ?? collectionId, selection?.RootIds, credits, album, authorizedWorks, ct),
            };
        }

        Dictionary<Guid, Dictionary<string, string>>? episodeValueMaps = null;
        var enrichedEpisodeIds = new HashSet<Guid>();
        if (entityType == DetailEntityType.TvShow)
        {
            works = DeduplicateTvEpisodeSummaries(works.Where(work => work.IsOwned).ToList());
            // Every episode needs its air date (first and last air year, ordering). Its description and still are
            // read further down, only for the episodes this response carries: the one the hero plays now, and the
            // window of episodes the page lists.
            works = await ApplyTvEpisodeAirDatesAsync(works, ct);
            var heroEpisode = SelectActiveTvEpisode(works) ?? SelectFirstOwnedTvEpisode(works);
            if (heroEpisode is not null && Guid.TryParse(heroEpisode.Id, out var heroEpisodeId))
            {
                (works, episodeValueMaps) = await EnrichTvEpisodeSubsetAsync(works, [heroEpisodeId], enrichedEpisodeIds, ct);
            }
        }

        var tvInProgressEpisode = entityType == DetailEntityType.TvShow
            ? SelectActiveTvEpisode(works)
            : null;
        var tvPlaybackEpisode = tvInProgressEpisode ?? (entityType == DetailEntityType.TvShow
            ? SelectFirstOwnedTvEpisode(works)
            : null);
        var tvPlaybackEpisodeId = tvPlaybackEpisode is not null && Guid.TryParse(tvPlaybackEpisode.Id, out var parsedEpisodeId)
            ? parsedEpisodeId
            : (Guid?)null;
        // The playback episode is one of the episodes already read above; only read it again if it was not.
        var tvPlaybackValues = tvPlaybackEpisodeId.HasValue
            ? episodeValueMaps?.GetValueOrDefault(tvPlaybackEpisodeId.Value)
                ?? await LoadWorkAndAssetCanonicalMapAsync(tvPlaybackEpisodeId.Value, ct)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var relatedArt = works
            .SelectMany(w => new[] { w.BackgroundUrl, w.ArtworkUrl })
            .Where(url => !string.IsNullOrWhiteSpace(url))
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToList();
        var synopsis = entityType == DetailEntityType.TvShow && displayDescription is null
            ? SelectShowSynopsis(values, tvPlaybackValues, tvPlaybackEpisode?.Season, tvPlaybackEpisode?.Episode)
            : default;
        Guid? episodeProvider = null;
        if (synopsis.FromEpisode && synopsis.Text is { } episodeText)
        {
            if (rootWorkId.HasValue && tvPlaybackEpisodeId.HasValue)
            {
                episodeProvider = DetailWorkReadRepository.FindEpisodeSynopsisProvider(
                    conn, rootWorkId.Value, tvPlaybackEpisodeId.Value, episodeText, ct);
            }

            if (!episodeProvider.HasValue)
            {
                synopsis = SelectShowSynopsis(values, new Dictionary<string, string>(), null, null);
            }
        }
        var longDescription = displayDescription ?? (entityType == DetailEntityType.TvShow
            ? synopsis.Text
            : FirstText(GetValue(values, MetadataFieldConstants.Description),
                GetValue(values, "overview"), GetValue(values, "plot_summary"), row.Description));
        DescriptionAttributionViewModel? attribution = null;
        if (displayDescription is not null)
        {
            attribution = BuildLocalDescriptionAttribution();
        }
        else if (entityType != DetailEntityType.TvShow)
        {
            attribution = BuildWikipediaDescriptionAttribution(longDescription, GetValue(values, "wikipedia_url"));
        }
        else if (synopsis is { Text: { } synopsisText, Key: { } sourceKey })
        {
            var owner = collectionValues.ContainsKey(sourceKey) ? collectionId : rootWorkId;
            var provider = episodeProvider;
            if (!synopsis.FromEpisode && owner.HasValue)
            {
                provider = DetailWorkReadRepository.FindDescriptionProvider(conn, owner.Value, sourceKey, synopsisText, ct);
            }

            attribution = ShowAttribution(provider, synopsisText, synopsis.FromEpisode ? rootValues : values);
        }
        var heroSummary = entityType == DetailEntityType.TvShow ? longDescription : BuildHeroSummary(values);
        // Episode artwork must never stand in for show artwork. An unenriched TV show
        // deliberately falls back to its own cover (or the generated placeholder).
        var allowChildArtworkFallback = entityType != DetailEntityType.TvShow;
        var fallbackBackdrop = allowChildArtworkFallback
            ? works.Select(w => w.BackgroundUrl).FirstOrDefault(url => !string.IsNullOrWhiteSpace(url))
            : null;
        var fallbackCover = allowChildArtworkFallback
            ? works.Select(w => w.ArtworkUrl).FirstOrDefault(url => !string.IsNullOrWhiteSpace(url))
            : null;
        // The pictures the person chose for the Series itself are linked to its collection (universal editor v8 D5) and win over the root work's.
        var ownPictures = hasCollectionRow && IsStructuralContainer(entityType)
            ? await LoadChosenCollectionPicturesAsync(collectionId, ct)
            : null;
        var collectionBackdrop = IsStructuralContainer(entityType)
            ? ownPictures?.Background
            : StringHelpers.FirstNonBlankOr(string.Empty,
                tvInProgressEpisode?.BackgroundUrl,
                row.BackgroundUrl,
                GetValue(values, "background_url"),
                GetValue(values, "background"),
                GetValue(values, "hero_url"),
                GetValue(values, "hero"),
                fallbackBackdrop);
        var collectionBanner = StringHelpers.FirstNonBlankOr(string.Empty,
            row.BannerUrl,
            GetValue(values, "banner_url"),
            GetValue(values, "banner"));
        var shelfCoverId = IsStructuralContainer(entityType) && rootWorkId.HasValue
            ? await DetailCollectionReadRepository.FindShelfCoverAssetIdAsync(conn, rootWorkId, ct)
            : null;
        var collectionCover = IsStructuralContainer(entityType)
            ? ownPictures?.Cover ?? (shelfCoverId.HasValue ? $"/stream/artwork/{shelfCoverId.Value:D}" : rootWorkId.HasValue ? null : row.CoverUrl)
            : StringHelpers.FirstNonBlankOr(string.Empty,
                row.CoverUrl,
                GetValue(values, "cover_url"),
                GetValue(values, "cover"),
                GetValue(values, "poster_url"),
                GetValue(values, "poster"),
                fallbackCover);
        // A provider's web link never reaches the browser: serve the Engine's managed copy, or its cover route.
        // This is the show's own cover, so it runs before an in-progress episode's still takes its place.
        if (DisplayArtworkUrlResolver.IsExternalProviderUrl(collectionCover))
        {
            collectionCover = await _reader.LoadManagedWorkCoverUrlAsync(rootWorkId ?? collectionId, entityType, collectionCover, ct);
        }

        if (tvInProgressEpisode is not null)
        {
            collectionBackdrop = tvInProgressEpisode.BackgroundUrl;
            collectionBanner = null;
            collectionCover = tvInProgressEpisode.BackgroundUrl;
        }
        // A folder of Other videos has no portrait cover of its own: its picture is a frame taken from a video, which fills the page's
        // background like a film's backdrop instead of sitting as a small picture inside a cover (item 17 and D18). With no frame the
        // folder's own picture stays as it was.
        var isVideoFolder = entityType == DetailEntityType.TvShow && VideoFolderWording.IsVideoFolderMediaType(works.FirstOrDefault()?.MediaType);
        if (isVideoFolder && tvInProgressEpisode is null
            && string.IsNullOrWhiteSpace(collectionBackdrop) && string.IsNullOrWhiteSpace(collectionBanner)
            && !string.IsNullOrWhiteSpace(collectionCover))
        {
            collectionBackdrop = collectionCover;
        }

        var collectionLogo = StringHelpers.FirstNonBlankOr(string.Empty, ownPictures?.Logo, row.LogoUrl, GetValue(values, "logo_url"), GetValue(values, "logo"));
        IReadOnlyList<CreditGroupViewModel> contributorGroups = IsStructuralContainer(entityType) || placementOnly
            ? []
            : await BuildCollectionCreditsAsync(collectionId, rootWorkId, works, entityType, values, ct);
        // Episode evidence augments the Credits tab without replacing the show's principal roster.
        var fullContributorGroups = contributorGroups;
        if (entityType == DetailEntityType.TvShow && !placementOnly)
        {
            contributorGroups = await ApplyShowPeopleAsync(contributorGroups, displayOverrides, ct);
            var owned = works.Where(x => x.IsOwned).Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var episodeCredits = await BuildTvCreditsAsync(rootWorkId ?? collectionId, ct, owned);
            fullContributorGroups = contributorGroups.Concat(episodeCredits).GroupBy(g => g.GroupType)
                .Select(group => new CreditGroupViewModel
                {
                    GroupType = group.Key,
                    Title = group.First().Title,
                    Credits = group.SelectMany(g => g.Credits)
                        .GroupBy(p => (p.EntityId, p.DisplayName, p.PrimaryRole, p.CharacterName))
                        .Select(p => p.OrderByDescending(x => x.Seasons.Count).First())
                        .Take(group.Key == CreditGroupType.Cast ? 20 : int.MaxValue).ToList()
                }).ToList();
        }

        var musicAlbumCompanion = entityType == DetailEntityType.MusicAlbum
            ? await BuildMusicAlbumCompanionAsync(
                rootWorkId ?? collectionId,
                selection?.RootIds,
                contributorGroups,
                album,
                authorizedWorks,
                ct)
            : null;
        var heroProgress = BuildCollectionHeroProgress(entityType, works);
        var manifest = await ResolveCollectionSequenceManifestAsync(
            collectionId,
            works,
            selectedContainerId,
            ct);
        // Albums already have their track order and missing tracks. Only series and shows need
        // the sequence rail. Keep the authoritative total for other media groups.
        var usesSequence = UsesCollectionSequence(entityType);
        var displayWorks = usesSequence && manifest?.Items.Count > 0
            ? MergeCollectionManifestPlaceholders(entityType, works, manifest)
            : works;
        if (entityType == DetailEntityType.Collection && row.CollectionType is "Series" or "ContentGroup")
        {
            // Keep the formats independent, including when book and audio share an ordinal.
            // Curated collections retain the order saved by the editor.
            displayWorks = displayWorks.GroupBy(work => work.MediaType, StringComparer.OrdinalIgnoreCase)
                .SelectMany(group => SeriesOrdering.Order(group.OrderBy(work => work.Id, StringComparer.Ordinal), WorkSeriesOrderOf))
                .ToList();
        }
        var expectedTotal = AuthoritativeManifestTotal(manifest);
        var artwork = BuildArtwork(
            entityType,
            collectionBackdrop,
            collectionBanner,
            collectionCover,
            collectionCover,
            null,
            values,
            allowChildArtworkFallback ? relatedArt : [],
            0,
            null,
            collectionLogo, HideLogo(collectionId, rootWorkId));
        var collectionTitle = (entityType == DetailEntityType.Collection ? collection?.FriendlyName : null) ?? ResolveDisplayOverride(displayOverrides, "title") ?? ResolveCollectionTitle(entityType, row.DisplayName, rootValues, values);
        var sequenceCollectionId = manifest?.CollectionId ?? collectionId;
        var seasonArtwork = entityType == DetailEntityType.TvShow
            ? await LoadTvSeasonArtworkAsync(rootWorkId ?? collectionId, ct)
            : null;
        var sameFileLinks = entityType == DetailEntityType.TvShow
            ? await LoadSameFileLinksAsync(
                displayWorks
                    .Where(work => work.IsOwned && Guid.TryParse(work.Id, out _))
                    .Select(work => new SameFileCandidate(Guid.Parse(work.Id), TryParseInt(work.Episode)?.ToString(CultureInfo.InvariantCulture) ?? work.Episode, work.Title))
                    .ToList(),
                ct)
            : null;
        SequencePlacementViewModel? BuildPlacement(IReadOnlyList<CollectionWorkSummary> placementWorks) => BuildCollectionSequencePlacement(
            sequenceCollectionId,
            entityType,
            entityType == DetailEntityType.TvShow ? collectionTitle : StringHelpers.FirstNonBlankOr(collectionTitle, manifest?.SeriesLabel, collectionTitle)!,
            StringHelpers.FirstNonBlank(manifest?.SeriesQid, row.WikidataQid),
            entityType == DetailEntityType.TvShow ? heroSummary : longDescription,
            placementWorks,
            expectedTotal,
            manifest?.AuthoritativeTotalsByContainer,
            seasonArtwork,
            currentWorkId ?? tvPlaybackEpisodeId,
            entityType == DetailEntityType.TvShow ? rootWorkId ?? collectionId : null,
            sameFileLinks,
            sequenceWindow);
        var sequencePlacement = usesSequence ? BuildPlacement(displayWorks) : null;
        var titleLinks = TitleLinkReader.Read(values, entityType, MetadataLanguage);
        if (entityType == DetailEntityType.TvShow && sequencePlacement is not null)
        {
            // The first pass only decided which episodes this response carries. Read their descriptions and stills
            // now (a window, not the whole show) and build the placement again with them.
            var carriedEpisodeIds = sequencePlacement.EmittedItems()
                .Append(sequencePlacement.CurrentItem)
                .Where(item => item.IsOwned && Guid.TryParse(item.Id, out _))
                .Select(item => Guid.Parse(item.Id))
                .ToList();
            var (carriedWorks, _) = await EnrichTvEpisodeSubsetAsync(displayWorks, carriedEpisodeIds, enrichedEpisodeIds, ct);
            sequencePlacement = BuildPlacement(carriedWorks);
            if (sequencePlacement is not null && !placementOnly)
            {
                await LoadSeasonLinksAsync(sequencePlacement, ownedWorks, ct);
            }
            if (sequencePlacement is not null
                && sequencePlacement.EmittedItems().Any(item => item.PictureIsStandIn))
            {
                sequencePlacement.StandInBackdropUrl = await LoadShowStandInBackdropUrlAsync(rootWorkId ?? collectionId, ct);
            }
        }
        if (placementOnly)
        {
            return new DetailPageViewModel
            {
                Id = collectionId.ToString("D"),
                EntityType = entityType,
                PresentationContext = context,
                Title = collectionTitle,
                SequencePlacement = sequencePlacement,
            };
        }
        var mediaGroups = entityType == DetailEntityType.TvShow
            ? []
            : BuildCollectionMediaGroups(entityType, displayWorks, favoriteWorkIds, expectedTotal);
        var collectionInfo = hasCollectionRow && entityType == DetailEntityType.Collection
            ? await LoadCollectionInfoAsync(collectionId, row.CollectionType, profileId, ct)
            : null;
        var isAutomaticCollection = hasCollectionRow && entityType == DetailEntityType.Collection
            && !CollectionAccessPolicy.IsManagedCollectionType(row.CollectionType ?? string.Empty);
        var canEdit = (hasCollectionRow && entityType is DetailEntityType.Collection or DetailEntityType.BookSeries or DetailEntityType.ComicSeries or DetailEntityType.MovieSeries)
                      || ((IsCanonicalContainerEntity(entityType) || audiobookSeriesGroup is not null) && rootWorkId.HasValue);

        // Only TV shows carry the line under the title; series, albums and collections keep none (D20).
        var secondaryTitle = entityType == DetailEntityType.TvShow
            ? ResolveSecondaryTitleText(
                entityType,
                values,
                StringHelpers.FirstNonBlank(ResolveDisplayOverride(displayOverrides, "tagline"), GetValue(values, MetadataFieldConstants.Tagline)),
                null,
                longDescription)
            : null;

        return new DetailPageViewModel
        {
            Id = collectionId.ToString("D"),
            EntityType = entityType,
            PresentationContext = context,
            EditorTarget = canEdit
                ? isAutomaticCollection
                    ? new DetailEditorTarget { EntityId = collectionId.ToString("D"), EntityKind = "StructuralCollection", ContainerMode = "Collection", InitialTab = "details" }
                    : audiobookSeriesGroup is not null && rootWorkId.HasValue
                    ? BuildCanonicalSystemViewEditorTarget(rootWorkId.Value)
                    : BuildCollectionEditorTarget(collectionId, entityType, rootWorkId)
                : null,
            Title = collectionTitle,
            Subtitle = entityType == DetailEntityType.TvShow ? ResolveTvContext(works) switch
            {
                { Reason: TvEpisodeSelectionReason.AllOwnedCompleted } => isVideoFolder ? "All owned videos watched" : "All owned episodes watched",
                { Reason: TvEpisodeSelectionReason.RemainingOwned } => isVideoFolder ? "Earlier owned videos remain unwatched" : "Earlier owned episodes remain unwatched",
                { HasGap: true } => isVideoFolder ? "Next available video - intervening videos are not in the library" : "Next available episode - intervening episodes are not in the library",
                _ => BuildCollectionSubtitle(entityType, displayWorks, values),
            } : BuildCollectionSubtitle(entityType, displayWorks, values),
            Tagline = entityType == DetailEntityType.TvShow
                ? tvInProgressEpisode?.Description ?? heroSummary
                : heroSummary,
            SecondaryTitleText = secondaryTitle?.Text,
            SecondaryTitleTextKind = secondaryTitle?.Kind,
            SecondaryTitleTextHasMore = secondaryTitle?.HasMore ?? false,
            UsesEpisodeArtwork = tvInProgressEpisode is not null,
            Description = longDescription,
            DescriptionAttribution = attribution,
            TitleLinks = titleLinks,
            SourceLinks = await WithArtworkCreditAsync(
                entityType is DetailEntityType.TvShow or DetailEntityType.MusicAlbum ? rootWorkId : null,
                BuildExternalSourceLinks(row.WikidataQid, GetValue(values, "wikipedia_url"), values), ct),
            Facts = BuildCollectionFacts(entityType, displayWorks, values, contributorGroups, row.WikidataQid),
            Artwork = artwork,
            HeroBrand = BuildHeroBrand(
                entityType,
                StringHelpers.FirstNonBlankOr(string.Empty, row.HeroBrandLabel, GetValue(values, "network"), GetValue(values, "studio"), GetValue(values, "broadcaster")),
                StringHelpers.FirstNonBlankOr(string.Empty, row.HeroBrandImageUrl, GetValue(values, "network_logo_url"), GetValue(values, "network_logo"), GetValue(values, "studio_logo_url"), GetValue(values, "broadcaster_logo_url"))),
            Progress = heroProgress,
            Metadata = WithListOwnedPill(BuildCollectionMetadata(entityType, displayWorks, values, tvPlaybackEpisode, tvPlaybackValues), collectionInfo),
            CollectionInfo = collectionInfo,
            IsAudiobookShelf = audiobookSeriesGroup is not null || shelfFormat == "Audiobooks",
            PrimaryActions = BuildCollectionActions(entityType, heroProgress, displayWorks),
            SecondaryActions = BuildSecondaryActions(rootWorkId ?? collectionId, entityType, favoriteWorkIds.Contains(rootWorkId ?? collectionId)),
            OverflowActions = BuildOverflowActions(collectionId, entityType, actionAuthorization,
                isVideoFolder: VideoFolderWording.IsVideoFolderMediaType(displayWorks.FirstOrDefault()?.MediaType)),
            SequencePlacement = sequencePlacement,
            ContributorGroups = contributorGroups,
            FullContributorGroups = fullContributorGroups,
            PreviewContributors = BuildPreviewContributors(entityType, contributorGroups),
            Tabs = BuildTabs(entityType, context),
            MediaGroups = mediaGroups,
            PrimaryModule = BuildPrimaryModule(entityType, sequencePlacement, mediaGroups),
            MusicAlbumCompanion = musicAlbumCompanion,
            LibraryStatus = LibraryStatus.Owned,
        };
    }

    private static IReadOnlyList<CollectionWorkSummary> FilterAuthorizedCollectionWorks(
        IReadOnlyList<CollectionWorkSummary> works,
        IReadOnlyList<DisplayWorkRow>? authorizedWorks,
        IReadOnlySet<Guid>? authorizedDisplayWorkIds = null)
    {
        if (authorizedWorks is null)
        {
            return works;
        }

        var visibleByWork = authorizedWorks
            .GroupBy(work => work.WorkId)
            .ToDictionary(group => group.Key, group => group.First());
        return works
            .Select(work =>
            {
                if (!Guid.TryParse(work.Id, out var workId))
                {
                    return null;
                }

                if (visibleByWork.TryGetValue(workId, out var visible))
                {
                    return work with
                    {
                        AssetId = visible.AssetId.ToString("D"),
                        ArtworkUrl = FirstText(visible.CoverUrl, visible.SquareUrl),
                        BackgroundUrl = FirstText(visible.BackgroundUrl, visible.BannerUrl),
                        HasAsset = true,
                        IsCatalogOnly = false,
                        Ownership = "Owned",
                    };
                }

                // Collection presentation collapses episode, issue, and track
                // identities to their show, series, or album root. Accept that
                // root only when it was derived from the caller's authorized
                // work set; the rule/detail authorization has already proven an
                // accessible underlying asset.
                return authorizedDisplayWorkIds?.Contains(workId) == true
                    ? work with
                    {
                        HasAsset = true,
                        IsCatalogOnly = false,
                        Ownership = "Owned",
                    }
                    : null;
            })
            .Where(work => work is not null)
            .Cast<CollectionWorkSummary>()
            .ToList();
    }

    private async Task<SeriesManifestViewDto?> ResolveCollectionSequenceManifestAsync(
        Guid collectionId,
        IReadOnlyList<CollectionWorkSummary> works,
        string? selectedContainerId,
        CancellationToken ct)
    {
        var direct = await _seriesManifests.GetViewByCollectionIdAsync(collectionId, ct);
        var normalizedSelection = NormalizeSequenceContainerId(selectedContainerId);
        if (direct is not null
            && (string.IsNullOrWhiteSpace(normalizedSelection)
                || SequenceContainerIdEquals(normalizedSelection, direct.SeriesQid)
                || SequenceContainerIdEquals(normalizedSelection, direct.CollectionId.ToString("D"))))
        {
            return direct;
        }

        var workIds = works
            .Select(work => Guid.TryParse(work.Id, out var workId) ? workId : (Guid?)null)
            .Where(workId => workId.HasValue)
            .Select(workId => GuidSql.ToBlob(workId!.Value))
            .ToArray();
        if (workIds.Length == 0)
        {
            return direct;
        }

        using var conn = _db.CreateConnection();
        var rows = await DetailCollectionReadRepository.FindSequenceManifestContainersAsync(conn, workIds, normalizedSelection, ct);

        var selected = rows.FirstOrDefault();
        string? selectedCollectionId = selected is null
            ? null
            : StringValue((object?)selected.CollectionId);
        return Guid.TryParse(selectedCollectionId, out Guid manifestCollectionId)
            ? await _seriesManifests.GetViewByCollectionIdAsync(manifestCollectionId, ct)
            : direct;
    }

    private static IReadOnlyList<CollectionWorkSummary> NormalizeStandardCollectionWorks(
        IReadOnlyList<CollectionWorkSummary> loadedWorks,
        IReadOnlyList<CollectionItemDto> resolvedItems)
    {
        var loadedById = loadedWorks
            .Where(work => Guid.TryParse(work.Id, out _))
            .GroupBy(work => Guid.Parse(work.Id))
            .ToDictionary(group => group.Key, group => group.First());

        return resolvedItems
            .DistinctBy(item => item.WorkId)
            .OrderBy(item => item.SortOrder)
            .ThenBy(item => item.Title, StringComparer.OrdinalIgnoreCase)
            .Select(item =>
            {
                if (loadedById.TryGetValue(item.WorkId, out var loaded))
                {
                    return loaded with
                    {
                        MediaType = item.MediaType,
                        Title = StringHelpers.FirstNonBlankOr("Untitled", item.Title, loaded.Title),
                        HasAsset = true,
                        Ownership = "Owned",
                        IsCatalogOnly = false,
                        ArtworkUrl = StringHelpers.FirstNonBlankOr(string.Empty, item.CoverUrl, loaded.ArtworkUrl),
                        BackgroundUrl = null,
                        CollectionPosition = item.CollectionPosition,
                        DetailRoute = item.DetailRoute,
                    };
                }

                return new CollectionWorkSummary(
                    item.WorkId.ToString("D"),
                    item.MediaType,
                    item.SortOrder,
                    StringHelpers.FirstNonBlankOr("Untitled", item.Title),
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    item.Creator,
                    false,
                    null,
                    null,
                    true,
                    "Owned",
                    false,
                    item.CoverUrl,
                    null,
                    null)
                {
                    CollectionPosition = item.CollectionPosition,
                    DetailRoute = item.DetailRoute,
                };
            })
            .ToList();
    }

    private async Task<ContentGroupDto?> LoadAudiobookSeriesSystemViewGroupAsync(
        Guid systemViewGroupId,
        CancellationToken ct)
    {
        if (_collectionBrowse is null)
        {
            return null;
        }

        var groups = await _collectionBrowse
            .GetSystemViewGroupsAsync("Audiobooks", "series", ct)
            .ConfigureAwait(false);
        return groups.FirstOrDefault(group =>
            SystemViewGroupIdentity.CreateId(group, "Audiobooks", "series") == systemViewGroupId);
    }

    private static IReadOnlyList<CollectionWorkSummary> MapAudiobookSeriesWorks(
        ContentGroupDto group,
        IReadOnlyList<CollectionSystemViewDetailWorkReadModel> rows)
    {
        var previewsByWorkId = group.PreviewItems
            .GroupBy(item => item.WorkId)
            .ToDictionary(items => items.Key, items => items.First());

        return rows.Select((row, index) =>
        {
            var preview = previewsByWorkId.GetValueOrDefault(row.WorkId);
            var seriesPosition = StringHelpers.FirstNonBlankOr(string.Empty, row.SeriesIndex);
            var durationSource = StringHelpers.FirstNonBlankOr(
                string.Empty,
                row.DurationSecondsValue,
                row.Duration,
                row.Runtime);
            var duration = FormatSecondsDuration(ParseDurationSeconds(durationSource))
                ?? FormatTrackDuration(durationSource);
            var assetId = row.AssetId?.ToString("D");
            var artworkUrl = row.AssetId.HasValue
                ? $"/stream/{row.AssetId.Value:D}/cover"
                : preview?.ImageUrl;

            return new CollectionWorkSummary(
                row.WorkId.ToString("D"),
                "Audiobooks",
                TryParseInt(seriesPosition),
                StringHelpers.FirstNonBlankOr(
                    string.Empty,
                    row.Title,
                    preview?.Title,
                    $"Audiobook {index + 1}"),
                null,
                null,
                null,
                null,
                null,
                duration,
                StringHelpers.FirstNonBlankOr(string.Empty, row.ReleaseYear, row.YearValue),
                row.Author,
                false,
                null,
                null,
                row.AssetId.HasValue,
                "Owned",
                false,
                artworkUrl,
                row.AssetId.HasValue ? $"/stream/{row.AssetId.Value:D}/background" : null,
                assetId)
            {
                SequenceLabel = string.IsNullOrWhiteSpace(seriesPosition) ? null : seriesPosition,
                SequenceSort = TryParseSeriesPositionSort(seriesPosition),
            };
        })
        .OrderBy(work => work.SequenceSort ?? double.MaxValue)
        .ThenBy(work => work.Title, StringComparer.OrdinalIgnoreCase)
        .ToList();
    }

    private static Dictionary<string, string> BuildSystemViewCanonicalMap(ContentGroupDto? group)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (group is null)
        {
            return values;
        }

        Add(MetadataFieldConstants.Series, group.DisplayName);
        Add(MetadataFieldConstants.Title, group.DisplayName);
        Add(MetadataFieldConstants.Author, group.Creator);
        Add(MetadataFieldConstants.Year, group.Year);
        return values;

        void Add(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                values[key] = value.Trim();
            }
        }
    }

    private static DetailEditorTarget BuildCanonicalSystemViewEditorTarget(Guid rootWorkId)
        => new()
        {
            EntityId = rootWorkId.ToString("D"),
            EntityKind = "StructuralCollection",
            ContainerMode = "Canonical",
            InitialTab = "details",
        };

    private async Task<IReadOnlyList<CollectionWorkSummary>> LoadMusicAlbumSystemViewWorksAsync(
        IReadOnlyList<Guid> trackIds,
        CancellationToken ct)
    {
        if (_collectionBrowse is null)
        {
            return [];
        }

        var rows = await _collectionBrowse.GetMusicAlbumTracksAsync(trackIds, ct);
        return SortMusicAlbumTracks(rows.Select((row, index) =>
        {
            var durationSource = StringHelpers.FirstNonBlankOr(string.Empty, row.DurationSecondsValue, row.Duration, row.Runtime);
            var duration = FormatSecondsDuration(ParseDurationSeconds(durationSource))
                ?? FormatTrackDuration(durationSource);
            var assetId = row.AssetId?.ToString("D");
            return new CollectionWorkSummary(
                row.WorkId.ToString("D"),
                "Music",
                ResolveOwnedTrackOrdinal(row.TrackNumber, index),
                StringHelpers.FirstNonBlankOr(string.Empty, row.EpisodeTitle, row.Title, $"Track {index + 1}"),
                null,
                null,
                null,
                row.TrackNumber,
                TryParseInt(row.DiscNumber),
                duration,
                StringHelpers.FirstNonBlankOr(string.Empty, row.ReleaseYear, row.YearValue),
                FormatContributorList(StringHelpers.FirstNonBlankOr(string.Empty, row.Artist, row.Author)),
                false,
                null,
                null,
                row.AssetId.HasValue,
                "Owned",
                false,
                row.AssetId.HasValue ? $"/stream/{row.AssetId.Value:D}/cover" : row.Cover,
                row.Background,
                assetId);
        }));
    }

    private async Task<MusicAlbumCompanionViewModel> BuildMusicAlbumCompanionAsync(
        Guid currentAlbumRootWorkId,
        IReadOnlySet<Guid>? currentAlbumRoots,
        IReadOnlyList<CreditGroupViewModel> contributorGroups,
        AlbumPageRequest? album,
        IReadOnlyList<DisplayWorkRow>? authorizedWorks,
        CancellationToken ct)
    {
        var primaryArtist = contributorGroups
            .Where(group => group.GroupType == CreditGroupType.PrimaryArtists)
            .SelectMany(group => group.Credits)
            .OrderByDescending(credit => credit.IsPrimary)
            .ThenBy(credit => credit.SortOrder)
            .FirstOrDefault();

        var primaryArtistId = Guid.Empty;
        var hasResolvedArtist = primaryArtist is not null
            && Guid.TryParse(primaryArtist.EntityId, out primaryArtistId);
        var companion = new MusicAlbumCompanionViewModel
        {
            PrimaryArtistId = hasResolvedArtist ? primaryArtistId.ToString("D") : null,
            PrimaryArtistName = primaryArtist?.DisplayName,
            PrimaryArtistRoute = hasResolvedArtist
                ? $"/details/person/{primaryArtistId:D}?context=listen"
                : null,
        };

        if (!hasResolvedArtist || _collectionBrowse is null || album?.Part == AlbumPart.Main)
        {
            return companion;
        }

        var creditedTracks = await LoadOwnedMusicAlbumCreditsAsync(primaryArtistId, ct);
        var ownedAlbumRootIds = creditedTracks.Select(track => track.RootId).ToHashSet();
        ownedAlbumRootIds.Remove(currentAlbumRootWorkId);
        if (currentAlbumRoots is not null)
        {
            // A multi-disc release can span more than two roots, each with its own artist credit.
            ownedAlbumRootIds.ExceptWith(currentAlbumRoots);
        }

        if (ownedAlbumRootIds.Count == 0)
        {
            return companion;
        }

        var candidates = album?.Display is { } display
            ? await display.LoadAlbumTrackRowsAsync(ownedAlbumRootIds, ct)
            : authorizedWorks;
        var visible = candidates?.Select(work => (work.WorkId, work.AssetId)).ToHashSet();
        if (visible is not null)
        {
            // A visible track by a different artist on a compilation cannot authorize a hidden credit.
            ownedAlbumRootIds.IntersectWith(creditedTracks.Where(track => visible.Contains((track.WorkId, track.AssetId))).Select(track => track.RootId));
            if (ownedAlbumRootIds.Count == 0)
            {
                return companion;
            }
        }
        var albumGroups = await _collectionBrowse.GetMusicAlbumsForRootsAsync(
            ownedAlbumRootIds, candidates, ct).ConfigureAwait(false);
        var moreByAlbums = albumGroups
            .Where(group => group.RootWorkId.HasValue
                && ownedAlbumRootIds.Contains(group.RootWorkId.Value))
            .GroupBy(group => group.RootWorkId!.Value)
            .Select(group => group
                .OrderByDescending(item => !string.IsNullOrWhiteSpace(item.CoverUrl))
                .ThenByDescending(item => item.WorkCount)
                .First())
            .OrderByDescending(group => TryParseInt(StringHelpers.FirstNonBlankOr(string.Empty,
                group.Year,
                group.LatestYear?.ToString(CultureInfo.InvariantCulture))))
            .ThenBy(group => group.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var rootWorkId = group.RootWorkId!.Value;
                var artworkUrl = StringHelpers.FirstNonBlankOr(string.Empty,
                    group.CoverUrl,
                    group.PreviewItems.FirstOrDefault()?.ImageUrl);
                var year = StringHelpers.FirstNonBlankOr(string.Empty,
                    group.Year,
                    group.EarliestYear?.ToString(CultureInfo.InvariantCulture));
                return new MusicAlbumPreviewViewModel
                {
                    Id = rootWorkId.ToString("D"),
                    Title = group.DisplayName,
                    Year = string.IsNullOrWhiteSpace(year) ? null : year,
                    ArtworkUrl = string.IsNullOrWhiteSpace(artworkUrl) ? null : artworkUrl,
                    Route = $"/details/musicalbum/{rootWorkId:D}?context=listen",
                };
            })
            .ToList();

        return new MusicAlbumCompanionViewModel
        {
            PrimaryArtistId = companion.PrimaryArtistId,
            PrimaryArtistName = companion.PrimaryArtistName,
            PrimaryArtistRoute = companion.PrimaryArtistRoute,
            MoreByAlbums = moreByAlbums,
        };
    }

    private async Task<IEnumerable<(Guid RootId, Guid WorkId, Guid AssetId)>> LoadOwnedMusicAlbumCreditsAsync(
        Guid personId,
        CancellationToken ct)
    {
        using var conn = _db.CreateConnection();
        return await DetailCollectionReadRepository.FindOwnedMusicAlbumCreditsAsync(conn, personId, ct);
    }

    private static int ResolveOwnedTrackOrdinal(string? trackNumber, int zeroBasedIndex)
    {
        var parsedTrackNumber = TryParseInt(trackNumber);
        return parsedTrackNumber.HasValue ? parsedTrackNumber.Value : zeroBasedIndex + 1;
    }

    /// <summary>An owned TV episode with no real picture of any kind, which TheTVDB has been asked for and will be asked again.</summary>
    private static bool IsEpisodeStandIn(DetailEntityType entityType, CollectionWorkSummary work) =>
        entityType == DetailEntityType.TvShow
        && work.IsOwned
        && !string.IsNullOrWhiteSpace(work.StandInRetryAfter)
        && string.IsNullOrWhiteSpace(work.EpisodeStillUrl)
        && string.IsNullOrWhiteSpace(work.BackgroundUrl);

    /// <summary>The show's preferred landscape backdrop, which the Dashboard dims behind the number of an episode with no picture.</summary>
    private async Task<string?> LoadShowStandInBackdropUrlAsync(Guid showWorkId, CancellationToken ct)
    {
        var assets = await _entityAssets.GetPreferredByEntitiesAsync([showWorkId.ToString("D")], ct);
        var background = assets.FirstOrDefault(asset => string.Equals(asset.AssetTypeValue, "Background", StringComparison.OrdinalIgnoreCase));
        return background is null ? null : ArtworkCanonicalHelper.StoredArtworkUrl(background, "m");
    }

    private async Task<IReadOnlyDictionary<string, SeasonArtworkPresentation>> LoadTvSeasonArtworkAsync(
        Guid rootWorkId,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = _db.CreateConnection();
        var seasons = DetailCollectionReadRepository.QueryTvSeasonArtworkRows(conn, rootWorkId)
            .ToList();
        if (seasons.Count == 0)
        {
            return new Dictionary<string, SeasonArtworkPresentation>(StringComparer.OrdinalIgnoreCase);
        }

        var entityIds = seasons.Select(season => season.WorkId.ToString("D")).ToList();
        var assets = await _entityAssets.GetPreferredByEntitiesAsync(entityIds, ct);
        var assetsByEntity = assets
            .Where(asset => asset.AssetTypeValue is "SeasonPoster" or "SeasonThumb")
            .GroupBy(asset => asset.EntityId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.ToDictionary(asset => asset.AssetTypeValue, StringComparer.OrdinalIgnoreCase),
                StringComparer.OrdinalIgnoreCase);

        var result = new Dictionary<string, SeasonArtworkPresentation>(StringComparer.OrdinalIgnoreCase);
        foreach (var season in seasons)
        {
            var rawSeasonNumber = StringHelpers.FirstNonBlank(
                season.SeasonNumber,
                season.Ordinal?.ToString(CultureInfo.InvariantCulture));
            var seasonKey = NormalizeEpisodeKey(rawSeasonNumber);
            if (string.IsNullOrWhiteSpace(seasonKey))
            {
                continue;
            }

            assetsByEntity.TryGetValue(season.WorkId.ToString("D"), out var seasonAssets);
            EntityAsset? poster = null;
            EntityAsset? thumb = null;
            seasonAssets?.TryGetValue("SeasonPoster", out poster);
            seasonAssets?.TryGetValue("SeasonThumb", out thumb);
            var posterSmall = poster is null ? null : ArtworkCanonicalHelper.StoredArtworkUrl(poster, "s");
            var posterMedium = poster is null ? null : ArtworkCanonicalHelper.StoredArtworkUrl(poster, "m");
            var backgroundMedium = thumb is null
                ? posterMedium
                : ArtworkCanonicalHelper.StoredArtworkUrl(thumb, "m");

            result[seasonKey] = new SeasonArtworkPresentation(
                season.WorkId.ToString("D"),
                posterSmall,
                posterMedium,
                backgroundMedium);
        }

        return result;
    }

    private async Task<CollectionDetailRow?> LoadTvShowRootDetailRowAsync(Guid rootWorkId, CancellationToken ct)
    {
        using var conn = _db.CreateConnection();
        var rawRow = await DetailCollectionReadRepository.FindTvShowRootRowAsync(conn, rootWorkId, ct);

        return rawRow is null
            ? null
            : new CollectionDetailRow(
                Guid.Parse(StringValue(rawRow.Id) ?? rootWorkId.ToString("D")),
                StringValue(rawRow.DisplayName),
                null,
                StringValue(rawRow.WikidataQid),
                StringValue(rawRow.Description),
                StringValue(rawRow.Tagline),
                StringValue(rawRow.CoverUrl),
                StringValue(rawRow.BackgroundUrl),
                StringValue(rawRow.BannerUrl),
                StringValue(rawRow.LogoUrl),
                StringValue(rawRow.HeroBrandLabel),
                StringValue(rawRow.HeroBrandImageUrl));
    }

}
