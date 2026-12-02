using MediaEngine.Api.Services;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Collections;
using MediaEngine.Contracts.Metadata;
using MediaEngine.Domain;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Services;
using MediaEngine.Providers.Workers;
using MediaEngine.Storage.Contracts;
using static MediaEngine.Api.Services.Metadata.EditorScopeRules;
using ArtworkEditorEnvelope = MediaEngine.Contracts.Metadata.ArtworkEditorDto;
using ArtworkSlotEnvelope = MediaEngine.Contracts.Metadata.ArtworkSlotDto;
using ArtworkVariantEnvelope = MediaEngine.Contracts.Metadata.ArtworkVariantDto;
using ProviderArtworkRefreshEnvelope = MediaEngine.Contracts.Metadata.ProviderArtworkRefreshDto;

namespace MediaEngine.Api.Services.Metadata;

/// <summary>
/// Searches the metadata providers for candidates: one named provider, or every provider that can handle the media type at once
/// with a ten second limit each. Moved out of <c>MetadataEndpoints.cs</c> unchanged (health pass WP19).
/// </summary>
internal sealed class MetadataProviderSearchService(
    IEnumerable<IExternalMetadataProvider> providers,
    IConfigurationLoader configLoader,
    ILoggerFactory loggerFactory)
{
    public async Task<MetadataOutcome<MetadataSearchResponse>> SearchAsync(MetadataSearchRequest request, CancellationToken ct)
    {
        var searchLogger = loggerFactory.CreateLogger("MetadataSearch");

        if (string.IsNullOrWhiteSpace(request.ProviderName))
        {
            return MetadataOutcome.BadRequest("provider_name is required.");
        }

        if (string.IsNullOrWhiteSpace(request.Query))
        {
            return MetadataOutcome.BadRequest("query is required.");
        }

        // Find the named provider.
        var provider = providers.FirstOrDefault(
            p => string.Equals(p.Name, request.ProviderName, StringComparison.OrdinalIgnoreCase));

        if (provider is null)
        {
            return MetadataOutcome.NotFound($"Provider '{request.ProviderName}' not found.");
        }

        // Parse media type.
        var mediaType = Domain.Enums.MediaType.Unknown;
        if (!string.IsNullOrEmpty(request.MediaType))
        {
            Enum.TryParse(request.MediaType, ignoreCase: true, out mediaType);
        }

        if (mediaType == Domain.Enums.MediaType.TV
            && !string.Equals(provider.Name, "tvdb", StringComparison.OrdinalIgnoreCase))
        {
            return MetadataOutcome.BadRequest("Television metadata search uses TheTVDB.");
        }

        searchLogger.LogInformation(
            "Search: provider={Provider}, mediaType={MediaType}, query={Query}",
            request.ProviderName, mediaType, request.Query);

        // Resolve base URL from provider config.
        var providerConfig = configLoader.LoadProvider(request.ProviderName);
        var baseUrl = providerConfig?.Endpoints.Values.FirstOrDefault() ?? string.Empty;

        // Build the lookup request using the search query as the title hint.
        var lookupRequest = new ProviderLookupRequest
        {
            EntityId = Guid.Empty,
            EntityType = EntityType.MediaAsset,
            MediaType = mediaType,
            Title = request.Query,
            BaseUrl = baseUrl,
        };

        var limit = Math.Clamp(request.Limit, 1, 50);
        var results = await provider.SearchAsync(lookupRequest, limit, ct);

        searchLogger.LogInformation(
            "Search complete: provider={Provider}, results={Count}",
            request.ProviderName, results.Count);

        var response = new MetadataSearchResponse
        {
            ProviderName = request.ProviderName,
            Query = request.Query,
            Results = results.Select(r => new MetadataSearchResultDto
            {
                Title = r.Title,
                Author = r.Author,
                Description = r.Description,
                Year = r.Year,
                ThumbnailUrl = r.ThumbnailUrl,
                ProviderItemId = r.ProviderItemId,
                Confidence = r.Confidence,
            }).ToList(),
        };

        return response;
    }

    public async Task<MetadataOutcome<FanOutSearchResponse>> FanOutSearchAsync(FanOutSearchRequest request, CancellationToken ct)
    {
        var searchLogger = loggerFactory.CreateLogger("MetadataFanOutSearch");

        if (string.IsNullOrWhiteSpace(request.Query))
        {
            return MetadataOutcome.BadRequest("query is required.");
        }

        var mediaType = Domain.Enums.MediaType.Unknown;
        if (!string.IsNullOrEmpty(request.MediaType))
        {
            Enum.TryParse(request.MediaType, ignoreCase: true, out mediaType);
        }

        var limit = Math.Clamp(request.MaxResultsPerProvider, 1, 25);
        var providerList = providers.ToList();

        // Filter providers
        var eligibleProviders = providerList
            .Where(p => p.CanHandle(mediaType))
            .Where(p => mediaType != Domain.Enums.MediaType.TV
                || string.Equals(p.Name, "tvdb", StringComparison.OrdinalIgnoreCase))
            .Where(p => string.IsNullOrEmpty(request.ProviderId)
                || string.Equals(p.ProviderId.ToString(), request.ProviderId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(p.Name, request.ProviderId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        searchLogger.LogInformation(
            "Fan-out search: query={Query}, mediaType={MediaType}, providers=[{Providers}]",
            request.Query, mediaType,
            string.Join(", ", eligibleProviders.Select(p => p.Name)));

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        // Run all provider searches concurrently with per-provider timeout.
        var tasks = eligibleProviders.Select(async provider =>
        {
            var provConfig = configLoader.LoadProvider(provider.Name);
            var baseUrl = provConfig?.Endpoints.Values.FirstOrDefault() ?? string.Empty;

            var lookupRequest = new ProviderLookupRequest
            {
                EntityId = Guid.Empty,
                EntityType = EntityType.MediaAsset,
                MediaType = mediaType,
                Title = request.Query,
                BaseUrl = baseUrl,
            };

            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(10));

                var results = await provider.SearchAsync(lookupRequest, limit, cts.Token);

                return new ProviderSearchResult
                {
                    ProviderId = provider.ProviderId.ToString(),
                    ProviderName = provider.Name,
                    Items = results.Select(r => new FanOutSearchResultItem
                    {
                        Title = r.Title,
                        Author = r.Author,
                        Description = r.Description,
                        Year = r.Year,
                        ThumbnailUrl = r.ThumbnailUrl,
                        ProviderItemId = r.ProviderItemId,
                        Confidence = r.Confidence,
                        ResultType = r.ResultType,
                        RawFields = BuildRawFields(r),
                    }).ToList(),
                };
            }
            catch (OperationCanceledException)
            {
                return new ProviderSearchResult
                {
                    ProviderId = provider.ProviderId.ToString(),
                    ProviderName = provider.Name,
                    Error = "Timeout (10s)",
                };
            }
            catch (Exception ex)
            {
                searchLogger.LogWarning(ex,
                    "Fan-out search: provider {Provider} failed", provider.Name);
                return new ProviderSearchResult
                {
                    ProviderId = provider.ProviderId.ToString(),
                    ProviderName = provider.Name,
                    Error = ex.Message,
                };
            }
        }).ToList();

        var providerResults = await Task.WhenAll(tasks);
        stopwatch.Stop();

        var response = new FanOutSearchResponse
        {
            Results = providerResults.ToList(),
            TotalProviders = eligibleProviders.Count,
            RespondedProviders = providerResults.Count(r => r.Error is null),
            ElapsedMs = stopwatch.Elapsed.TotalMilliseconds,
        };

        return response;
    }

    /// <summary>
    /// Builds a flat dictionary of all extracted fields from a search result item.
    /// Used by the fan-out search response to populate the diff grid.
    /// </summary>
    private static Dictionary<string, string> BuildRawFields(
        MediaEngine.Providers.Models.SearchResultItem item)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrEmpty(item.Title))
        {
            fields[MetadataFieldConstants.Title] = item.Title;
        }

        if (!string.IsNullOrEmpty(item.Author))
        {
            fields[MetadataFieldConstants.Author] = item.Author;
        }

        if (!string.IsNullOrEmpty(item.Description))
        {
            fields[MetadataFieldConstants.Description] = item.Description;
        }

        if (!string.IsNullOrEmpty(item.Year))
        {
            fields[MetadataFieldConstants.Year] = item.Year;
        }

        if (!string.IsNullOrEmpty(item.ThumbnailUrl))
        {
            fields[MetadataFieldConstants.Cover] = item.ThumbnailUrl;
        }

        if (!string.IsNullOrEmpty(item.ProviderItemId))
        {
            fields["provider_item_id"] = item.ProviderItemId;
        }

        if (item.ExtraFields is { Count: > 0 })
        {
            foreach (var (key, value) in item.ExtraFields)
            {
                if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(value))
                {
                    fields[key] = value;
                }
            }
        }

        return fields;
    }
}
