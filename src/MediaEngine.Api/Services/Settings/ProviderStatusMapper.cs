using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Providers.Models;
using FieldMappingResponse = MediaEngine.Contracts.Settings.FieldMappingDto;
using ProviderHealthRecord = MediaEngine.Domain.Entities.ProviderHealthRecord;
using ProviderStatusResponse = MediaEngine.Contracts.Settings.ProviderStatusDto;

namespace MediaEngine.Api.Services.Settings;

/// <summary>How a provider's configuration is shown in Settings: its display name, the media types it covers, its primary address and its status (with its keys left out).</summary>
internal static class ProviderStatusMapper
{
    // Fallback display names when a provider config file has no display_name field.
    // In practice all provider configs have display_name set explicitly; this map
    // is kept as a safety net and is derived from the same data in the config files.
    private static readonly IReadOnlyDictionary<string, string> _displayNames =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["apple_api"] = "Apple API",
            // audnexus removed - config file deleted as part of SPARQL cleanup
            ["wikidata"] = "Wikidata",
            ["wikidata_reconciliation"] = "Wikidata",
            ["local_filesystem"] = "Local Filesystem",
            ["tmdb"] = "TMDB",
            ["musicbrainz"] = "MusicBrainz",
        };

    // Maps provider name → key in manifest.ProviderEndpoints for the reachability probe.
    private static readonly IReadOnlyDictionary<string, string> _endpointKeys =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["apple_api"] = "apple_api",
            // audnexus removed - config file deleted as part of SPARQL cleanup
            ["wikidata"] = "wikidata_api",
            ["tmdb"] = "tmdb",
            ["musicbrainz"] = "musicbrainz",
        };

    /// <summary>Gets the primary base URL for a provider from its config endpoints.</summary>
    internal static string? GetBaseUrlForProvider(ProviderConfiguration config)
    {
        // Convention: config-driven adapters use "api" as the primary endpoint key.
        if (config.Endpoints.TryGetValue("api", out var apiUrl) && !string.IsNullOrWhiteSpace(apiUrl))
        {
            return apiUrl;
        }

        // Try the endpoint key matching the provider name (legacy convention).
        if (config.Endpoints.TryGetValue(config.Name, out var url) && !string.IsNullOrWhiteSpace(url))
        {
            return url;
        }

        // Try well-known endpoint keys from the legacy mapping.
        if (_endpointKeys.TryGetValue(config.Name, out var epKey)
            && config.Endpoints.TryGetValue(epKey, out var ep)
            && !string.IsNullOrWhiteSpace(ep))
        {
            return ep;
        }

        // Fallback: return the first endpoint URL.
        return config.Endpoints.Values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
    }

    /// <summary>Resolve display name: prefer config's DisplayName, then fallback map, then raw name.</summary>
    internal static string ResolveDisplayName(ProviderConfiguration config)
    {
        if (!string.IsNullOrWhiteSpace(config.DisplayName))
        {
            return config.DisplayName;
        }

        return _displayNames.TryGetValue(config.Name, out var dn) ? dn : config.Name;
    }

    /// <summary>Builds a <see cref="ProviderStatusResponse"/> from a provider config.</summary>
    internal static ProviderStatusResponse BuildStatus(
        ProviderConfiguration provider,
        string displayName,
        bool isReachable = false,
        ProviderHealthRecord? healthRecord = null,
        ProviderConnectionCheck? connectionCheck = null)
    {
        // Prefer explicit can_handle.media_types; fall back to domain-derived media types.
        var mediaTypes = provider.CanHandle?.MediaTypes;
        if (mediaTypes is null || mediaTypes.Count == 0)
        {
            mediaTypes = DeriveMediaTypesFromDomain(provider.Domain);
        }

        return new ProviderStatusResponse
        {
            Name = provider.Name,
            DisplayName = displayName,
            Enabled = provider.Enabled,
            IsZeroKey = !provider.RequiresApiKey,
            IsReachable = isReachable,
            Domain = provider.Domain.ToString(),
            CapabilityTags = provider.CapabilityTags,
            DefaultWeight = provider.Weight,
            FieldWeights = provider.FieldWeights,
            HydrationStages = provider.HydrationStages,
            Endpoints = provider.Endpoints,
            ThrottleMs = provider.ThrottleMs,
            MaxConcurrency = provider.MaxConcurrency,
            LanguageStrategy = provider.LanguageStrategyRaw,
            AvailableFields = provider.AvailableFields,
            MediaTypes = mediaTypes,
            RequiresApiKey = provider.RequiresApiKey,
            HasApiKey = !string.IsNullOrWhiteSpace(provider.HttpClient?.ApiKeyOverride)
                        || !string.IsNullOrWhiteSpace(provider.HttpClient?.ApiKey)
                               || (string.Equals(provider.HttpClient?.ApiKeyDelivery, "basic", StringComparison.OrdinalIgnoreCase)
                                   && !string.IsNullOrWhiteSpace(provider.HttpClient?.Username)
                                   && !string.IsNullOrWhiteSpace(provider.HttpClient?.Password)),
            ApiKeyDelivery = provider.HttpClient?.ApiKeyDelivery,
            ApiKeyParamName = provider.HttpClient?.ApiKeyParamName,
            TimeoutSeconds = provider.HttpClient?.TimeoutSeconds ?? 10,
            CustomIconName = provider.CustomIconName,
            FieldMappings = provider.FieldMappings?.Select(fm => new FieldMappingResponse
            {
                ClaimKey = fm.ClaimKey,
                JsonPath = fm.JsonPath,
                Confidence = fm.Confidence,
                Transform = fm.Transform,
                TransformArgs = fm.TransformArgs,
            }).ToList(),
            HealthStatus = healthRecord?.Status.ToString(),
            ConsecutiveFailures = healthRecord?.ConsecutiveFailures ?? 0,
            LastSuccessAt = healthRecord?.LastSuccessAt?.ToString("o"),
            LastFailureAt = healthRecord?.LastFailureAt?.ToString("o"),
            LastFailureReason = healthRecord?.LastFailureReason,
            DownSince = healthRecord?.DownSince?.ToString("o"),
            ConnectionStatus = connectionCheck?.Status,
            ConnectionCheckedAt = connectionCheck?.CheckedAt.ToString("o"),
            ConnectionMessage = connectionCheck?.Message,
        };
    }

    /// <summary>
    /// Derives media type capabilities from the provider's domain when
    /// <c>can_handle.media_types</c> is missing or empty in the config file.
    /// </summary>
    private static List<string> DeriveMediaTypesFromDomain(ProviderDomain domain) => domain switch
    {
        ProviderDomain.Ebook => ["Books"],
        ProviderDomain.Audiobook => ["Audiobooks"],
        ProviderDomain.Comic => ["Comic"],
        ProviderDomain.Video => ["Movies", "TV"],
        ProviderDomain.Universal => ["Books", "Audiobooks", "Comic", "Movies", "TV"],
        _ => [],
    };
}
