using MediaEngine.Domain;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Services;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Providers.Workers.WikidataBridge;

/// <summary>The hints a job is looked up by (title, author, year, series and the rest), read from the item's canonical values.</summary>
internal static class BridgeLookupHints
{
    internal static (
        string? TitleHint,
        string? AuthorHint,
        string? YearHint,
        string? AlbumHint,
        string? ArtistHint,
        string? SeriesHint,
        string? LanguageHint,
        int? SeasonNumber,
        int? EpisodeNumber,
        string? IssueNumber) BuildLookupHints(
        MediaType mediaType,
        IReadOnlyList<CanonicalValue> canonicals,
        Guid? parentScopeEntityId = null)
    {
        static string? GetCanonical(IReadOnlyList<CanonicalValue> values, string key)
        {
            var value = values.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase))?.Value;
            return value is null ? null : TextEncodingRepair.RepairMojibake(value);
        }

        static string? GetCanonicalForEntity(IReadOnlyList<CanonicalValue> values, Guid entityId, string key)
        {
            var value = values.FirstOrDefault(c =>
                    c.EntityId == entityId
                    && string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase))
                ?.Value;
            return value is null ? null : TextEncodingRepair.RepairMojibake(value);
        }

        static string? FirstValue(params string?[] values) =>
            values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();

        var titleHint = GetCanonical(canonicals, MetadataFieldConstants.Title);
        var authorHint = GetCanonical(canonicals, MetadataFieldConstants.Author);
        var yearHint = GetCanonical(canonicals, MetadataFieldConstants.Year);
        var languageHint = GetCanonical(canonicals, MetadataFieldConstants.Language);
        string? albumHint = null;
        string? artistHint = null;
        string? seriesHint = null;
        int? seasonNumber = null;
        int? episodeNumber = null;
        string? issueNumber = null;

        if (mediaType is MediaType.Books or MediaType.Audiobooks)
        {
            authorHint ??= GetCanonical(canonicals, MetadataFieldConstants.Artist);
            if (mediaType == MediaType.Audiobooks && titleHint is not null)
            {
                // The audiobook links to its book, so it is searched for by the book's title, without a leading number.
                titleHint = LeadingNumberTitleCleaner.Strip(titleHint, out _);
            }
            var album = GetCanonical(canonicals, MetadataFieldConstants.Album);
            if (mediaType == MediaType.Audiobooks && !string.IsNullOrWhiteSpace(album) && titleHint is not null)
            {
                // A retailer can append a series in parentheses to the embedded album title.
                // Keep disambiguators unless the file independently corroborates the base title.
                var suffix = titleHint.LastIndexOf(" (", StringComparison.Ordinal);
                if (suffix > 0 && titleHint.EndsWith(')')
                    && album.Equals(titleHint[..suffix], StringComparison.OrdinalIgnoreCase))
                {
                    titleHint = album;
                }

                if (album.Equals(titleHint, StringComparison.OrdinalIgnoreCase))
                {
                    album = null;
                }
            }

            seriesHint = GetCanonical(canonicals, MetadataFieldConstants.Series) ?? album;
        }
        else if (mediaType == MediaType.TV)
        {
            titleHint = GetCanonical(canonicals, MetadataFieldConstants.ShowName)
                ?? GetCanonical(canonicals, MetadataFieldConstants.Series)
                ?? titleHint;
            seasonNumber = TryParsePositiveOrdinal(GetCanonical(canonicals, MetadataFieldConstants.SeasonNumber));
            episodeNumber = TryParsePositiveOrdinal(GetCanonical(canonicals, MetadataFieldConstants.EpisodeNumber));
        }
        else if (mediaType == MediaType.Comics)
        {
            var parentTitle = parentScopeEntityId.HasValue
                ? GetCanonicalForEntity(canonicals, parentScopeEntityId.Value, MetadataFieldConstants.Title)
                : null;
            seriesHint = GetCanonical(canonicals, MetadataFieldConstants.Series)
                ?? parentTitle;
            issueNumber = FirstValue(
                GetCanonical(canonicals, "issue_number"),
                GetCanonical(canonicals, "issue"),
                GetCanonical(canonicals, MetadataFieldConstants.SeriesPosition));
            if (!string.IsNullOrWhiteSpace(seriesHint))
            {
                titleHint = seriesHint;
            }

            authorHint ??= GetCanonical(canonicals, "writer")
                ?? GetCanonical(canonicals, MetadataFieldConstants.Illustrator);
        }
        else if (mediaType == MediaType.Music)
        {
            albumHint = GetCanonical(canonicals, MetadataFieldConstants.Album);
            artistHint = GetCanonical(canonicals, MetadataFieldConstants.Artist)
                ?? GetCanonical(canonicals, "album_artist")
                ?? GetCanonical(canonicals, MetadataFieldConstants.Composer)
                ?? authorHint;
            authorHint ??= artistHint;
        }

        return (titleHint, authorHint, yearHint, albumHint, artistHint, seriesHint, languageHint, seasonNumber, episodeNumber, issueNumber);
    }

    /// <summary>
    /// Authors are stored as a list (the author is multi-valued), never as a single value, so the single-value read in
    /// <see cref="BuildLookupHints"/> finds none for books and audiobooks. The first listed author is read from the list instead;
    /// without it a book is looked up by title alone and a common title can match another author's book.
    /// </summary>
    internal static async Task<string?> ReadAuthorFromArraysAsync(
        ICanonicalValueArrayRepository? arrayRepo, ILogger logger,
        MediaType mediaType, Guid entityId, WorkLineage? lineage, CancellationToken ct)
    {
        if (arrayRepo is null || mediaType is not (MediaType.Books or MediaType.Audiobooks))
        {
            return null;
        }

        var ids = new List<Guid> { entityId };
        if (lineage is not null)
        {
            ids.Add(lineage.TargetForSelfScope);
            ids.Add(lineage.TargetForParentScope);
        }

        try
        {
            var all = await arrayRepo.GetAllByEntitiesAsync(ids.Where(id => id != Guid.Empty).Distinct().ToList(), ct)
                .ConfigureAwait(false);
            foreach (var id in ids)
            {
                if (all.TryGetValue(id, out var values)
                    && values.TryGetValue(MetadataFieldConstants.Author, out var authors)
                    && authors.OrderBy(entry => entry.Ordinal).Select(entry => entry.Value.Trim())
                        .FirstOrDefault(value => value.Length > 0) is { } author)
                {
                    return TextEncodingRepair.RepairMojibake(author);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Wikidata context: author list read failed for {EntityId}; searching without an author", entityId);
        }

        return null;
    }

    internal static string? ComicVolumeOf(IReadOnlyList<CanonicalValue> values, MediaType type, Guid? parent)
    {
        if (type != MediaType.Comics || parent is null)
        {
            return null;
        }

        var ids = values.Where(c => c.EntityId == parent && c.Key == BridgeIdKeys.ComicVineVolumeId
                && c.WinningProviderId == WellKnownProviders.ComicVine && !c.IsConflicted)
            .Select(c => c.Value.Trim()).Distinct().ToArray();
        return ids.Length == 1 && ids[0].Length > 0 && ids[0][0] != '0' && ids[0].All(char.IsAsciiDigit)
            ? "4050-" + ids[0] : null;
    }

    internal static string? ComicPublisherOf(
        IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, IReadOnlyList<CanonicalArrayEntry>>>? arrays,
        MediaType type, Guid? parent) =>
        type == MediaType.Comics && parent.HasValue && arrays is not null
            ? arrays.GetValueOrDefault(parent.Value)?.GetValueOrDefault("publisher")?.FirstOrDefault()?.Value : null;

    internal static string? AlbumCredit(
        IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, IReadOnlyList<CanonicalArrayEntry>>> arrays,
        Guid fileId, Guid? trackId, Guid? albumId)
    {
        // Album credits take precedence over a featured guest on a single recording.
        foreach (var key in new[] { "album_artist", MetadataFieldConstants.Artist })
        {
            foreach (var id in new Guid?[] { albumId, fileId, trackId })
            {
                if (id is not Guid entity || !arrays.TryGetValue(entity, out var values)
                    || !values.TryGetValue(key, out var credits))
                {
                    continue;
                }

                var first = credits.OrderBy(c => c.Ordinal).FirstOrDefault(c => !string.IsNullOrWhiteSpace(c.Value));
                if (first is not null)
                {
                    return TextEncodingRepair.RepairMojibake(first.Value.Trim());
                }
            }
        }
        return null;
    }

    internal static string? BuildBridgeYearHint(MediaType mediaType, string? seriesHint, string? yearHint)
        => mediaType == MediaType.Comics && !string.IsNullOrWhiteSpace(seriesHint)
            ? null
            : yearHint;

    private static int? TryParsePositiveOrdinal(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (int.TryParse(trimmed, out var parsed) && parsed >= 0)
        {
            return parsed;
        }

        var digits = new string(trimmed
            .SkipWhile(c => !char.IsDigit(c))
            .TakeWhile(char.IsDigit)
            .ToArray());

        return int.TryParse(digits, out parsed) && parsed >= 0
            ? parsed
            : null;
    }
}

