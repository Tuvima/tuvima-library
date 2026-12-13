using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using MediaEngine.Domain;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;

namespace MediaEngine.Providers.Services;

/// <summary>Supplemental artwork only. No credentials travel with image requests.</summary>
public sealed class FanartArtworkProvider(
    IConfigurationLoader configuration, IHttpClientFactory clients, IProviderRateLimiterCoordinator limiter,
    IProviderAudienceGate audience)
{
    private const string Name = BundledProviderPlugins.Fanart;
    private readonly ImageDownloadCoordinator _locks = new();
    private readonly ConcurrentDictionary<string, (DateTimeOffset Until, IReadOnlyDictionary<AssetType, string> Images)> _cache = new();
    private long _blockedUntil;

    public bool Available => configuration.LoadProvider(Name) is { } config &&
        BundledProviderPlugins.CanUseProjectAccess(config) && !string.IsNullOrWhiteSpace(config.HttpClient?.ApiKey);

    public async Task<IReadOnlyDictionary<AssetType, string>> GetAsync(Guid asset, MediaType type,
        IReadOnlyDictionary<string, string> facts, CancellationToken ct)
    {
        var path = LookupPath(type, facts);
        if (path is null || !await audience.MayAskAboutItemAsync(Name, asset, ct).ConfigureAwait(false))
        {
            return Empty;
        }

        await using var lease = await _locks.AcquireAsync(path, ct).ConfigureAwait(false);
        var config = configuration.LoadProvider(Name);
        if (config is null || !BundledProviderPlugins.CanUseProjectAccess(config) ||
            config.HttpClient is not { ApiKey: { Length: > 0 } key } http)
        {
            return Empty;
        }

        var cacheId = path + "/" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(key + "/" + http.ClientKey)));
        var now = DateTimeOffset.UtcNow;
        if (_cache.TryGetValue(cacheId, out var hit) && hit.Until > now)
        {
            return hit.Images;
        }
        if (now.UtcTicks < Interlocked.Read(ref _blockedUntil))
        {
            return Empty;
        }
        using var client = clients.CreateClient(Name);
        using var request = new HttpRequestMessage(HttpMethod.Get, BundledProviderPlugins.FanartEndpoint + path);
        request.Headers.Add("api-key", key);
        if (!string.IsNullOrWhiteSpace(http.ClientKey))
        {
            request.Headers.Add("client-key", http.ClientKey);
        }
        return await limiter.ExecuteAsync<IReadOnlyDictionary<AssetType, string>>(Name, config.RateLimit, async token =>
        {
            if (DateTimeOffset.UtcNow.UtcTicks < Interlocked.Read(ref _blockedUntil))
            {
                return Empty;
            }
            using var response = await client.SendAsync(request, token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {
                var retry = response.Headers.RetryAfter;
                var until = retry?.Date ?? DateTimeOffset.UtcNow.Add(retry?.Delta ?? TimeSpan.FromMinutes(1));
                Interlocked.Exchange(ref _blockedUntil, until.UtcTicks);
                return Empty;
            }
            var images = Empty;
            if (response.StatusCode != HttpStatusCode.NotFound)
            {
                response.EnsureSuccessStatusCode();
                var body = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: token).ConfigureAwait(false);
                if (body is null)
                {
                    return Empty;
                }
                images = SelectImages(body, type);
            }
            if (_cache.Count >= 512)
            {
                _cache.Clear();
            }
            _cache[cacheId] = (now.AddHours(6), images);
            return images;
        }, ct).ConfigureAwait(false);
    }

    private static readonly IReadOnlyDictionary<AssetType, string> Empty = new Dictionary<AssetType, string>();

    internal static string? LookupPath(MediaType type, IReadOnlyDictionary<string, string> facts)
    {
        if (type == MediaType.Music)
        {
            return Guid.TryParse(facts.GetValueOrDefault(BridgeIdKeys.MusicBrainzArtistId), out var id) && id != Guid.Empty
                ? $"/music/{id:D}" : null;
        }
        var value = facts.GetValueOrDefault(type == MediaType.TV ? BridgeIdKeys.TvdbId : BridgeIdKeys.TmdbId);
        if (type is not (MediaType.Movies or MediaType.TV) || !int.TryParse(value, out var number) || number <= 0)
        {
            return null;
        }
        return type == MediaType.TV ? $"/tv/{number}" : $"/movies/{number}";
    }

    internal static IReadOnlyDictionary<AssetType, string> SelectImages(JsonObject response, MediaType type)
    {
        var result = new Dictionary<AssetType, string>();
        var (background, logo, alternate) = type switch
        {
            MediaType.TV => ("showbackground", "hdtvlogo", "clearlogo"),
            MediaType.Music => ("artistbackground", "hdmusiclogo", "musiclogo"),
            _ => ("moviebackground", "hdmovielogo", "movielogo"),
        };
        foreach (var (role, field) in new[] { (AssetType.Background, background), (AssetType.Logo, logo), (AssetType.Logo, alternate) })
        {
            if (result.ContainsKey(role) || response[field] is not JsonArray options)
            {
                continue;
            }
            foreach (var image in options.OfType<JsonObject>())
            {
                if (Uri.TryCreate(image["url"]?.ToString(), UriKind.Absolute, out var uri)
                    && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0
                    && uri.Host is "assets.fanart.tv" or "fanart.tv"
                    && uri.Query.Length == 0 && uri.Fragment.Length == 0)
                {
                    result[role] = uri.AbsoluteUri;
                    break;
                }
            }
        }
        return result;
    }
}
