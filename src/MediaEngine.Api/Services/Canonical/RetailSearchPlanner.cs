using MediaEngine.Domain;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Enums;

using static MediaEngine.Api.Services.Canonical.CanonicalTargetPolicies;

namespace MediaEngine.Api.Services.Canonical;

/// <summary>
/// What a retail search is told about the item being matched: the title, creator and year to compare with, and the search fields that
/// say what is being looked for (a track, an album, a run). Moved out of <c>ItemCanonicalEndpoints</c> unchanged (health pass WP19 file 3).
/// </summary>
internal static class RetailSearchPlanner
{
    internal sealed record RetailSearchContext(
        string? LocalTitle,
        string? LocalAuthor,
        string? LocalYear,
        IReadOnlyDictionary<string, string>? FileHints,
        IReadOnlyDictionary<string, string>? SearchFields);

    internal static RetailSearchContext BuildRetailSearchContext(
        CanonicalTargetPolicy policy,
        IReadOnlyDictionary<string, string> draftFields,
        string? queryOverride,
        string? fallbackTitle,
        string? fallbackAuthor,
        string? fallbackYear)
    {
        var fields = BuildRetailScopeFields(policy, draftFields);
        var title = !string.IsNullOrWhiteSpace(queryOverride) && IsContainerIdentityPolicy(policy)
            ? queryOverride.Trim()
            : ResolveRetailScopeTitle(policy, fields,
                IsContainerIdentityPolicy(policy) ? null : fallbackTitle);
        // A child creator or release year is not evidence about its parent.
        // Container fields must be supplied by that container's editor scope;
        // otherwise score only the identity that is actually known.
        var author = ResolveRetailScopeAuthor(
            policy,
            fields,
            IsContainerIdentityPolicy(policy) ? null : fallbackAuthor);
        var year = fields.GetValueOrDefault(MetadataFieldConstants.Year)
            ?? (IsContainerIdentityPolicy(policy) ? null : fallbackYear);

        // The scoring service uses title for every media type except TV
        // episodes. Add the scoped title explicitly so an album or series
        // candidate is compared to its container identity even when the draft
        // only carried `album`, `series`, or `show_name`.
        if (!string.IsNullOrWhiteSpace(title)
            && policy.TargetFieldGroup != "show_episode")
        {
            fields[MetadataFieldConstants.Title] = title;
        }

        return new RetailSearchContext(
            title,
            author,
            year,
            fields.Count == 0 ? null : fields,
            BuildRetailSearchFields(policy, fields, queryOverride));
    }

    // Identifiers the Match tab typed for a direct lookup ride along as search fields, so the provider's own id strategy can run.
    internal static IReadOnlyDictionary<string, string>? MergeLookupFields(
        IReadOnlyDictionary<string, string>? fields, IReadOnlyDictionary<string, string>? lookup)
    {
        if (lookup is not { Count: > 0 })
        {
            return fields;
        }

        var merged = new Dictionary<string, string>(fields ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in lookup)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                merged[key] = value;
            }
        }

        return merged;
    }

    internal static IReadOnlyDictionary<string, string>? BuildRetailSearchFields(
        CanonicalTargetPolicy policy, IReadOnlyDictionary<string, string> draftFields, string? queryOverride)
    {
        if (policy.MediaType == MediaType.Comics.ToString() && policy.TargetFieldGroup == "series")
        {
            var series = !string.IsNullOrWhiteSpace(queryOverride)
                ? queryOverride.Trim()
                : draftFields.GetValueOrDefault(MetadataFieldConstants.Series);
            if (string.IsNullOrWhiteSpace(series))
            {
                return null;
            }
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [MetadataFieldConstants.Series] = series,
                ["container_search"] = "true",
            };
        }
        if (policy.MediaType == MediaType.Music.ToString())
        {
            return BuildMusicRetailSearchFields(policy, draftFields, queryOverride);
        }
        if (!string.IsNullOrWhiteSpace(queryOverride) || draftFields.Count == 0)
        {
            return null;
        }
        return BuildRetailScopeFields(policy, draftFields);
    }

    /// <summary>
    /// A music search says what it is looking for (a track, an album) so each provider runs the search that fits: MusicBrainz looks up
    /// recordings for a track and releases for an album, Apple asks for songs or albums. Without this a typed query carried only a
    /// title, which MusicBrainz's recording searches (they need an artist or album too) could not use, and it was missing from the
    /// results (bug F50).
    /// </summary>
    private static IReadOnlyDictionary<string, string>? BuildMusicRetailSearchFields(
        CanonicalTargetPolicy policy, IReadOnlyDictionary<string, string> draftFields, string? queryOverride)
    {
        var scope = policy.TargetFieldGroup;
        if (scope is not ("track" or "album"))
        {
            return string.IsNullOrWhiteSpace(queryOverride) && draftFields.Count > 0 ? BuildRetailScopeFields(policy, draftFields) : null;
        }

        var fields = string.IsNullOrWhiteSpace(queryOverride)
            ? BuildRetailScopeFields(policy, draftFields)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(queryOverride))
        {
            var typed = queryOverride.Trim();
            fields[MetadataFieldConstants.Title] = typed;
            if (scope == "album")
            {
                fields[MetadataFieldConstants.Album] = typed;
            }
        }

        fields[MusicSearchScopeKey] = scope;
        return fields;
    }

    /// <summary>The search-field key that tells a provider whether a music search is for a track or an album.</summary>
    internal const string MusicSearchScopeKey = "search_scope";

    private static Dictionary<string, string> BuildRetailScopeFields(
        CanonicalTargetPolicy policy,
        IReadOnlyDictionary<string, string> draftFields)
    {
        var allowedKeys = policy.TargetFieldGroup switch
        {
            // Parent searches must not carry child ordinals or child titles to
            // a provider. Several providers treat those as an episode/track
            // lookup, even when the visible query is a show or album name.
            "show" => new[] { MetadataFieldConstants.ShowName, MetadataFieldConstants.Year, MetadataFieldConstants.Network },
            "album" => new[] { MetadataFieldConstants.Album, MetadataFieldConstants.Artist, "album_artist", MetadataFieldConstants.Year },
            "series" => new[] { MetadataFieldConstants.Series, MetadataFieldConstants.Author, MetadataFieldConstants.Artist, MetadataFieldConstants.Year },
            "artist" => new[] { MetadataFieldConstants.Artist },
            "narrator" => new[] { MetadataFieldConstants.Narrator, MetadataFieldConstants.Author },
            _ => null,
        };

        var scoped = allowedKeys is null
            ? new Dictionary<string, string>(draftFields, StringComparer.OrdinalIgnoreCase)
            : draftFields
                .Where(pair => allowedKeys.Contains(pair.Key, StringComparer.OrdinalIgnoreCase))
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);

        return scoped;
    }

    private static string? ResolveRetailScopeTitle(
        CanonicalTargetPolicy policy,
        IReadOnlyDictionary<string, string> fields,
        string? fallbackTitle) => policy.TargetFieldGroup switch
        {
            "show" => fields.GetValueOrDefault(MetadataFieldConstants.ShowName) ?? fallbackTitle,
            "album" => fields.GetValueOrDefault(MetadataFieldConstants.Album) ?? fallbackTitle,
            "series" => fields.GetValueOrDefault(MetadataFieldConstants.Series) ?? fallbackTitle,
            "artist" => fields.GetValueOrDefault(MetadataFieldConstants.Artist) ?? fallbackTitle,
            "narrator" => fields.GetValueOrDefault(MetadataFieldConstants.Narrator) ?? fallbackTitle,
            "show_episode" => fields.GetValueOrDefault(MetadataFieldConstants.EpisodeTitle)
                              ?? fields.GetValueOrDefault(MetadataFieldConstants.Title)
                              ?? fallbackTitle,
            _ => fields.GetValueOrDefault(MetadataFieldConstants.Title) ?? fallbackTitle,
        };

    private static string? ResolveRetailScopeAuthor(
        CanonicalTargetPolicy policy,
        IReadOnlyDictionary<string, string> fields,
        string? fallbackAuthor) => policy.TargetFieldGroup switch
        {
            "album" or "track" or "artist" => fields.GetValueOrDefault(MetadataFieldConstants.Artist)
                                                   ?? fields.GetValueOrDefault("album_artist")
                                                   ?? fallbackAuthor,
            _ => fields.GetValueOrDefault(MetadataFieldConstants.Author) ?? fallbackAuthor,
        };
}
