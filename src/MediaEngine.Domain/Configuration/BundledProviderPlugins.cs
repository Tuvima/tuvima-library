namespace MediaEngine.Domain.Configuration;

/// <summary>Stable first-party identities. Community manifests cannot opt in to project credentials.</summary>
public static class BundledProviderPlugins
{
    public const string Fanart = "fanart_tv";
    public const string MovieDatabase = "tmdb";
    public const string FanartEndpoint = "https://webservice.fanart.tv/v3.2";

    private static readonly Dictionary<string, (string Id, string Api)> ProjectAccess = new(StringComparer.OrdinalIgnoreCase)
    {
        [MovieDatabase] = ("b7000007-0000-4000-8000-000000000008", "https://api.themoviedb.org/3"),
        ["tvdb"] = ("bf00000f-0000-4000-8000-000000000017", "https://api4.thetvdb.com/v4"),
        [Fanart] = ("c0000015-0000-4000-8000-000000000023", FanartEndpoint),
    };

    public static bool IsManaged(string? name) => name?.ToLowerInvariant() is
        "local_filesystem" or "apple_api" or "comicvine" or "lrclib" or "mdblist" or "musicbrainz"
        or "openlibrary" or "stashbox" or "subdl" or "tmdb" or "tvdb" or "wikidata_reconciliation"
        or "youtube" or Fanart or "audnexus";

    public static bool CanUseProjectAccess(ProviderConfiguration provider) =>
        provider.Enabled && provider.PluginId is null &&
        ProjectAccess.TryGetValue(provider.Name, out var expected) &&
        string.Equals(expected.Id, provider.ProviderId, StringComparison.OrdinalIgnoreCase) &&
        provider.Endpoints.TryGetValue("api", out var endpoint) &&
        string.Equals(endpoint.TrimEnd('/'), expected.Api, StringComparison.Ordinal);
}
