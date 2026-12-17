using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using MediaEngine.Application.Display;
using MediaEngine.Application.Playback;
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
using static MediaEngine.Application.Details.Internals.DetailPresentationPolicy;
using SeriesManifestItemDto = MediaEngine.Domain.Models.SeriesManifestItemDto;
using SeriesManifestViewDto = MediaEngine.Domain.Models.SeriesManifestViewDto;

namespace MediaEngine.Application.Details.Internals;

internal sealed partial class DetailCompositionOrchestrator
{
    private bool HideLogo(params Guid?[] owners)
    {
        using var connection = _db.CreateConnection();
        return owners.OfType<Guid>().Where(id => id != Guid.Empty).Distinct()
            .Any(id => MediaEngine.Storage.Artwork.ArtworkAssetRepository.LogoHidden(connection, id));
    }

    private async Task<IReadOnlyList<CollectionWorkSummary>> LoadCollectionWorksAsync(
        Guid collectionId,
        Guid? rootWorkId,
        CancellationToken ct,
        IReadOnlyList<Guid>? resolvedWorkIds = null,
        Guid? profileId = null,
        IReadOnlyList<Guid>? authorizedAssetIds = null)
    {
        if (authorizedAssetIds is { Count: 0 })
        {
            return [];
        }

        using var conn = _db.CreateConnection();
        var rawRows = DetailCollectionReadRepository.QueryCollectionWorkRows(conn, collectionId, rootWorkId, profileId ?? DefaultOwnerUserId, resolvedWorkIds, authorizedAssetIds, ct);
        var works = rawRows.Select(row => new CollectionWorkSummary(
            StringValue(row.Id) ?? string.Empty,
            StringValue(row.MediaType) ?? string.Empty,
            IntValue(row.Ordinal),
            StringHelpers.FirstNonBlankOr(string.Empty,
                ResolveDisplayTitleOverride(
                    (string?)StringValue(row.WorkDisplayOverridesJson),
                    InferMediaItemEntityType(StringValue(row.MediaType) ?? string.Empty, StringValue(row.Episode))),
                StringValue(row.Title),
                "Untitled"),
            StringValue(row.Description),
            StringValue(row.Season),
            StringValue(row.Episode),
            StringValue(row.TrackNumber),
            IntValue(row.DiscNumber),
            StringValue(row.Duration),
            StringValue(row.Year),
            StringValue(row.Artist),
            IsTruthy(StringValue(row.Explicit)),
            StringValue(row.Quality),
            DoubleValue(row.ProgressPercent),
            IsTruthy(StringValue(row.HasAsset)),
            StringValue(row.Ownership),
            IsTruthy(StringValue(row.IsCatalogOnly)),
            ResolveOwnedCollectionCoverUrl(
                StringValue(row.ArtworkUrl),
                StringValue(row.AssetId),
                StringValue(row.CoverState)),
            ResolveCollectionArtworkUrl(StringValue(row.BackgroundUrl), StringValue(row.AssetId), "background", StringValue(row.BackgroundState)),
            StringValue(row.AssetId))
        {
            LastAccessed = StringValue(row.LastAccessed),
            PositionSeconds = SavedPlaybackTiming.Read((string?)StringValue(row.SavedPlaybackTiming)).PositionSeconds,
            DurationSeconds = SavedPlaybackTiming.Read((string?)StringValue(row.SavedPlaybackTiming)).DurationSeconds,
            // The Work's own number in this Series (its stored pair) first, then today's chain.
            FormatWorkKey = StringValue(row.FormatWorkKey),
            OrdinalSort = SeriesPositionPairs.SortValueOf(StringValue(row.SeriesPlacementPosition)) ?? DoubleValue(row.OrdinalSort),
            RetailSeriesPosition = StringValue(row.SeriesPlacementPosition) ?? StringValue(row.SeriesPosition),
            SectionKey = StringValue(row.SectionKey),
            SectionTitle = StringValue(row.SectionTitle),
            SectionOrdinal = IntValue(row.SectionOrdinal),
            SectionParentTitle = StringValue(row.SectionParentTitle),
        }).ToList();

        // Dynamic collections can include an owned work before its edition and
        // asset rows have been linked into this query. The canonical work detail
        // still knows the correct title and provider artwork, so use that same
        // presentation instead of emitting a misleading generated placeholder.
        for (var index = 0; index < works.Count; index++)
        {
            var work = works[index];
            if (!string.IsNullOrWhiteSpace(work.ArtworkUrl)
                || !Guid.TryParse(work.Id, out var workId))
            {
                continue;
            }

            var detail = await _libraryItems.GetDetailAsync(workId, ct);
            if (detail is null)
            {
                continue;
            }

            var artworkFallback = await LoadWorkArtworkFallbackAsync(workId, ct);
            var workValues = await LoadWorkCanonicalMapAsync(workId, detail, ct);
            var managedArtworkUrl = await _reader.LoadManagedWorkCoverUrlAsync(
                workId,
                InferWorkEntityType(detail.MediaType, detail),
                StringHelpers.FirstNonBlankOr(string.Empty,
                    detail.CoverUrl,
                    GetValue(workValues, "cover_url"),
                    GetValue(workValues, "cover"),
                    GetValue(workValues, "poster_url"),
                    GetValue(workValues, "poster"),
                    artworkFallback.CoverUrl,
                    artworkFallback.SquareUrl),
                ct);
            works[index] = work with
            {
                Title = StringHelpers.FirstNonBlankOr(string.Empty, detail.Title, work.Title) ?? work.Title,
                Description = StringHelpers.FirstNonBlankOr(string.Empty, work.Description, detail.Description),
                Year = StringHelpers.FirstNonBlankOr(string.Empty, work.Year, detail.Year),
                ArtworkUrl = StringHelpers.FirstNonBlankOr(string.Empty,
                    managedArtworkUrl,
                    artworkFallback.CoverUrl,
                    artworkFallback.SquareUrl),
            };
        }

        if (resolvedWorkIds is not { Count: > 0 })
        {
            return works;
        }

        var resolvedOrder = resolvedWorkIds
            .Select((id, index) => (id, index))
            .ToDictionary(item => item.id.ToString("D"), item => item.index, StringComparer.OrdinalIgnoreCase);
        return works
            .Select(work => resolvedOrder.ContainsKey(work.Id)
                ? work with { HasAsset = true, IsCatalogOnly = false, Ownership = "Owned" }
                : work)
            .OrderBy(work => resolvedOrder.TryGetValue(work.Id, out var index) ? index : int.MaxValue)
            .ToList();
    }

    internal async Task<Dictionary<string, string>> LoadWorkDisplayOverridesAsync(Guid workId, CancellationToken ct)
    {
        using var conn = _db.CreateConnection();
        var json = await DetailWorkReadRepository.FindWorkDisplayOverridesAsync(conn, workId, ct);

        return ParseDisplayOverrides(json);
    }

    internal static Dictionary<string, string> ParseDisplayOverrides(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            return parsed is null
                ? new(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(parsed, StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static string? ResolveDisplayTitleOverride(string? json, DetailEntityType entityType) =>
        ResolveDisplayTitleOverride(ParseDisplayOverrides(json), entityType);

    private static string? ResolveDisplayTitleOverride(IReadOnlyDictionary<string, string> overrides, DetailEntityType entityType)
    {
        _ = entityType;
        return overrides.TryGetValue("title", out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : null;
    }

    private async Task<Dictionary<string, string>> LoadCanonicalMapAsync(Guid entityId, CancellationToken ct)
    {
        using var conn = _db.CreateConnection();
        var entityIdBlob = GuidSql.ToBlob(entityId);
        var rows = await DetailWorkReadRepository.QueryCanonicalPairsAsync(conn, entityIdBlob, ct);
        var arrayRows = await DetailWorkReadRepository.QueryCanonicalArrayPairsAsync(conn, entityIdBlob, ct);
        return BuildCanonicalMap(rows, arrayRows);
    }

    /// <summary>
    /// Scalar rows win by first-seen key; multi-valued rows (already ordered by key, ordinal) replace the
    /// scalar entry as one packed value. Shared by the single-entity and batched readers so both agree.
    /// </summary>
    private static Dictionary<string, string> BuildCanonicalMap(
        IEnumerable<CanonicalPair> scalarRows,
        IEnumerable<CanonicalPair> arrayRows)
    {
        var values = scalarRows.GroupBy(r => r.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Value, StringComparer.OrdinalIgnoreCase);
        foreach (var group in arrayRows.GroupBy(row => row.Key, StringComparer.OrdinalIgnoreCase))
        {
            values[group.Key] = string.Join('|', group.Select(row => row.Value).Where(value => !string.IsNullOrWhiteSpace(value)));
        }

        return values;
    }

    private async Task<Dictionary<string, string>> LoadWorkCanonicalMapAsync(
        Guid workId,
        LibraryItemDetail detail,
        CancellationToken ct,
        IReadOnlyList<Guid>? authorizedAssetIds = null)
    {
        var values = await LoadWorkAndAssetCanonicalMapAsync(workId, ct, authorizedAssetIds);
        foreach (var canonical in detail.CanonicalValues)
        {
            // Repository detail values are edition/asset-oriented. They fill gaps,
            // but must not replace the shared work identity loaded above.
            values.TryAdd(canonical.Key, canonical.Value);
        }

        return values;
    }

    internal async Task<Dictionary<string, string>> LoadWorkAndAssetCanonicalMapAsync(
        Guid workId,
        CancellationToken ct,
        IReadOnlyList<Guid>? authorizedAssetIds = null)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var conn = _db.CreateConnection();
        var assetIds = await DetailWorkReadRepository.QueryWorkAssetIdsAsync(conn, workId, authorizedAssetIds, ct);
        foreach (var assetId in assetIds.Distinct())
        {
            foreach (var (key, value) in await LoadCanonicalMapAsync(assetId, ct))
            {
                values.TryAdd(key, value);
            }

            await AddTechnicalClaimFallbacksAsync(conn, assetId, values, ct);
        }

        var editionSubtitle = await DetailWorkReadRepository.FindEditionSubtitleAsync(conn, workId, ct);
        if (!string.IsNullOrWhiteSpace(editionSubtitle))
        {
            values[$"edition_{MetadataFieldConstants.Subtitle}"] = editionSubtitle;
        }

        foreach (var (key, value) in await LoadCanonicalMapAsync(workId, ct))
        {
            values[key] = value;
        }
        await AddTechnicalClaimFallbacksAsync(conn, workId, values, ct);

        return values;
    }

    private static async Task AddTechnicalClaimFallbacksAsync(
        System.Data.IDbConnection conn,
        Guid entityId,
        IDictionary<string, string> values,
        CancellationToken ct)
    {
        var rows = await DetailWorkReadRepository.QueryTechnicalClaimPairsAsync(conn, entityId, ct);
        ApplyTechnicalClaimFallbacks(rows, values);
    }

    /// <summary>
    /// Fills gaps from provider claims (ordered best first): durations only when missing, genres merged.
    /// Shared by the single-entity and batched readers so both agree.
    /// </summary>
    private static void ApplyTechnicalClaimFallbacks(IEnumerable<CanonicalPair> rows, IDictionary<string, string> values)
    {
        foreach (var row in rows)
        {
            if (!string.Equals(row.Key, MetadataFieldConstants.Genre, StringComparison.OrdinalIgnoreCase))
            {
                values.TryAdd(row.Key, row.Value);
                continue;
            }

            values.TryGetValue(MetadataFieldConstants.Genre, out var existingGenres);
            var genres = SplitMetadataValues(existingGenres)
                .Concat(SplitMetadataValues(row.Value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (genres.Count > 0)
            {
                values[MetadataFieldConstants.Genre] = string.Join('|', genres);
            }
        }
    }

    private sealed record ChosenCollectionPictures(string? Cover, string? Background, string? Logo);

    // The cover, background and logo chosen for a collection itself (a Series or a curated collection), or null when none is chosen.
    private async Task<ChosenCollectionPictures?> LoadChosenCollectionPicturesAsync(Guid collectionId, CancellationToken ct)
    {
        using var conn = _db.CreateConnection();
        var chosen = (await DetailCollectionReadRepository.QueryChosenCollectionPicturesAsync(conn, collectionId, ct)).ToList();
        string? UrlFor(string role) => chosen.FirstOrDefault(row => row.Role == role) is { } picture
            ? $"/api/v1/display/artwork/assets/{picture.AssetId:D}/content"
            : null;
        var cover = UrlFor("Primary");
        var background = UrlFor("Background");
        var logo = UrlFor("Logo");
        return cover is null && background is null && logo is null ? null : new ChosenCollectionPictures(cover, background, logo);
    }

    private async Task<Guid?> LoadCollectionRootWorkIdAsync(
        Guid collectionId,
        bool requireRootWithChildren,
        CancellationToken ct)
    {
        using var conn = _db.CreateConnection();
        var rootValue = await DetailCollectionReadRepository.FindCollectionRootWorkIdAsync(conn, collectionId, requireRootWithChildren, ct);

        var rootId = StringValue(rootValue);
        return Guid.TryParse(rootId, out var rootGuid) ? rootGuid : null;
    }

    private static Dictionary<string, string> MergeCanonicalMaps(
        IReadOnlyDictionary<string, string> primary,
        IReadOnlyDictionary<string, string> fallback)
    {
        var merged = new Dictionary<string, string>(fallback, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in primary)
        {
            merged[key] = value;
        }

        return merged;
    }

    private static DescriptionSelection ResolveLongDescription(
        LibraryItemDetail detail,
        IReadOnlyDictionary<string, string> canonicalValues,
        DetailEntityType entityType)
    {
        if (entityType == DetailEntityType.TvEpisode)
        {
            return FirstSelectedText(
                (MetadataFieldConstants.EpisodeDescription, GetValue(canonicalValues, MetadataFieldConstants.EpisodeDescription)));
        }

        if (entityType == DetailEntityType.ComicIssue)
        {
            var issueDescription = FirstSelectedText(
                (MetadataFieldConstants.IssueDescription, GetValue(canonicalValues, MetadataFieldConstants.IssueDescription)),
                ("issue_overview", GetValue(canonicalValues, "issue_overview")));
            if (!string.IsNullOrWhiteSpace(issueDescription.Text))
            {
                return issueDescription;
            }

            return new DescriptionSelection(
                BuildComicIssueFallbackDescription(detail, canonicalValues),
                SourceKey: null,
                IsGeneratedFallback: true);
        }

        return FirstSelectedText(
            (MetadataFieldConstants.Description, GetValue(canonicalValues, MetadataFieldConstants.Description)),
            ("overview", GetValue(canonicalValues, "overview")),
            ("plot_summary", GetValue(canonicalValues, "plot_summary")),
            (MetadataFieldConstants.Description, detail.Description));
    }

    private static DescriptionSelection FirstSelectedText(params (string Key, string? Text)[] values)
    {
        foreach (var (key, text) in values)
        {
            var normalized = FirstText(text);
            if (!string.IsNullOrWhiteSpace(normalized))
            {
                return new DescriptionSelection(normalized, key, IsGeneratedFallback: false);
            }
        }

        return new DescriptionSelection(null, null, IsGeneratedFallback: false);
    }

    private static string? BuildComicIssueFallbackDescription(
        LibraryItemDetail detail,
        IReadOnlyDictionary<string, string> values)
    {
        var issueNumber = StringHelpers.FirstNonBlankOr(string.Empty,
            GetValue(values, MetadataFieldConstants.IssueNumber),
            detail.SeriesPosition,
            GetValue(values, MetadataFieldConstants.SeriesPosition));
        var series = StringHelpers.FirstNonBlankOr(string.Empty, detail.Series, GetValue(values, MetadataFieldConstants.Series));

        if (!string.IsNullOrWhiteSpace(issueNumber) && !string.IsNullOrWhiteSpace(series))
        {
            return $"{FormatIssue(issueNumber)} in {series}";
        }

        return StringHelpers.FirstNonBlankOr(string.Empty, FormatIssue(issueNumber), string.IsNullOrWhiteSpace(series) ? null : $"Issue in {series}");
    }

    private static string? BuildHeroSummary(IReadOnlyDictionary<string, string> canonicalValues)
        => NormalizeHeroSummary(StringHelpers.FirstNonBlankOr(string.Empty,
            GetValue(canonicalValues, MetadataFieldConstants.ShortDescription),
            GetValue(canonicalValues, "tldr")));

    private static SecondaryTitleSelection ResolveSecondaryTitleText(
        DetailEntityType entityType,
        IReadOnlyDictionary<string, string> canonicalValues,
        string? explicitTagline,
        string? explicitSubtitle,
        string? longDescription)
    {
        string? semanticText = entityType switch
        {
            DetailEntityType.Movie or DetailEntityType.TvShow => explicitTagline,
            DetailEntityType.Book or DetailEntityType.ComicIssue or DetailEntityType.Work => explicitSubtitle,
            DetailEntityType.Audiobook => StringHelpers.FirstNonBlank(
                GetValue(canonicalValues, $"edition_{MetadataFieldConstants.Subtitle}"),
                explicitSubtitle),
            _ => null,
        };
        if (!string.IsNullOrWhiteSpace(semanticText))
        {
            var kind = entityType is DetailEntityType.Movie or DetailEntityType.TvShow ? "tagline" : "subtitle";
            return new SecondaryTitleSelection(semanticText.Trim(), kind, HasMore: false);
        }

        // Music albums and TV episodes have no tagline or subtitle, and no description stands in for one.
        if (entityType is DetailEntityType.MusicAlbum or DetailEntityType.TvEpisode)
        {
            return new SecondaryTitleSelection(null, null, HasMore: false);
        }

        var shortDescription = NormalizeHeroSummary(StringHelpers.FirstNonBlankOr(string.Empty,
            GetValue(canonicalValues, MetadataFieldConstants.ShortDescription),
            GetValue(canonicalValues, "tldr")));
        if (!string.IsNullOrWhiteSpace(shortDescription))
        {
            return new SecondaryTitleSelection(
                shortDescription,
                MetadataFieldConstants.ShortDescription,
                HasMore: !string.IsNullOrWhiteSpace(longDescription)
                    && !string.Equals(shortDescription, longDescription, StringComparison.OrdinalIgnoreCase));
        }

        if (string.IsNullOrWhiteSpace(longDescription))
        {
            return new SecondaryTitleSelection(null, null, HasMore: false);
        }

        const int maximumLength = 240;
        var normalized = longDescription.Trim();
        if (normalized.Length <= maximumLength)
        {
            return new SecondaryTitleSelection(normalized, MetadataFieldConstants.Description, HasMore: false);
        }

        var cut = normalized[..maximumLength];
        var wordEnd = cut.LastIndexOf(' ');
        return new SecondaryTitleSelection(
            $"{cut[..Math.Max(wordEnd, 1)].TrimEnd()}…",
            MetadataFieldConstants.Description,
            HasMore: true);
    }

    private sealed record SecondaryTitleSelection(string? Text, string? Kind, bool HasMore);

    private async Task<IReadOnlyList<ExternalSourceLinkViewModel>> WithArtworkCreditAsync(
        Guid? owner, IReadOnlyList<ExternalSourceLinkViewModel> links, CancellationToken ct)
    {
        if (!owner.HasValue || owner == Guid.Empty)
        {
            return links;
        }

        var images = await _entityAssets.GetByEntityAsync(owner.Value.ToString("D"), null, ct);
        var roles = images.Where(a => a.IsPreferred && a.SourceProvider == "fanart_tv"
                && a.AssetTypeValue is "Logo" or "Background")
            .Select(a => a.AssetTypeValue.ToLowerInvariant()).Distinct().Order().ToArray();
        if (roles.Length == 0)
        {
            return links;
        }

        return [.. links, new ExternalSourceLinkViewModel
        {
            Key = "fanart_tv", SourceName = "Fanart.tv", Url = "https://fanart.tv/",
            Label = $"Fanart.tv ({string.Join(", ", roles)})",
        }];
    }

    private async Task<WorkArtworkFallback> LoadWorkArtworkFallbackAsync(Guid workId, CancellationToken ct)
    {
        using var conn = _db.CreateConnection();
        var row = await DetailWorkReadRepository.FindWorkArtworkFallbackRowAsync(conn, workId, ct);

        if (row is null)
        {
            return new WorkArtworkFallback();
        }

        var assetIdValue = StringValue(row.AssetId);
        if (!Guid.TryParse(assetIdValue, out Guid assetId))
        {
            return new WorkArtworkFallback();
        }

        return new WorkArtworkFallback
        {
            CoverUrl = DisplayArtworkUrlResolver.Resolve(StringValue(row.CoverUrl), assetId, "cover", StringValue(row.CoverState)),
            SquareUrl = DisplayArtworkUrlResolver.Resolve(StringValue(row.SquareUrl), assetId, "square", StringValue(row.SquareState)),
            BackgroundUrl = DisplayArtworkUrlResolver.Resolve(StringValue(row.BackgroundUrl), assetId, "background", StringValue(row.BackgroundState)),
            BannerUrl = DisplayArtworkUrlResolver.Resolve(StringValue(row.BannerUrl), assetId, "banner", StringValue(row.BannerState)),
        };
    }

}
