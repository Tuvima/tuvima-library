using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Storage.Contracts;
using ProviderConfigUpdateRequest = MediaEngine.Contracts.Settings.ProviderConfigUpdateDto;
using ProviderHealthStatusResponse = MediaEngine.Contracts.Settings.ProviderHealthStatusResponse;
using ProviderStatusResponse = MediaEngine.Contracts.Settings.ProviderStatusDto;
using UpdateProviderRequest = MediaEngine.Contracts.Settings.UpdateProviderRequest;

namespace MediaEngine.Api.Services.Settings;

/// <summary>
/// The metadata providers as Settings shows and edits them: health, status, switching one on or off, saving its configuration and
/// removing it (which only switches it off). A provider's keys are never written into its configuration file here.
/// </summary>
internal sealed class ProviderSettingsService(
    IConfigurationLoader configLoader,
    IProviderHealthRepository healthRepo,
    IProviderConnectionCheckRepository connectionChecks)
{
    public async Task<IReadOnlyList<ProviderHealthStatusResponse>> GetHealthAsync(CancellationToken ct)
    {
        var records = await healthRepo.GetAllAsync(ct);
        return records.Select(r => new ProviderHealthStatusResponse(
            r.ProviderId,
            r.Status.ToString(),
            r.ConsecutiveFailures,
            r.LastCheckAt?.ToString("o"),
            r.LastSuccessAt?.ToString("o"),
            r.LastFailureAt?.ToString("o"),
            r.LastFailureReason,
            r.NextCheckAt?.ToString("o"),
            r.DownSince?.ToString("o"))).ToList();
    }

    public async Task<ProviderStatusResponse[]> GetStatusesAsync(CancellationToken ct)
    {
        var providers = configLoader.LoadAllProviders();

        var healthRecords = await healthRepo.GetAllAsync(ct);
        var healthMap = healthRecords.ToDictionary(
            r => r.ProviderId, StringComparer.OrdinalIgnoreCase);
        var checks = await connectionChecks.GetAllAsync(ct);
        var checkMap = checks.ToDictionary(check => check.ProviderName, StringComparer.OrdinalIgnoreCase);

        var statuses = providers.Select(provider =>
        {
            var displayName = ProviderStatusMapper.ResolveDisplayName(provider);

            if (healthMap.TryGetValue(provider.Name, out var healthRecord))
            {
                // Use persisted health data — no live probe needed.
                bool isReachable = healthRecord.Status != ProviderHealthStatus.Down;
                return ProviderStatusMapper.BuildStatus(
                    provider, displayName, isReachable, healthRecord,
                    checkMap.GetValueOrDefault(provider.Name));
            }

            return ProviderStatusMapper.BuildStatus(provider, displayName,
                connectionCheck: checkMap.GetValueOrDefault(provider.Name));
        });

        return statuses.ToArray();
    }

    public SettingsOutcome<ProviderStatusResponse> SetEnabled(string name, UpdateProviderRequest request)
    {
        var provider = configLoader.LoadProvider(name);

        if (provider is null)
        {
            return SettingsOutcome.NotFound($"Provider '{name}' not found.");
        }

        provider.Enabled = request.Enabled;
        SaveProviderManifest(configLoader, provider, connectionChecks);

        var displayName = ProviderStatusMapper.ResolveDisplayName(provider);

        return ProviderStatusMapper.BuildStatus(provider, displayName);
    }

    public SettingsOutcome<ProviderStatusResponse> SaveConfig(string name, ProviderConfigUpdateRequest request)
    {
        var existing = configLoader.LoadProvider(name);
        if (existing is null)
        {
            return SettingsOutcome.NotFound($"Provider '{name}' not found.");
        }

        string? normalizedLanguageStrategy = null;
        if (request.LanguageStrategy is not null
            && !TryNormalizeLanguageStrategy(request.LanguageStrategy, out normalizedLanguageStrategy))
        {
            return SettingsOutcome.BadRequest("language_strategy must be one of: source, localized, both.");
        }

        // The default Stash-box server's key goes to the address its endpoint names, so that address stays what the key was saved for.
        if (ProviderEndpointPinning.ChangesPinnedEndpoint(name, existing.Endpoints, request.Endpoints))
        {
            return SettingsOutcome.BadRequest(ProviderEndpointPinning.StashBoxAddressMessage);
        }

        // Update mutable fields.
        if (request.Enabled.HasValue)
        {
            existing.Enabled = request.Enabled.Value;
        }

        if (request.Weight.HasValue)
        {
            existing.Weight = Math.Clamp(request.Weight.Value, 0.0, 1.0);
        }

        if (request.FieldWeights is not null)
        {
            existing.FieldWeights = request.FieldWeights;
        }

        if (request.ThrottleMs.HasValue)
        {
            existing.ThrottleMs = Math.Max(0, request.ThrottleMs.Value);
        }

        if (request.MaxConcurrency.HasValue)
        {
            existing.MaxConcurrency = Math.Max(1, request.MaxConcurrency.Value);
        }

        if (request.Endpoints is not null)
        {
            foreach (var (key, url) in request.Endpoints)
            {
                existing.Endpoints[key] = url;
            }
        }
        if (request.CapabilityTags is not null)
        {
            existing.CapabilityTags = request.CapabilityTags;
        }

        if (request.LanguageStrategy is not null)
        {
            existing.LanguageStrategyRaw = normalizedLanguageStrategy!;
        }

        // Config-driven field mappings: replace the entire list if provided.
        if (request.FieldMappings is not null)
        {
            existing.FieldMappings = request.FieldMappings
                .Select(fm => new FieldMappingConfig
                {
                    ClaimKey = fm.ClaimKey,
                    JsonPath = fm.JsonPath,
                    Confidence = fm.Confidence,
                    Transform = fm.Transform,
                    TransformArgs = fm.TransformArgs,
                })
                .ToList();
        }

        // HTTP client settings. Credentials use the dedicated atomic lifecycle endpoints.
        if (request.TimeoutSeconds.HasValue)
        {
            existing.HttpClient ??= new HttpClientConfig();
            existing.HttpClient.TimeoutSeconds = Math.Clamp(request.TimeoutSeconds.Value, 1, 120);
        }
        if (request.CustomIconName is not null)
        {
            existing.CustomIconName = string.IsNullOrWhiteSpace(request.CustomIconName) ? null : request.CustomIconName;
        }

        SaveProviderManifest(configLoader, existing, connectionChecks);

        var displayName = ProviderStatusMapper.ResolveDisplayName(existing);

        return ProviderStatusMapper.BuildStatus(existing, displayName);
    }

    public SettingsOutcome<SettingsDone> Remove(string name)
    {
        // Protect universe and filesystem providers.
        if (string.Equals(name, "wikidata", StringComparison.OrdinalIgnoreCase))
        {
            return SettingsOutcome.Forbidden("The Universe provider (Wikidata) cannot be removed. In a future version, this may be configurable.");
        }

        if (string.Equals(name, "local_filesystem", StringComparison.OrdinalIgnoreCase))
        {
            return SettingsOutcome.Forbidden("The Local Filesystem provider cannot be removed.");
        }

        var existing = configLoader.LoadProvider(name);
        if (existing is null)
        {
            return SettingsOutcome.NotFound($"Provider '{name}' not found.");
        }

        // Disable rather than physically deleting the file — preserves history.
        existing.Enabled = false;
        SaveProviderManifest(configLoader, existing, connectionChecks);

        return new SettingsDone();
    }

    private static void SaveProviderManifest(
        IConfigurationLoader configLoader,
        ProviderConfiguration provider,
        IProviderConnectionCheckRepository connectionChecks)
    {
        var http = provider.HttpClient;
        if (http is null)
        {
            configLoader.SaveProvider(provider);
            connectionChecks.DeleteAsync(provider.Name).GetAwaiter().GetResult();
            return;
        }

        var apiKey = http.ApiKey;
        var apiKeyOverride = http.ApiKeyOverride;
        var clientKey = http.ClientKey;
        var accessToken = http.AccessToken;
        var pin = http.Pin;
        var username = http.Username;
        var password = http.Password;
        try
        {
            http.ApiKey = null;
            http.ApiKeyOverride = null;
            http.ClientKey = null;
            http.AccessToken = null;
            http.Pin = null;
            http.Username = null;
            http.Password = null;
            configLoader.SaveProvider(provider);
            connectionChecks.DeleteAsync(provider.Name).GetAwaiter().GetResult();
        }
        finally
        {
            http.ApiKey = apiKey;
            http.ApiKeyOverride = apiKeyOverride;
            http.ClientKey = clientKey;
            http.AccessToken = accessToken;
            http.Pin = pin;
            http.Username = username;
            http.Password = password;
        }
    }

    private static bool TryNormalizeLanguageStrategy(string? value, out string? normalized)
    {
        normalized = null;

        if (value is null)
        {
            return false;
        }

        var candidate = value.Trim().ToLowerInvariant();
        switch (candidate)
        {
            case "source":
            case "localized":
            case "both":
                normalized = candidate;
                return true;
            default:
                return false;
        }
    }
}
