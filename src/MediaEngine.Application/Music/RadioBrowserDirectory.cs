using System.Net.Http.Json;
using System.Text.Json.Serialization;
using MediaEngine.Domain.Models;
using MediaEngine.Storage.Music;

namespace MediaEngine.Application.Music;

/// <summary>
/// The Radio Browser community directory (spec music-similar-songs-and-radio D8). It is contacted only while internet radio is switched on
/// and only for a station search a person types: no listening history and nothing about the Library is sent. The mirrors in
/// <c>config/music-radio.json</c> are tried in order.
/// </summary>
public sealed class RadioBrowserDirectory(IHttpClientFactory httpClients, MusicRadioConfigurationProvider configuration) : IInternetRadioDirectory
{
    /// <summary>The name of the Engine's HTTP client for this directory.</summary>
    public const string HttpClientName = "radio-browser";

    public async Task<IReadOnlyList<InternetRadioStation>> SearchAsync(InternetRadioQuery query, CancellationToken ct)
    {
        var settings = configuration.Current.InternetRadio;
        var limit = Math.Clamp(query.Limit ?? settings.SearchLimit, 1, settings.SearchLimit);
        var parameters = new List<string>
        {
            $"limit={limit}", "hidebroken=true", "order=clickcount", "reverse=true",
        };
        AddIfPresent(parameters, "name", query.Name);
        AddIfPresent(parameters, "tag", query.Tag);
        AddIfPresent(parameters, "country", query.Country);

        var client = httpClients.CreateClient(HttpClientName);
        Exception? last = null;
        foreach (var mirror in settings.DirectoryUrls)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var url = $"{mirror.TrimEnd('/')}/json/stations/search?{string.Join('&', parameters)}";
                var rows = await client.GetFromJsonAsync<List<DirectoryStation>>(url, ct).ConfigureAwait(false) ?? [];
                return [.. rows.Select(ToStation).OfType<InternetRadioStation>()];
            }
            catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                last = ex;
            }
        }

        throw new InternetRadioUnavailableException("The radio directory could not be reached.", last);
    }

    /// <summary>A station the Library will keep: it needs a name and a web stream address; anything else is dropped.</summary>
    internal static InternetRadioStation? ToStation(DirectoryStation row)
    {
        var stream = FirstWebUrl(row.UrlResolved, row.Url);
        if (string.IsNullOrWhiteSpace(row.StationUuid) || string.IsNullOrWhiteSpace(row.Name) || stream is null)
        {
            return null;
        }

        return new InternetRadioStation(
            row.StationUuid.Trim(),
            row.Name.Trim(),
            stream,
            FirstWebUrl(row.Homepage),
            FirstWebUrl(row.Favicon),
            Blank(row.Country),
            Blank(row.Tags),
            Blank(row.Codec),
            row.Bitrate is > 0 ? row.Bitrate : null);
    }

    /// <summary>The first address that is an absolute http or https URL (a station can list other schemes, which a browser could not play).</summary>
    internal static string? FirstWebUrl(params string?[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (Uri.TryCreate(candidate?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            {
                return uri.AbsoluteUri;
            }
        }

        return null;
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static void AddIfPresent(List<string> parameters, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            parameters.Add($"{name}={Uri.EscapeDataString(value.Trim())}");
        }
    }

    internal sealed class DirectoryStation
    {
        [JsonPropertyName("stationuuid")] public string? StationUuid { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("url")] public string? Url { get; set; }
        [JsonPropertyName("url_resolved")] public string? UrlResolved { get; set; }
        [JsonPropertyName("homepage")] public string? Homepage { get; set; }
        [JsonPropertyName("favicon")] public string? Favicon { get; set; }
        [JsonPropertyName("country")] public string? Country { get; set; }
        [JsonPropertyName("tags")] public string? Tags { get; set; }
        [JsonPropertyName("codec")] public string? Codec { get; set; }
        [JsonPropertyName("bitrate")] public int? Bitrate { get; set; }
    }
}
