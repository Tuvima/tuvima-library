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
using static MediaEngine.Providers.Workers.Retail.RetailAttemptRules;
using static MediaEngine.Providers.Workers.Retail.RetailCandidateRules;

namespace MediaEngine.Providers.Workers.Retail;

/// <summary>
/// Looks a film that found no movie match up in the TV catalogue, so a miniseries or web series can be offered to Needs Review.
/// </summary>
public sealed class MovieAsTvSuggester
{
    private readonly TmdbTvSuggestionService _tvSuggestions;
    private readonly RetailExecutionSettings _settings;

    public MovieAsTvSuggester(
        TmdbTvSuggestionService tvSuggestions,
        RetailExecutionSettings settings)
    {
        _tvSuggestions = tvSuggestions;
        _settings = settings;
    }

    /// <summary>
    /// Looks the film up in TMDB's TV catalogue. Returns <c>null</c> when TMDB is not enabled or has no
    /// key for this job, when no qualifying TV title exists, or when TMDB cannot be reached (the
    /// service logs a warning); the job then continues as an ordinary no-match.
    /// </summary>
    internal async Task<MovieTvSuggestionDto?> FindMovieAsTvSuggestionAsync(
        IReadOnlyDictionary<string, string> hints,
        string? title,
        PipelineExecutionSnapshot executionConfig,
        IReadOnlyCollection<string> enabledProviders,
        CancellationToken ct)
    {
        if (!enabledProviders.Contains("tmdb", StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        var tmdbConfig = executionConfig.Providers.FirstOrDefault(p =>
            string.Equals(p.Name, "tmdb", StringComparison.OrdinalIgnoreCase));
        var apiKey = !string.IsNullOrWhiteSpace(tmdbConfig?.HttpClient?.ApiKeyOverride)
            ? tmdbConfig!.HttpClient!.ApiKeyOverride
            : tmdbConfig?.HttpClient?.ApiKey;
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return null;
        }

        var (language, _, country) = _settings.GetConfiguredLocale();
        return await _tvSuggestions
            .FindAsync(title, RetailHints.GetYearHint(hints), apiKey, language, country, ct)
            .ConfigureAwait(false);
    }
}
