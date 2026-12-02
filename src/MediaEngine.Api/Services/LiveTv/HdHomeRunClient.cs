using System.Text.Json;
using System.Text.Json.Serialization;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Api.Services.LiveTv;

/// <summary>What a network tuner reports about itself over its own web interface.</summary>
internal sealed record TunerDeviceInfo(string DeviceId, string Name, string Model, int TunerCount, Uri BaseAddress);

/// <summary>A channel in a network tuner's lineup. <see cref="StreamAddress"/> is on the home network.</summary>
internal sealed record TunerLineupChannel(string Number, string Name, string StreamAddress);

internal sealed record TunerLineup(IReadOnlyList<TunerLineupChannel> Channels, int ProtectedChannelsSkipped);

/// <summary>Talks to a network tuner (HDHomeRun style): who it is, and the channels it has found. Only ever asked about an address on the home network.</summary>
internal sealed class HdHomeRunClient(ILiveTvHttp http, IConfigurationLoader configuration)
{
    private const long MaxAnswerBytes = 16L * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public async Task<TunerDeviceInfo> GetDeviceAsync(Uri baseAddress, CancellationToken ct)
    {
        var info = await GetJsonAsync<DeviceJson>(new Uri(baseAddress, "/discover.json"), ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(info?.DeviceId))
        {
            throw new LiveTvSourceException("That address answered, but not like a network tuner.");
        }

        var model = string.IsNullOrWhiteSpace(info.ModelNumber) ? "Network tuner" : info.ModelNumber.Trim();
        var name = string.IsNullOrWhiteSpace(info.FriendlyName) ? model : info.FriendlyName.Trim();
        return new TunerDeviceInfo(info.DeviceId.Trim().ToUpperInvariant(), name, model, Math.Max(0, info.TunerCount), baseAddress);
    }

    public async Task<TunerLineup> GetLineupAsync(Uri baseAddress, CancellationToken ct)
    {
        var rows = await GetJsonAsync<List<LineupJson>>(new Uri(baseAddress, "/lineup.json"), ct).ConfigureAwait(false)
            ?? throw new LiveTvSourceException("The tuner did not give its channel list.");
        var channels = new List<TunerLineupChannel>();
        var skipped = 0;
        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.GuideNumber) || string.IsNullOrWhiteSpace(row.Url))
            {
                continue;
            }

            // A channel the broadcaster protects cannot be played or recorded by any tuner box; it is left out.
            if (row.Drm == 1)
            {
                skipped++;
                continue;
            }

            channels.Add(new TunerLineupChannel(
                row.GuideNumber.Trim(),
                string.IsNullOrWhiteSpace(row.GuideName) ? row.GuideNumber.Trim() : row.GuideName.Trim(),
                row.Url.Trim()));
        }

        return new TunerLineup(channels, skipped);
    }

    private async Task<T?> GetJsonAsync<T>(Uri address, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, Math.Min(30, configuration.LoadLiveTv().RequestTimeoutSeconds))));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            using var response = await http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new LiveTvSourceException("The tuner did not give the answer asked for. Check that it is switched on and is a network tuner.");
            }

            if (response.Content.Headers.ContentLength > MaxAnswerBytes)
            {
                throw new LiveTvSourceException("The tuner's answer was larger than expected.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            return await JsonSerializer.DeserializeAsync<T>(new LimitedStream(stream, MaxAnswerBytes, "tuner answer"), JsonOptions, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new LiveTvSourceException("The tuner did not answer in time. Check that it is switched on and on your home network.");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException)
        {
            throw new LiveTvSourceException("That address did not answer like a network tuner. Check that it is switched on and on your home network.");
        }
    }

    private sealed class DeviceJson
    {
        [JsonPropertyName("DeviceID")] public string? DeviceId { get; set; }
        [JsonPropertyName("FriendlyName")] public string? FriendlyName { get; set; }
        [JsonPropertyName("ModelNumber")] public string? ModelNumber { get; set; }
        [JsonPropertyName("TunerCount")] public int TunerCount { get; set; }
    }

    private sealed class LineupJson
    {
        [JsonPropertyName("GuideNumber")] public string? GuideNumber { get; set; }
        [JsonPropertyName("GuideName")] public string? GuideName { get; set; }
        [JsonPropertyName("URL")] public string? Url { get; set; }
        [JsonPropertyName("DRM")] public int Drm { get; set; }
    }
}
