using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using MediaEngine.Application.ReadServices;
using MediaEngine.Contracts.Artwork;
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

internal sealed partial class DetailCompositionOrchestrator
{
    private async Task<DetailPageViewModel?> BuildWorkAsync(
        Guid workId,
        DetailEntityType requestedType,
        DetailPresentationContext context,
        DetailActionAuthorizationContext actionAuthorization,
        string? selectedContainerId,
        IReadOnlySet<Guid> favoriteWorkIds,
        Guid? profileId,
        IReadOnlyList<Guid>? authorizedAssetIds,
        IReadOnlyList<DisplayWorkRow>? authorizedWorks,
        CancellationToken ct,
        SequenceWindowRequest? sequenceWindow = null,
        UniverseLinkResolver? universeLinks = null)
    {
        using (var redirectConnection = _db.CreateConnection())
        {
            workId = WorkRedirects.Resolve(redirectConnection, workId);
        }
        if (authorizedAssetIds is { Count: 0 })
        {
            return null;
        }

        var preferredAssetId = authorizedAssetIds is { Count: > 0 }
            ? authorizedAssetIds[0]
            : Guid.Empty;
        var detail = preferredAssetId == Guid.Empty
            ? await _libraryItems.GetDetailAsync(workId, ct)
            : await _libraryItems.GetDetailAsync(workId, preferredAssetId, ct);
        if (detail is null)
        {
            return null;
        }

        var entityType = requestedType == DetailEntityType.Work ? InferWorkEntityType(detail.MediaType, detail) : requestedType;
        var ownedFormats = await LoadOwnedFormatsAsync(workId, detail, ct, profileId, authorizedAssetIds);
        var values = await LoadWorkCanonicalMapAsync(workId, detail, ct, authorizedAssetIds);
        var displayOverrides = await LoadWorkDisplayOverridesAsync(workId, ct);
        var displayTitle = ResolveDisplayTitleOverride(displayOverrides, entityType);
        var resolvedTitle = ResolveWorkDisplayTitle(displayTitle, detail, values, entityType);
        var artworkFallback = await LoadWorkArtworkFallbackAsync(workId, ct);
        var multiFormatState = ownedFormats.Count > 1
            ? MultiFormatState.MultipleFormatsSeparateProgress
            : MultiFormatState.SingleFormat;
        var ownedCoverUrls = ownedFormats
            .Select(f => f.CoverUrl)
            .Where(url => !string.IsNullOrWhiteSpace(url))
            .Cast<string>()
            .ToList();
        var foregroundArtworkUrl = StringHelpers.FirstNonBlankOr(string.Empty,
            ownedCoverUrls.FirstOrDefault(),
            detail.CoverUrl,
            GetValue(values, "cover_url"),
            GetValue(values, "cover"),
            GetValue(values, "poster_url"),
            GetValue(values, "poster"),
            artworkFallback.CoverUrl,
            artworkFallback.SquareUrl);
        var backdropUrl = entityType == DetailEntityType.TvEpisode
            ? await ResolveEpisodeHeroPictureAsync(workId, values, ct)
            : StringHelpers.FirstNonBlankOr(string.Empty,
                detail.BackgroundUrl,
                detail.HeroUrl,
                artworkFallback.BackgroundUrl);
        var bannerUrl = entityType == DetailEntityType.TvEpisode ? null : StringHelpers.FirstNonBlankOr(string.Empty, detail.BannerUrl, artworkFallback.BannerUrl);
        // An Other video's only picture is a frame taken from the video: it fills the page's background like an episode still,
        // rather than sitting as a small picture inside a portrait cover (videos spec, details page D18).
        if (entityType != DetailEntityType.TvEpisode
            && string.Equals(detail.MediaType, "Videos", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(backdropUrl) && string.IsNullOrWhiteSpace(bannerUrl)
            && !string.IsNullOrWhiteSpace(foregroundArtworkUrl))
        {
            backdropUrl = foregroundArtworkUrl;
            foregroundArtworkUrl = backdropUrl;
        }

        if (entityType == DetailEntityType.TvEpisode)
        {
            foregroundArtworkUrl = backdropUrl;
        }

        var contributors = await BuildWorkContributorsAsync(workId, detail, entityType, ct);
        var contributorGroups = await BuildContributorGroupsAsync(workId, detail, entityType, contributors.CastCredits, values, ct);
        var managedCurrentArtworkUrl = await _reader.LoadManagedWorkCoverUrlAsync(
                workId,
                entityType,
                foregroundArtworkUrl,
                ct)
            ?? ownedCoverUrls.FirstOrDefault(IsManagedArtworkUrl);
        SequencePlacementViewModel? sequencePlacement = null;
        IReadOnlyList<CreditGroupViewModel> fullContributorGroups = contributorGroups;
        string? episodeSeriesLogoUrl = null;
        DescriptionAttributionViewModel? showAttribution = null;
        var titleLinks = TitleLinkReader.Read(values, entityType, MetadataLanguage);
        Guid? episodeShowId = null;
        if (entityType == DetailEntityType.TvEpisode)
        {
            episodeShowId = Guid.TryParse(selectedContainerId, out var selectedShowId)
                ? selectedShowId
                : string.IsNullOrWhiteSpace(selectedContainerId)
                    ? await ResolveTvSeriesRootWorkIdAsync(workId, ct)
                    : null;
        }

        if (episodeShowId is { } showId)
        {
            var showModel = await BuildCollectionAsync(
                showId,
                DetailEntityType.TvShow,
                context,
                actionAuthorization,
                favoriteWorkIds,
                ct,
                workId,
                profileId,
                authorizedWorks: authorizedWorks,
                sequenceWindow: sequenceWindow);
            sequencePlacement = showModel?.SequencePlacement;
            // The show marks this episode as its current item when it is an owned episode of the show; that holds
            // whether the response carries every episode or only the window around this one.
            if (sequencePlacement is null
                || sequencePlacement.CurrentItem.Id != workId.ToString("D")
                || !sequencePlacement.CurrentItem.IsOwned)
            {
                return null;
            }

            if (sequenceWindow is { PlacementOnly: true })
            {
                // Playback only needs the episode list; skip composing the rest of the page.
                return new DetailPageViewModel
                {
                    Id = workId.ToString("D"),
                    EntityType = entityType,
                    PresentationContext = context,
                    Title = resolvedTitle,
                    SequencePlacement = sequencePlacement,
                };
            }

            fullContributorGroups = showModel!.FullContributorGroups;
            var directors = contributorGroups.Where(g => g.GroupType == CreditGroupType.Directors);
            contributorGroups = showModel.ContributorGroups.Where(g => g.GroupType != CreditGroupType.Directors)
                .Concat(directors).ToList();
            episodeSeriesLogoUrl = showModel.Artwork.LogoUrl;
            showAttribution = showModel.DescriptionAttribution;
            // Only inherit links from the verified parent and the owned episode's own season.
            var season = sequencePlacement.Groups.FirstOrDefault(group => group.Key == sequencePlacement.CurrentGroupKey);
            foreach (var fallback in new[] { season?.TitleLinks, showModel.TitleLinks })
            {
                if (fallback is not null)
                {
                    titleLinks = [.. titleLinks, .. fallback.Where(link => !titleLinks.Any(item => item.Kind == link.Kind))];
                }
            }
        }

        if (entityType == DetailEntityType.TvEpisode
            && string.IsNullOrWhiteSpace(episodeSeriesLogoUrl))
        {
            episodeSeriesLogoUrl = await LoadTvSeriesLogoForEpisodeAsync(workId, ct);
        }

        sequencePlacement ??= await BuildSequencePlacementAsync(
            workId,
            detail,
            entityType,
            selectedContainerId,
            managedCurrentArtworkUrl,
            resolvedTitle,
            ct);
        var artwork = BuildArtwork(
            entityType,
            backdropUrl,
            bannerUrl,
            foregroundArtworkUrl,
            foregroundArtworkUrl,
            null,
            values,
            entityType == DetailEntityType.TvEpisode ? [] : ownedCoverUrls,
            ownedFormats.Count,
            detail.ArtworkSource,
            episodeSeriesLogoUrl, HideLogo(workId, preferredAssetId, episodeShowId));
        var mediaGroups = await BuildWorkMediaGroupsAsync(workId, entityType, profileId, ct);
        var heroProgress = BuildHeroProgress(entityType, detail.Runtime, ownedFormats)
            ?? BuildAudiobookHeroProgress(entityType, detail.Runtime, mediaGroups);
        if (entityType == DetailEntityType.TvEpisode && heroProgress is not null)
        {
            var episode = sequencePlacement?.EmittedItems().FirstOrDefault(item => item.IsOwned && item.Id == workId.ToString("D"));
            heroProgress = new ProgressViewModel
            {
                Percent = heroProgress.Percent,
                Kind = heroProgress.Kind,
                Label = BuildTvHeroProgressLabel(heroProgress.Percent, episode?.PositionSeconds, episode?.DurationSeconds),
            };
        }
        var descriptionSelection = ResolveLongDescription(detail, values, entityType);
        var longDescription = descriptionSelection.Text is { } descriptionText ? DescriptionText.Normalize(descriptionText) : null;
        var displayDescription = ResolveDisplayOverride(displayOverrides, "description");
        var displayTagline = ResolveDisplayOverride(displayOverrides, "tagline");
        var displaySubtitle = ResolveDisplayOverride(displayOverrides, MetadataFieldConstants.Subtitle);
        var displayProjection = ApplyDetailScalarOverrides(detail, values, displayOverrides);
        var factsDetail = displayProjection.Detail;
        var factValues = displayProjection.Values;

        var semanticTagline = entityType == DetailEntityType.TvEpisode ? null : StringHelpers.FirstNonBlank(displayTagline, GetValue(values, MetadataFieldConstants.Tagline));
        var semanticSubtitle = entityType is DetailEntityType.Book or DetailEntityType.Audiobook or DetailEntityType.ComicIssue or DetailEntityType.Work
            ? StringHelpers.FirstNonBlank(displaySubtitle, GetValue(values, MetadataFieldConstants.Subtitle))
            : null;
        var secondaryTitle = ResolveSecondaryTitleText(
            entityType, values, semanticTagline, semanticSubtitle, displayDescription ?? longDescription);
        var descriptionAttribution = displayDescription is null
            ? BuildDescriptionAttribution(descriptionSelection, detail, values)
            : BuildLocalDescriptionAttribution();
        var universeQid = detail.UniverseSummary?.UniverseQid;
        var universeLink = universeLinks is not null && !string.IsNullOrWhiteSpace(universeQid)
            ? await universeLinks(universeQid, ct)
            : null;

        return new DetailPageViewModel
        {
            Id = workId.ToString("D"),
            EntityType = entityType,
            PresentationContext = context,
            UniverseLink = universeLink,
            EditorTarget = new DetailEditorTarget
            {
                EntityId = workId.ToString("D"),
                EntityKind = "Work",
                ContainerMode = IsCanonicalContainerEntity(entityType) ? "Canonical" : "Singular",
                InitialTab = "details",
            },
            Title = resolvedTitle,
            Subtitle = BuildSubtitle(detail, entityType, values),
            Tagline = semanticTagline,
            SecondaryTitleText = secondaryTitle.Text,
            SecondaryTitleTextKind = secondaryTitle.Kind,
            SecondaryTitleTextHasMore = secondaryTitle.HasMore,
            Description = displayDescription ?? longDescription,
            DescriptionAttribution = entityType == DetailEntityType.TvEpisode ? showAttribution : descriptionAttribution,
            TitleLinks = titleLinks,
            SourceLinks = await WithArtworkCreditAsync(
                entityType == DetailEntityType.Movie ? workId : null,
                BuildExternalSourceLinks(detail.WikidataQid, GetValue(values, "wikipedia_url"), values, entityType), ct),
            Facts = BuildWorkFacts(factsDetail, entityType, factValues, contributorGroups),
            UsesEpisodeArtwork = entityType == DetailEntityType.TvEpisode,
            Artwork = artwork,
            HeroBrand = BuildHeroBrand(
                entityType,
                StringHelpers.FirstNonBlankOr(string.Empty, GetValue(values, "network"), GetValue(values, "studio"), GetValue(values, "broadcaster")),
                StringHelpers.FirstNonBlankOr(string.Empty, GetValue(values, "network_logo_url"), GetValue(values, "network_logo"), GetValue(values, "studio_logo_url"), GetValue(values, "broadcaster_logo_url"))),
            Progress = heroProgress,
            OwnedFormats = ownedFormats,
            MultiFormatState = multiFormatState,
            SequencePlacement = sequencePlacement,
            Metadata = BuildMetadataPills(factsDetail, entityType, factValues, ownedFormats),
            PrimaryActions = BuildPrimaryActions(
                workId,
                entityType,
                context,
                ownedFormats,
                heroProgress,
                FormatSeasonEpisode(detail.SeasonNumber, detail.EpisodeNumber)),
            SecondaryActions = BuildSecondaryActions(workId, entityType, favoriteWorkIds.Contains(workId)),
            OverflowActions = WithCompanionAction(
                workId,
                entityType,
                BuildOverflowActions(workId, entityType, actionAuthorization,
                    await IngestionAvailability.IsUpdatingAsync(_db, workId, ct),
                    isVideo: string.Equals(detail.MediaType, "Videos", StringComparison.OrdinalIgnoreCase),
                    videoMatched: !string.IsNullOrWhiteSpace(GetValue(values, MetadataFieldConstants.VideoLookupSource)))),
            ContributorGroups = contributorGroups,
            FullContributorGroups = fullContributorGroups,
            PreviewContributors = BuildPreviewContributors(entityType, contributorGroups),
            Tabs = BuildTabs(entityType, context),
            MediaGroups = mediaGroups,
            PrimaryModule = BuildPrimaryModule(entityType, sequencePlacement, mediaGroups),
            LibraryStatus = LibraryStatus.Owned,
        };
    }

    /// <summary>
    /// An episode's hero takes the same picture its row in the episode list shows: the stored still first (a frame Library made from the
    /// video has no canonical still value, so reading only that left the hero empty), then the provider's still address.
    /// </summary>
    internal async Task<string> ResolveEpisodeHeroPictureAsync(
        Guid episodeWorkId,
        IReadOnlyDictionary<string, string> values,
        CancellationToken ct)
    {
        var stored = (await LoadTvEpisodeStillsAsync([episodeWorkId], ct)).GetValueOrDefault(episodeWorkId)?.EpisodeStillAssetId is Guid stillId
            ? $"/stream/artwork/{stillId:D}"
            : null;
        return EffectiveArtworkResolver.ResolveEpisodePicture(stored, GetValue(values, "episode_still_url")) ?? string.Empty;
    }

    // "Companion" opens the phone companion for this title; it comes before Edit and is the same for everyone who can see the page.
    private static IReadOnlyList<DetailAction> WithCompanionAction(
        Guid workId,
        DetailEntityType entityType,
        IReadOnlyList<DetailAction> actions) =>
        DetailCompanionAction.AppliesTo(entityType)
            ? [DetailCompanionAction.Build(workId), .. actions]
            : actions;

    private async Task<DetailPageViewModel?> BuildBookSeriesAsync(
        Guid seriesId,
        DetailPresentationContext context,
        DetailActionAuthorizationContext actionAuthorization,
        IReadOnlySet<Guid> favoriteWorkIds,
        Guid? profileId,
        string? selectedContainerId,
        IReadOnlyList<DisplayWorkRow>? authorizedWorks,
        CancellationToken ct)
    {
        var canonicalSeries = await BuildCollectionAsync(
            seriesId,
            DetailEntityType.BookSeries,
            context,
            actionAuthorization,
            favoriteWorkIds,
            ct,
            profileId: profileId,
            selectedContainerId: selectedContainerId,
            authorizedWorks: authorizedWorks);
        if (canonicalSeries is not null || _collectionBrowse is null)
        {
            return canonicalSeries;
        }

        var groups = await _collectionBrowse.GetSystemViewGroupsAsync("Books", "series", ct).ConfigureAwait(false);
        var group = groups.FirstOrDefault(candidate =>
            SystemViewGroupIdentity.CreateId(candidate, "Books", "series") == seriesId);
        if (group is null || group.PreviewItems.Count == 0)
        {
            return null;
        }

        DetailPageViewModel? seedDetail = null;
        foreach (var preview in group.PreviewItems)
        {
            seedDetail = await BuildWorkAsync(
                preview.WorkId,
                DetailEntityType.Book,
                context,
                actionAuthorization,
                selectedContainerId: selectedContainerId,
                favoriteWorkIds: favoriteWorkIds,
                profileId: profileId,
                authorizedAssetIds: null,
                authorizedWorks: authorizedWorks,
                ct: ct);
            if (seedDetail is not null)
            {
                break;
            }
        }

        if (seedDetail is null)
        {
            return null;
        }

        var placement = seedDetail.SequencePlacement;
        // The Series tile counts every owned member; the page's pill and "You own" line must say the same number (issue 1191).
        placement?.OwnedCount = group.PreviewItems.DistinctBy(item => item.WorkId).Count();
        var seriesTitle = FormatSequenceContainerTitle(placement?.ContainerTitle)
            ?? FormatSequenceContainerTitle(group.DisplayName)
            ?? group.DisplayName;
        var ownedItems = group.PreviewItems
            .DistinctBy(item => item.WorkId)
            .Select(item => new MediaGroupingItemViewModel
            {
                Id = item.WorkId.ToString("D"),
                EntityType = DetailEntityType.Book,
                Title = item.Title,
                ArtworkUrl = item.ImageUrl,
                IsOwned = true,
                Actions =
                [
                    new DetailAction
                    {
                        Key = "open",
                        Label = "Open",
                        Route = $"/details/work/{item.WorkId:D}?context=read",
                    },
                ],
            })
            .ToList();
        var knownItems = placement?.OrderedItems.Count ?? ownedItems.Count;
        var hasMissingItems = placement?.OrderedItems.Any(item => !item.IsOwned) == true;
        var description = placement?.ContainerDescription;
        if (string.IsNullOrWhiteSpace(description))
        {
            description = ownedItems.Count == 1
                ? $"1 book from {seriesTitle} is in your library."
                : $"{ownedItems.Count} books from {seriesTitle} are in your library.";
        }

        return new DetailPageViewModel
        {
            Id = seriesId.ToString("D"),
            EntityType = DetailEntityType.BookSeries,
            PresentationContext = context,
            Title = seriesTitle,
            Subtitle = group.Creator ?? seedDetail.Facts?.Authors.FirstOrDefault(),
            Tagline = knownItems > ownedItems.Count
                ? $"{ownedItems.Count} of {knownItems} known entries owned"
                : $"{ownedItems.Count} owned {(ownedItems.Count == 1 ? "book" : "books")}",
            Description = description,
            Facts = new DetailFactsViewModel
            {
                MediaKind = "Book Series",
                Year = group.Year,
                Genres = seedDetail.Facts?.Genres ?? [],
                Authors = seedDetail.Facts?.Authors ?? [],
                Series = seriesTitle,
            },
            Artwork = BuildArtwork(
                DetailEntityType.BookSeries,
                null,
                null,
                null,
                null,
                null,
                new Dictionary<string, string>(),
                ownedItems.Select(item => item.ArtworkUrl).Where(url => !string.IsNullOrWhiteSpace(url)).Cast<string>().ToList(),
                0,
                null),
            SequencePlacement = placement,
            Metadata =
            [
                new MetadataPill
                {
                    Label = $"{ownedItems.Count} owned",
                    Kind = "count",
                },
            ],
            PrimaryActions = [],
            OverflowActions = BuildOverflowActions(seriesId, DetailEntityType.BookSeries, actionAuthorization),
            ContributorGroups = seedDetail.ContributorGroups,
            PreviewContributors = seedDetail.PreviewContributors,
            Tabs = BuildTabs(DetailEntityType.BookSeries, context),
            PrimaryModule = BuildPrimaryModule(DetailEntityType.BookSeries, placement, []),
            MediaGroups =
            [
                new MediaGroupingViewModel
                {
                    Key = "owned-books",
                    Title = "Books in your library",
                    Items = ownedItems,
                    OwnedCount = ownedItems.Count,
                    TotalCount = Math.Max(knownItems, ownedItems.Count),
                    MissingCount = Math.Max(0, knownItems - ownedItems.Count),
                    CompletionPercent = knownItems <= 0 ? 0 : ownedItems.Count * 100d / knownItems,
                },
            ],
            LibraryStatus = hasMissingItems ? LibraryStatus.PartiallyOwned : LibraryStatus.Owned,
        };
    }

    private async Task<string?> LoadTvSeriesLogoForEpisodeAsync(Guid episodeWorkId, CancellationToken ct)
    {
        var rootWorkId = await ResolveTvSeriesRootWorkIdAsync(episodeWorkId, ct);
        if (!rootWorkId.HasValue)
        {
            return null;
        }

        var logo = await _entityAssets.GetPreferredAsync(rootWorkId.Value.ToString("D"), "Logo", ct);
        return logo is null ? null : $"/stream/artwork/{logo.Id:D}";
    }

    private async Task<Guid?> ResolveTvSeriesRootWorkIdAsync(Guid episodeWorkId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = _db.CreateConnection();
        var rootWorkId = await DetailWorkReadRepository.FindTopWorkIdAsync(conn, episodeWorkId, ct);
        return rootWorkId.HasValue && rootWorkId.Value != episodeWorkId
            ? rootWorkId
            : null;
    }

    internal static DetailScalarProjection ApplyDetailScalarOverrides(
        LibraryItemDetail detail,
        IReadOnlyDictionary<string, string> canonicalValues,
        IReadOnlyDictionary<string, string> displayOverrides)
    {
        string? Override(string key) => displayOverrides.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : null;

        var releaseDate = Override("release_date")
            ?? Override("air_date")
            ?? Override("first_air_date")
            ?? Override("publication_date")
            ?? Override("original_publication_date")
            ?? Override("edition_release_date");
        var runtime = Override("runtime") ?? Override("duration");
        var displayFields = canonicalValues.ToDictionary(
            pair => pair.Key,
            pair => pair.Value,
            StringComparer.OrdinalIgnoreCase);
        if (Override("genre") is { } genre)
        {
            displayFields[MetadataFieldConstants.Genre] = genre;
        }
        if (Override("content_rating") is { } contentRating)
        {
            displayFields["content_rating"] = contentRating;
        }
        if (Override("language") is { } language)
        {
            displayFields[MetadataFieldConstants.Language] = language;
        }
        if (displayOverrides.TryGetValue(MetadataFieldConstants.CustomTags, out var customTags))
        {
            displayFields[MetadataFieldConstants.CustomTags] = customTags.Trim();
        }

        return new DetailScalarProjection(
            detail with
            {
                Year = Override("year") ?? detail.Year,
                ReleaseDate = releaseDate ?? detail.ReleaseDate,
                Rating = Override("rating") ?? detail.Rating,
                Runtime = runtime ?? detail.Runtime,
                Language = Override("language") ?? detail.Language,
                Genre = Override("genre") ?? detail.Genre,
            },
            displayFields);
    }

    internal sealed record DetailScalarProjection(
        LibraryItemDetail Detail,
        IReadOnlyDictionary<string, string> Values);

}
