using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MediaEngine.Contracts.Review;
using MediaEngine.Domain;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Jobs;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Intelligence.Contracts;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Providers.Workers.Retail;

/// <summary>
/// How the provider attempts of one retail job are worded and retried: the search hints, the book retries and the configured hand-over between providers. Pure functions.
/// </summary>
internal static class RetailAttemptRules
{
    internal sealed record ProviderAttempt(
        PipelineProviderEntry Entry,
        Dictionary<string, string> Hints,
        bool AllowAcceptedTransition,
        string HintSource);

    internal const string IsbnRejectedHintSource = "isbn-rejected-retry";
    internal const string TitleAuthorRetryHintSource = "title-author-retry";

    internal static readonly System.Text.RegularExpressions.Regex SeriesNumberSuffix = new(
        @"\s*#\s*\d+(?:\.\d+)?\s*$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// The words a book search is made from. Tags often carry a position inside the text ("3.5 - The Churn" as the title, "The Lord of the
    /// Rings #0" as the series), and that position makes a store lean on the wrong book. The leading number and a trailing "#n" on the series
    /// are dropped here; the file's own hints are left as they are for everything after the search.
    /// </summary>
    internal static Dictionary<string, string> BuildSearchHints(MediaType mediaType, IReadOnlyDictionary<string, string> hints)
    {
        var search = new Dictionary<string, string>(hints, StringComparer.OrdinalIgnoreCase);
        if (mediaType is not (MediaType.Books or MediaType.Audiobooks))
        {
            return search;
        }

        if (search.TryGetValue(MetadataFieldConstants.Title, out var title) && !string.IsNullOrWhiteSpace(title))
        {
            var cleaned = LeadingNumberTitleCleaner.Strip(title, out _);
            if (!string.IsNullOrWhiteSpace(cleaned))
            {
                search[MetadataFieldConstants.Title] = cleaned;
            }
        }

        if (search.TryGetValue(MetadataFieldConstants.Series, out var series) && !string.IsNullOrWhiteSpace(series))
        {
            var cleaned = SeriesNumberSuffix.Replace(series, string.Empty).Trim();
            if (cleaned.Length > 0)
            {
                search[MetadataFieldConstants.Series] = cleaned;
            }
            else
            {
                search.Remove(MetadataFieldConstants.Series);
            }
        }

        return search;
    }

    /// <summary>
    /// The last search of a book that was not accepted: the title and author (with the language and year, which tell editions apart), with no series, ISBN or other hint that may be pointing
    /// at the wrong book. Null when that would repeat the search just made, or when this attempt already was a retry.
    /// </summary>
    internal static Dictionary<string, string>? BuildTitleAuthorRetryHints(
        MediaType mediaType, string hintSource, IReadOnlyDictionary<string, string> attemptHints, string outcome)
    {
        if (mediaType is not (MediaType.Books or MediaType.Audiobooks)
            || outcome == "AutoAccepted"
            || string.Equals(hintSource, TitleAuthorRetryHintSource, StringComparison.Ordinal)
            || !attemptHints.TryGetValue(MetadataFieldConstants.Title, out var title) || string.IsNullOrWhiteSpace(title)
            || !attemptHints.TryGetValue(MetadataFieldConstants.Author, out var author) || string.IsNullOrWhiteSpace(author))
        {
            return null;
        }

        var retry = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [MetadataFieldConstants.Title] = title,
            [MetadataFieldConstants.Author] = author,
        };
        // The language and the year stay: they tell editions of the same book apart, and dropping them would loosen what is accepted.
        foreach (var key in new[] { MetadataFieldConstants.Language, MetadataFieldConstants.Year, "date" })
        {
            if (attemptHints.TryGetValue(key, out var kept) && !string.IsNullOrWhiteSpace(kept))
            {
                retry[key] = kept;
            }
        }

        var repeats = attemptHints.Count == retry.Count
            && retry.All(pair => attemptHints.TryGetValue(pair.Key, out var value) && string.Equals(value, pair.Value, StringComparison.Ordinal));
        return repeats ? null : retry;
    }

    /// <summary>
    /// True when a book lookup that used the file's ISBN was rejected, so the same provider
    /// should be asked again without the ISBN. Never retries a retry.
    /// </summary>
    internal static bool ShouldRetryWithoutIsbn(MediaType mediaType, string hintSource, bool hasIsbn, string outcome) =>
        mediaType is MediaType.Books or MediaType.Audiobooks
        && hasIsbn
        && !string.Equals(hintSource, IsbnRejectedHintSource, StringComparison.Ordinal)
        && outcome is "Rejected";

    internal static bool ShouldRetryWithoutIsbn(MediaType mediaType, ProviderAttempt attempt, string outcome) =>
        ShouldRetryWithoutIsbn(
            mediaType,
            attempt.HintSource,
            attempt.Hints.TryGetValue(BridgeIdKeys.Isbn, out var isbn) && !string.IsNullOrWhiteSpace(isbn),
            outcome);

    internal static bool TransitionMatches(string configuredOutcome, bool fallbackIdentityAccepted) =>
        configuredOutcome.ToLowerInvariant() switch
        {
            "accepted" => true,
            "identity-fallback-accepted" => fallbackIdentityAccepted,
            _ => false
        };

    internal static Dictionary<string, string> BuildTransitionHints(
        IReadOnlyDictionary<string, string> currentHints,
        IReadOnlyList<ProviderClaim> acceptedClaims,
        IReadOnlyCollection<string> configuredFields)
    {
        var merged = new Dictionary<string, string>(currentHints, StringComparer.OrdinalIgnoreCase);
        var allowed = configuredFields.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var claim in acceptedClaims)
        {
            if (!allowed.Contains(claim.Key) || string.IsNullOrWhiteSpace(claim.Value))
            {
                continue;
            }

            merged[claim.Key] = TextEncodingRepair.RepairMojibake(claim.Value.Trim());
        }

        return merged;
    }
}
