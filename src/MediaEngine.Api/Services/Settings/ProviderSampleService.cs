using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Providers;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Services;
using ProviderSampleClaim = MediaEngine.Contracts.Settings.ProviderSampleClaimDto;
using ProviderSampleRequest = MediaEngine.Contracts.Settings.ProviderSampleRequest;
using ProviderSampleResponse = MediaEngine.Contracts.Settings.ProviderSampleResultDto;

namespace MediaEngine.Api.Services.Settings;

/// <summary>Asks one provider for a sample title's claims, so the property picker in Settings has something to show.</summary>
internal sealed class ProviderSampleService(
    IConfigurationLoader configLoader,
    IEnumerable<IExternalMetadataProvider> providers)
{
    public async Task<SettingsOutcome<ProviderSampleResponse>> SampleAsync(string name, ProviderSampleRequest request, CancellationToken ct)
    {
        var providerConfig = configLoader.LoadProvider(name);
        if (providerConfig is null)
        {
            return SettingsOutcome.NotFound($"Provider '{name}' not found.");
        }

        if (!ProviderExecutionFilter.IsEnabled(name, [providerConfig]))
        {
            return new ProviderSampleResponse
            {
                ProviderName = name,
                Message = "Provider disabled. Enable it before fetching sample claims.",
                Claims = [],
            };
        }

        // Provider instances are composed once at Engine startup.
        var adapter = providers.FirstOrDefault(p =>
            string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

        if (adapter is null)
        {
            return SettingsOutcome.NotFound($"Provider '{name}' is configured but not registered. Restart the Engine after changing provider configuration.");
        }

        var baseUrl = ProviderStatusMapper.GetBaseUrlForProvider(providerConfig);
        var sparqlUrl = providerConfig.Endpoints.TryGetValue("wikidata_sparql", out var sp) ? sp : null;

        var mediaType = MediaType.Books; // Default.
        if (!string.IsNullOrWhiteSpace(request.MediaType)
            && Enum.TryParse<MediaType>(request.MediaType, true, out var parsed))
        {
            mediaType = parsed;
        }
        var core = configLoader.LoadCore();
        var language = string.IsNullOrWhiteSpace(core.Language.Metadata) ? "en" : core.Language.Metadata.Trim();
        var country = string.IsNullOrWhiteSpace(core.Country) ? "US" : core.Country.Trim().ToUpperInvariant();

        var lookup = new ProviderLookupRequest
        {
            EntityId = Guid.NewGuid(),
            EntityType = EntityType.Work,
            MediaType = mediaType,
            Title = request.Title ?? "The Fellowship of the Ring",
            Author = request.Author,
            Isbn = request.Isbn,
            Asin = request.Asin,
            BaseUrl = baseUrl ?? string.Empty,
            SparqlBaseUrl = sparqlUrl,
            Language = language,
            Country = country,
        };

        IReadOnlyList<ProviderClaim> claims;
        try
        {
            claims = await adapter.FetchAsync(lookup, ct);
        }
        catch (HttpRequestException ex)
        {
            // Availability/rejection is surfaced as an exception by the adapter; keep the sample action non-failing.
            return new ProviderSampleResponse
            {
                ProviderName = name,
                Message = $"The provider could not be reached or rejected the request: {ex.Message}",
                Claims = [],
            };
        }

        return new ProviderSampleResponse
        {
            ProviderName = name,
            Claims = claims.Select(c => new ProviderSampleClaim
            {
                Key = c.Key,
                Value = c.Value.Length > 500 ? c.Value[..500] + "…" : c.Value,
                Confidence = c.Confidence,
            }).ToList(),
        };
    }
}
