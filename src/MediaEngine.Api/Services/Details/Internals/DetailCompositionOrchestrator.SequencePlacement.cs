using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using MediaEngine.Api.Models;
using MediaEngine.Api.Services.Display;
using MediaEngine.Api.Services.Playback;
using MediaEngine.Api.Services.ReadServices;
using MediaEngine.Application.Details;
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
using static MediaEngine.Api.Services.Details.Internals.DetailPresentationPolicy;
using SeriesManifestItemDto = MediaEngine.Domain.Models.SeriesManifestItemDto;
using SeriesManifestViewDto = MediaEngine.Domain.Models.SeriesManifestViewDto;

namespace MediaEngine.Api.Services.Details.Internals;

internal sealed partial class DetailCompositionOrchestrator
{
    private async Task<SequencePlacementViewModel?> BuildSequencePlacementAsync(
        Guid workId,
        LibraryItemDetail detail,
        DetailEntityType entityType,
        string? requestedContainerId,
        string? currentArtworkUrl,
        string currentDisplayTitle,
        CancellationToken ct)
    {
        var labels = ResolveSequenceLabels(entityType, detail.MediaType);
        var availableContainers = new List<SequenceContainerOptionViewModel>();
        var localContainer = await ResolveLocalSequenceContainerOptionAsync(workId, entityType, detail.MediaType, ct);
        if (localContainer is not null)
        {
            AddSequenceContainerOption(
                availableContainers,
                localContainer.ContainerId,
                localContainer.ContainerTitle,
                localContainer.MediaScope ?? SeriesMediaFilter(entityType, detail.MediaType),
                localContainer.SourceContainerId,
                localContainer.EquivalentContainerIds);
        }

        var allLinkedContainers = await ResolveLinkedManifestSequenceContainerOptionsAsync(workId, entityType, detail.MediaType, ct);
        var wikidataLinkedContainers = allLinkedContainers
            .Where(option => IsWikidataQid(option.SourceContainerId) || IsWikidataQid(option.ContainerId))
            .ToList();
        var linkedContainers = PreferWikidataLinkedSequenceContainers(allLinkedContainers);

        if (wikidataLinkedContainers.Count > 0)
        {
            availableContainers.RemoveAll(option =>
                IsProviderBackedSequenceContainer(option)
                && !wikidataLinkedContainers.Any(wikidata => ShouldMergeSequenceContainerOptions(option, wikidata)));
        }

        foreach (var option in linkedContainers)
        {
            if (IsComicSequenceEntity(entityType)
                && !availableContainers.Any(existing => ShouldMergeSequenceContainerOptions(existing, option)))
            {
                continue;
            }

            AddSequenceContainerOption(
                availableContainers,
                option.ContainerId,
                option.ContainerTitle,
                option.MediaScope ?? SeriesMediaFilter(entityType, detail.MediaType),
                option.SourceContainerId,
                option.EquivalentContainerIds);
        }

        var canonicalContainers = ResolveSequenceContainerOptions(detail, entityType);
        var hasTrustedSequenceContainer = availableContainers.Any(IsLocalOrProviderBackedSequenceContainer)
            || canonicalContainers.Any(option =>
                IsManifestBackedSequenceContainerId(option.ContainerId)
                || IsManifestBackedSequenceContainerId(option.SourceContainerId));
        if (hasTrustedSequenceContainer)
        {
            availableContainers.RemoveAll(IsTitleOnlySequenceContainerOption);
        }

        foreach (var option in canonicalContainers)
        {
            if (IsComicSequenceEntity(entityType) && IsWikidataOnlySequenceContainer(option))
            {
                continue;
            }

            if (linkedContainers.Count > 0
                && !linkedContainers.Any(linked => ShouldMergeSequenceContainerOptions(linked, option)))
            {
                continue;
            }

            if (hasTrustedSequenceContainer && IsTitleOnlySequenceContainerOption(option))
            {
                continue;
            }

            AddSequenceContainerOption(
                availableContainers,
                option.ContainerId,
                option.ContainerTitle,
                option.MediaScope ?? SeriesMediaFilter(entityType, detail.MediaType),
                option.SourceContainerId,
                option.EquivalentContainerIds);
        }

        if (availableContainers.Count == 0)
        {
            return null;
        }

        var hasExplicitSequenceEvidence = linkedContainers.Count > 0
            || (localContainer is not null && IsLocalOrProviderBackedSequenceContainer(localContainer))
            || canonicalContainers.Any(option => IsWikidataQid(NormalizeSequenceContainerId(option.ContainerId)));
        var defaultContainerId = NormalizeSequenceContainerId(GetDetailCanonicalValue(detail, "default_sequence_container_id"));
        var requestedQid = NormalizeSequenceContainerId(requestedContainerId);
        var selectedContainer = availableContainers.FirstOrDefault(option =>
            !string.IsNullOrWhiteSpace(requestedQid)
            && SequenceContainerOptionMatches(option, requestedQid))
            ?? availableContainers.FirstOrDefault(option =>
            !string.IsNullOrWhiteSpace(defaultContainerId)
            && SequenceContainerOptionMatches(option, defaultContainerId))
            ?? availableContainers[0];
        var containerTitle = SeriesDisplayFormatter.NormalizeContainerTitle(selectedContainer.ContainerTitle, isStructuralSeries: true)
            ?? selectedContainer.ContainerTitle;
        var containerId = NormalizeSequenceContainerId(selectedContainer.ContainerId) ?? selectedContainer.ContainerId;
        var sourceContainerId = NormalizeSequenceContainerId(selectedContainer.SourceContainerId) ?? selectedContainer.SourceContainerId;
        var manifestContainerId = IsManifestBackedSequenceContainerId(sourceContainerId)
            ? sourceContainerId
            : containerId;

        // The Series the item page shows, when it is a Wikidata Series: each Work's own number in it comes from its stored
        // (Series, position) pair, so a Work in two Series shows this Series' number and not the other's.
        var placementSeriesQid = new[] { sourceContainerId, containerId }
            .Select(ExtractQid)
            .FirstOrDefault(IsWikidataQid);

        using var conn = _db.CreateConnection();
        var rows = (await DetailSequenceReadRepository.QuerySequenceRowsAsync(conn, workId, containerTitle, SeriesMediaFilter(entityType, detail.MediaType), placementSeriesQid, entityType == DetailEntityType.TvEpisode ? 1 : 0, ct)).ToList();

        var items = rows.Select(row =>
        {
            // This Series' own number for the Work (its stored pair) first, then today's chain.
            var positionLabel = ResolveSequencePositionLabel(entityType, row.SeriesPlacementPosition ?? row.PositionLabel, row.EpisodeLabel);
            var positionNumber = TryParseSeriesPosition(positionLabel);
            var positionSort = SeriesPositionPairs.SortValueOf(row.SeriesPlacementPosition)
                ?? row.PositionSort
                ?? TryParseSeriesPositionSort(positionLabel);
            var group = ResolveVideoSection(entityType, detail.MediaType, row.SectionKey, row.SectionTitle, row.SectionParentTitle)
                ?? ResolveSequenceGroup(entityType, row.SeasonLabel, detail.MediaType);
            var artworkKind = entityType == DetailEntityType.TvEpisode ? "background" : "cover";
            return new SequenceItemViewModel
            {
                Id = row.WorkId.ToString("D"),
                EpisodeStillUrl = row.EpisodeStillAssetId is Guid stillId ? $"/stream/artwork/{stillId:D}" : null,
                EpisodeStillWidthPx = row.EpisodeStillWidthPx,
                EpisodeStillHeightPx = row.EpisodeStillHeightPx,
                EntityType = entityType,
                Title = row.WorkId == workId
                    ? currentDisplayTitle
                    : ResolveSequenceItemTitle(entityType, row.Title, containerTitle, positionLabel),
                ArtworkUrl = StringHelpers.FirstNonBlankOr(string.Empty,
                    ResolveCollectionArtworkUrl(row.ArtworkUrl, row.AssetId?.ToString("D"), artworkKind, row.ArtworkState),
                    row.WorkId == workId ? currentArtworkUrl : null),
                Description = row.Description,
                Duration = FormatTrackDuration(row.Duration),
                Route = entityType == DetailEntityType.TvEpisode
                    ? $"/details/work/{row.WorkId:D}?context=watch"
                    : null,
                PublicationDate = row.PublicationDate,
                PositionNumber = positionNumber,
                PositionSort = positionSort,
                PositionLabel = positionLabel ?? positionNumber?.ToString(CultureInfo.InvariantCulture),
                PositionText = FormatSequencePositionText(entityType, positionLabel, positionNumber),
                GroupKey = group.Key,
                GroupTitle = group.Title,
                IsCurrent = row.WorkId == workId,
                IsOwned = true,
                ProgressState = LibraryProgressState.Unknown,
            };
        }).ToList();
        if (!IsComicSequenceEntity(entityType))
        {
            items = await MergeSequenceManifestPlaceholdersAsync(items, manifestContainerId, detail.WikidataQid, workId, entityType, ct);
            items = await ApplyExactManifestPositionsAsync(items, manifestContainerId, entityType, ct);
        }

        if (!items.Any(item => item.IsCurrent))
        {
            var fallbackPositionLabel = entityType == DetailEntityType.TvEpisode
                ? FirstText(detail.EpisodeNumber, GetDetailCanonicalValue(detail, MetadataFieldConstants.EpisodeNumber))
                : detail.SeriesPosition;
            var fallbackPositionNumber = TryParseSeriesPosition(fallbackPositionLabel);
            var fallbackPositionSort = TryParseSeriesPositionSort(fallbackPositionLabel);
            var fallbackGroup = ResolveSequenceGroup(entityType, FirstText(detail.SeasonNumber, GetDetailCanonicalValue(detail, MetadataFieldConstants.SeasonNumber)), detail.MediaType);
            items.Add(new SequenceItemViewModel
            {
                Id = workId.ToString("D"),
                EntityType = entityType,
                Title = currentDisplayTitle,
                ArtworkUrl = entityType == DetailEntityType.TvEpisode
                    ? StringHelpers.FirstNonBlankOr(string.Empty,
                        GetDetailCanonicalValue(detail, "episode_still_url"),
                        GetDetailCanonicalValue(detail, "episode_still"),
                        detail.BackgroundUrl,
                        detail.CoverUrl)
                    : StringHelpers.FirstNonBlankOr(string.Empty, currentArtworkUrl, detail.CoverUrl),
                Description = detail.Description,
                Duration = FormatTrackDuration(detail.Runtime),
                PublicationDate = StringHelpers.FirstNonBlankOr(string.Empty, detail.ReleaseDate, detail.Year),
                PositionLabel = fallbackPositionLabel,
                PositionNumber = fallbackPositionNumber,
                PositionSort = fallbackPositionSort,
                PositionText = FormatSequencePositionText(entityType, fallbackPositionLabel, fallbackPositionNumber),
                GroupKey = fallbackGroup.Key,
                GroupTitle = fallbackGroup.Title,
                IsCurrent = true,
                IsOwned = true,
            });
        }

        items = DeduplicateManifestMergeItems(items).ToList();
        items = NormalizeSequenceItems(items, entityType);
        if (entityType is DetailEntityType.TvEpisode or DetailEntityType.TvSeason)
        {
            items = MergeCombinedEpisodeEntries(await ApplySameFileCoverageAsync(items, ct));
        }

        items = SortSequenceItems(items);

        // Only main-sequence members are the numbered Series run. Supplementary, collected-content and broader-context
        // members of the same Series are listed apart as "Also in this world" and are never numbered or counted with it.
        var allItems = items;
        var alsoInThisWorld = new List<SequenceItemViewModel>();
        if (UsesSeriesRunSplit(entityType))
        {
            (items, alsoInThisWorld) = SplitSeriesRun(allItems);
        }

        var hasPositionEvidence = allItems.Any(HasSequencePositionEvidence);
        if (IsUnpositionedSelfNamedSequence(
                allItems,
                containerTitle,
                detail.Title,
                containerId,
                sourceContainerId))
        {
            return null;
        }

        if (allItems.Count <= 1 && !hasExplicitSequenceEvidence)
        {
            return null;
        }

        if (!hasExplicitSequenceEvidence && !hasPositionEvidence)
        {
            return null;
        }

        var expectedTotalCandidate = await LoadSequenceExpectedTotalAsync(containerId, ct)
            ?? await LoadSequenceExpectedTotalAsync(sourceContainerId, ct);
        var containerMetadata = await LoadSequenceContainerMetadataAsync(containerId, sourceContainerId, ct);
        var containerDescription = containerMetadata?.Description
            ?? GetDetailCanonicalValue(detail, "series_description")
            ?? (entityType is DetailEntityType.BookSeries or DetailEntityType.ComicSeries
                or DetailEntityType.MovieSeries or DetailEntityType.TvShow
                    ? detail.Description
                    : null);
        if (ResolveSequenceNavigation(items, alsoInThisWorld) is not var (navigation, currentIndex, currentIsAlsoInThisWorld))
        {
            return null;
        }

        var current = navigation[currentIndex];
        var mainSequenceItemCount = allItems.Count(item =>
            string.IsNullOrWhiteSpace(item.MembershipScope)
            || string.Equals(item.MembershipScope, SeriesMembershipScopeNames.MainSequence, StringComparison.OrdinalIgnoreCase));
        var expectedTotal = expectedTotalCandidate is > 0 && mainSequenceItemCount >= expectedTotalCandidate
            ? expectedTotalCandidate
            : null;
        var groups = OrderVideoSections(
            BuildSequenceGroups(items, labels.ItemPluralLabel, expectedTotal),
            rows.Where(row => row.SectionKey is not null)
                .GroupBy(row => $"section-{row.SectionKey}")
                .ToDictionary(group => group.Key, group => group.Min(row => row.SectionOrdinal ?? int.MaxValue)));
        var currentGroup = currentIsAlsoInThisWorld
            ? null
            : groups.FirstOrDefault(group => string.Equals(group.Key, current.GroupKey ?? "all", StringComparison.OrdinalIgnoreCase));
        var totalKnownItems = currentGroup?.TotalKnownItems ?? Math.Max(items.Count, expectedTotal ?? 0);
        var distinctContainers = DeduplicateSequenceContainerOptions(availableContainers);
        return new SequencePlacementViewModel
        {
            ContainerId = containerId,
            SourceContainerId = sourceContainerId,
            ContainerTitle = containerTitle,
            ContainerDescription = containerDescription,
            ContainerWikipediaUrl = containerMetadata?.WikipediaUrl,
            SelectedContainerId = containerId,
            CanChooseContainer = distinctContainers.Count > 1,
            CanSetDefaultContainer = distinctContainers.Count > 1
                && !SequenceContainerOptionMatches(selectedContainer, defaultContainerId),
            AvailableContainers = distinctContainers.Select(option => new SequenceContainerOptionViewModel
            {
                ContainerId = option.ContainerId,
                SourceContainerId = option.SourceContainerId,
                ContainerTitle = SeriesDisplayFormatter.NormalizeContainerTitle(option.ContainerTitle, isStructuralSeries: true)
                    ?? option.ContainerTitle,
                MediaScope = option.MediaScope,
                EquivalentContainerIds = option.EquivalentContainerIds,
                IsSelected = SequenceContainerOptionMatches(option, selectedContainer.ContainerId)
                    || SequenceContainerOptionMatches(option, selectedContainer.SourceContainerId),
                IsDefault = !string.IsNullOrWhiteSpace(defaultContainerId)
                    && SequenceContainerOptionMatches(option, defaultContainerId),
            }).ToList(),
            UniverseId = detail.UniverseSummary?.UniverseQid,
            UniverseTitle = detail.UniverseSummary?.UniverseName,
            ContainerLabel = labels.ContainerLabel,
            ItemLabel = labels.ItemLabel,
            ItemPluralLabel = labels.ItemPluralLabel,
            GroupLabel = groups.Count > 1 ? "Series scope" : labels.GroupLabel,
            CurrentGroupKey = currentIsAlsoInThisWorld ? groups.FirstOrDefault()?.Key : current.GroupKey ?? groups.FirstOrDefault()?.Key,
            // A member of "Also in this world" has no number in the Series and is not "x of y".
            PositionNumber = currentIsAlsoInThisWorld ? null : current.PositionNumber,
            PositionSort = currentIsAlsoInThisWorld ? null : current.PositionSort,
            TotalKnownItems = totalKnownItems,
            HasAuthoritativeTotal = expectedTotal.HasValue,
            PositionLabel = currentIsAlsoInThisWorld ? null : current.PositionLabel,
            PositionText = currentIsAlsoInThisWorld ? null : current.PositionText,
            PositionSummary = currentIsAlsoInThisWorld
                ? $"Also in this world · {containerTitle}"
                : BuildSequencePositionSummary(entityType, current, containerTitle, labels),
            OrderingType = entityType switch
            {
                DetailEntityType.TvEpisode => SequenceOrderingType.EpisodeNumber,
                DetailEntityType.ComicIssue => SequenceOrderingType.IssueNumber,
                _ => SequenceOrderingType.LibraryOrder,
            },
            PreviousItem = currentIndex > 0 ? navigation[currentIndex - 1] : null,
            CurrentItem = current,
            NextItem = currentIndex < navigation.Count - 1 ? navigation[currentIndex + 1] : null,
            OrderedItems = items,
            AlsoInThisWorld = alsoInThisWorld,
            Groups = groups,
        };
    }

    private async Task<SequenceContainerMetadataRow?> LoadSequenceContainerMetadataAsync(
        string? containerId,
        string? sourceContainerId,
        CancellationToken ct)
    {
        var localId = Guid.TryParse(containerId, out var parsedContainerId)
            ? parsedContainerId
            : Guid.TryParse(sourceContainerId, out var parsedSourceContainerId)
                ? parsedSourceContainerId
                : (Guid?)null;
        var containerQid = IsWikidataQid(containerId) ? containerId : null;
        var sourceQid = IsWikidataQid(sourceContainerId) ? sourceContainerId : null;

        if (localId is null && containerQid is null && sourceQid is null)
        {
            return null;
        }

        using var conn = _db.CreateConnection();
        var row = await DetailSequenceReadRepository.FindSequenceContainerMetadataAsync(conn, localId, containerQid, sourceQid, ct);

        return row is null
            ? null
            : new SequenceContainerMetadataRow(
                NormalizeSqliteText(row.Description),
                NormalizeSqliteText(row.WikipediaUrl));
    }

    private static string? NormalizeSqliteText(object? value)
    {
        var text = value switch
        {
            null or DBNull => null,
            string stringValue => stringValue,
            byte[] bytes => Encoding.UTF8.GetString(bytes),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture),
        };

        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    private async Task<int?> LoadSequenceExpectedTotalAsync(string? containerId, CancellationToken ct)
    {
        var normalized = NormalizeSequenceContainerId(containerId);
        using var conn = _db.CreateConnection();

        if (Guid.TryParse(normalized, out var collectionId))
        {
            var collectionTotal = await DetailSequenceReadRepository.FindCollectionExpectedTotalAsync(conn, collectionId, ct);

            if (collectionTotal is > 0)
            {
                return collectionTotal;
            }
        }

        if (!IsManifestBackedSequenceContainerId(normalized))
        {
            return null;
        }

        return await DetailSequenceReadRepository.FindHydratedExpectedTotalAsync(conn, normalized, ct);
    }

    private static int? AuthoritativeManifestTotal(SeriesManifestViewDto? manifest)
    {
        if (manifest?.ExpectedTotal is not > 0
            || string.Equals(manifest.ExpectedTotalSource, "wikidata-manifest-rows", StringComparison.OrdinalIgnoreCase)
            || manifest.ExpectedTotalConfidence is < 0.8)
        {
            return null;
        }

        return manifest.ExpectedTotal;
    }

    private static bool HasSequencePositionEvidence(SequenceItemViewModel item)
        => item.PositionNumber.HasValue
           || !string.IsNullOrWhiteSpace(item.PositionLabel)
           || !string.IsNullOrWhiteSpace(item.PositionText);

    private static bool IsUnpositionedSelfNamedSequence(
        IReadOnlyList<SequenceItemViewModel> items,
        string containerTitle,
        string workTitle,
        string? containerId,
        string? sourceContainerId)
    {
        if (items.Count > 1
            || items.Any(HasSequencePositionEvidence)
            || IsManifestBackedSequenceContainerId(containerId)
            || IsManifestBackedSequenceContainerId(sourceContainerId))
        {
            return false;
        }

        return string.Equals(
            NormalizeSeriesTitle(containerTitle),
            NormalizeSeriesTitle(workTitle),
            StringComparison.OrdinalIgnoreCase);
    }

}
