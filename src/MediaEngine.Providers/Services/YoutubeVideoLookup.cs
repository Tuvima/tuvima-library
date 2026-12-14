using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using MediaEngine.Domain.Contracts;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Providers.Services;

/// <summary>
/// The YouTube lookup (the Official "youtube" provider). Without a key it asks YouTube's public oEmbed address for the
/// title, channel and thumbnail; with the person's own free key it also gets the description and upload date. Only the
/// 11-character video ID is sent. The key lives in the secrets store and is sent in a header, never in the address.
/// </summary>
public sealed partial class YoutubeVideoLookup : IVideoOnlineLookup
{
    public const string ProviderName = "youtube";
    public const string HttpClientName = "youtube";
    public const string KeySecretName = "api_key";

    private const string DefaultOEmbed = "https://www.youtube.com/oembed";
    private const string DefaultApi = "https://www.googleapis.com/youtube/v3";
    private const long MaxThumbnailBytes = 5L * 1024 * 1024;
    private static readonly string[] ThumbnailHosts = ["i.ytimg.com", "img.youtube.com", "i9.ytimg.com"];

    [GeneratedRegex(@"^[A-Za-z0-9_-]{11}\z")]
    private static partial Regex IdPattern();

    private readonly IConfigurationLoader _configuration;
    private readonly IConfigSecretsStore _secrets;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<YoutubeVideoLookup> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTime _lastCallUtc = DateTime.MinValue;

    public YoutubeVideoLookup(
        IConfigurationLoader configuration,
        IConfigSecretsStore secrets,
        IHttpClientFactory http,
        ILogger<YoutubeVideoLookup> logger)
    {
        _configuration = configuration;
        _secrets = secrets;
        _http = http;
        _logger = logger;
    }

    public async Task<VideoOnlineInfo?> LookupAsync(string youtubeVideoId, CancellationToken ct = default)
    {
        if (youtubeVideoId is null || !IdPattern().IsMatch(youtubeVideoId))
        {
            return null;
        }

        var provider = _configuration.LoadProvider(ProviderName);
        if (provider is { Enabled: false })
        {
            return null;
        }

        var oembed = provider?.Endpoints.GetValueOrDefault("oembed") ?? DefaultOEmbed;
        var api = provider?.Endpoints.GetValueOrDefault("api") ?? DefaultApi;
        if (api != DefaultApi || oembed != DefaultOEmbed)
        {
            return null;
        }

        try
        {
            string? title = null, channel = null, thumbnailUrl = null, description = null;
            DateOnly? published = null;
            var key = await _secrets.GetAsync(SecretOwner.Provider(ProviderName), KeySecretName, ct).ConfigureAwait(false);
            using var client = _http.CreateClient(HttpClientName);
            if (!string.IsNullOrWhiteSpace(key))
            {
                var snippet = await QueueDetailsAsync(youtubeVideoId, key, ct).ConfigureAwait(false);
                if (snippet is { } details)
                {
                    title = Text(details, "title");
                    channel = Text(details, "channelTitle");
                    description = Text(details, "description");
                    published = Text(details, "publishedAt") is { Length: >= 10 } at
                        && DateOnly.TryParse(at[..10], CultureInfo.InvariantCulture, out var date) ? date : null;
                    if (details.TryGetProperty("thumbnails", out var images) && images.TryGetProperty("high", out var high))
                    {
                        thumbnailUrl = Text(high, "url");
                    }
                }
            }

            if (title is null && channel is null && description is null)
            {
                await WaitForRequestAsync(ct).ConfigureAwait(false);
                var embedUrl = $"{oembed}?url={Uri.EscapeDataString($"https://www.youtube.com/watch?v={youtubeVideoId}")}&format=json";
                using var response = await client.GetAsync(embedUrl, ct).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                    title = Text(doc.RootElement, "title");
                    channel = Text(doc.RootElement, "author_name");
                    thumbnailUrl = Text(doc.RootElement, "thumbnail_url");
                }
            }

            if (title is null && channel is null && description is null)
            {
                return null;
            }

            var (bytes, mime) = await DownloadThumbnailAsync(client, thumbnailUrl, ct).ConfigureAwait(false);
            return new VideoOnlineInfo(title, channel, description, published, bytes, mime);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            if (ct.IsCancellationRequested)
            {
                throw;
            }

            _logger.LogInformation("YouTube lookup unavailable ({Reason})", ex.GetType().Name);
            return null;
        }
    }

    private sealed record Pending(string Id, string Key, CancellationToken Cancellation,
        TaskCompletionSource<JsonElement?> Completion);

    private readonly object _sync = new();
    private List<Pending> _pending = [];

    // Collect only overlapping calls. A consumer can cancel without cancelling a neighbour's lookup.
    internal Task<JsonElement?> QueueDetailsAsync(string id, string key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var request = new Pending(id, key, ct, new(TaskCreationOptions.RunContinuationsAsynchronously));
        lock (_sync)
        {
            _pending.Add(request);
            if (_pending.Count == 1)
            {
                _ = FlushAsync();
            }
        }

        return request.Completion.Task.WaitAsync(ct);
    }

    private async Task FlushAsync()
    {
        await Task.Delay(60).ConfigureAwait(false);
        List<Pending> batch;
        lock (_sync)
        {
            batch = _pending;
            _pending = [];
        }

        foreach (var group in batch.GroupBy(p => p.Key, StringComparer.Ordinal))
        {
            foreach (var chunk in group.GroupBy(p => p.Id, StringComparer.Ordinal).Chunk(50))
            {
                var results = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    await WaitForRequestAsync(timeout.Token).ConfigureAwait(false);
                    var ids = chunk.Where(g => g.Any(p => !p.Cancellation.IsCancellationRequested)).Select(g => g.Key).ToArray();
                    if (ids.Length == 0 || _configuration.LoadProvider(ProviderName) is { Enabled: false }
                        || await _secrets.GetAsync(SecretOwner.Provider(ProviderName), KeySecretName, timeout.Token).ConfigureAwait(false) != group.Key)
                    {
                        continue;
                    }

                    using var client = _http.CreateClient(HttpClientName);
                    using var request = new HttpRequestMessage(HttpMethod.Get, $"{DefaultApi}/videos?part=snippet&id={string.Join(",", ids)}");
                    request.Headers.Add("x-goog-api-key", group.Key);
                    using var response = await client.SendAsync(request, timeout.Token).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                    {
                        _logger.LogInformation("YouTube details unavailable ({Status})", (int)response.StatusCode);
                        continue;
                    }
                    using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
                    foreach (var item in doc.RootElement.GetProperty("items").EnumerateArray())
                    {
                        if (Text(item, "id") is { } id && item.TryGetProperty("snippet", out var snippet)
                            && snippet.ValueKind == JsonValueKind.Object)
                        {
                            results[id] = snippet.Clone();
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogInformation("YouTube details unavailable ({Reason})", ex.GetType().Name);
                }
                finally
                {
                    foreach (var pending in chunk.SelectMany(g => g))
                    {
                        pending.Completion.TrySetResult(results.TryGetValue(pending.Id, out var value) ? value : null);
                    }
                }
            }
        }
    }

    private async Task WaitForRequestAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var wait = TimeSpan.FromMilliseconds(250) - (DateTime.UtcNow - _lastCallUtc);
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, ct).ConfigureAwait(false);
            }

            _lastCallUtc = DateTime.UtcNow;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<(byte[]? Bytes, string? Mime)> DownloadThumbnailAsync(HttpClient client, string? url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || !ThumbnailHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase))
        {
            return (null, null);
        }

        using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxThumbnailBytes)
        {
            return (null, null);
        }

        var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        if (bytes.Length is < 1024 or > (int)MaxThumbnailBytes)
        {
            return (null, null);
        }

        if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            return (bytes, "image/jpeg");
        }

        return bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 ? (bytes, "image/png") : (null, null);
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()!.Trim()
            : null;
}
