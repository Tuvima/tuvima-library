using System.Text.Json.Nodes;
using MediaEngine.Domain.Contracts;
using MediaEngine.Providers.Services;

namespace MediaEngine.Application.ItemCanonical;

/// <summary>Live verification clients for editor show choices. Child matches always use TheTVDB.</summary>
public sealed class RetailShowVerification(ProviderApiClient tvdb, TmdbRetailClient tmdb, IConfigurationLoader configuration)
{
    public ProviderApiClient Tvdb => tvdb;

    public async Task<(bool Configured, JsonNode? Show)> ReadTmdbAsync(string id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var providers = configuration.LoadAllProviders();
        var settings = providers.FirstOrDefault(p => p.Name.Equals("tmdb", StringComparison.OrdinalIgnoreCase))?.HttpClient;
        var key = string.IsNullOrWhiteSpace(settings?.ApiKeyOverride) ? settings?.ApiKey : settings.ApiKeyOverride;
        if (!ProviderExecutionFilter.IsEnabled("tmdb", providers) || string.IsNullOrWhiteSpace(key))
        {
            return (false, null);
        }

        return (true, await tmdb.FetchShowDetailsAsync(id, key, "en", "US", ct));
    }
}
