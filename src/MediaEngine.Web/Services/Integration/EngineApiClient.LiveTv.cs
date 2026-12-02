using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MediaEngine.Contracts.LiveTv;
using MediaEngine.Web.Services.LiveTv;

namespace MediaEngine.Web.Services.Integration;

public sealed partial class EngineApiClient
{
    // -- Live TV and recording (/api/v1/livetv) ---------------------------------------------------------------------------------------
    // Every call answers a LiveTvOutcome: a refusal is an expected answer carrying the Engine's sentence (and, for "tuners busy", what is using
    // the streams), and an Engine that cannot be reached is its own outcome. Neither throws; only a real failure (not a refusal) is recorded.

    private const string LiveTvBase = "/api/v1/livetv";

    public Task<LiveTvOutcome<LiveTvStatusDto>> GetLiveTvStatusAsync(CancellationToken ct = default) =>
        LiveTvGetAsync<LiveTvStatusDto>($"{LiveTvBase}/status", ct);

    public Task<LiveTvOutcome<LiveTvSourcesResponse>> GetLiveTvSourcesAsync(CancellationToken ct = default) =>
        LiveTvGetAsync<LiveTvSourcesResponse>($"{LiveTvBase}/sources", ct);

    public Task<LiveTvOutcome<LiveTvSourceDto>> GetLiveTvSourceAsync(Guid sourceId, CancellationToken ct = default) =>
        LiveTvGetAsync<LiveTvSourceDto>($"{LiveTvBase}/sources/{sourceId:D}", ct);

    public Task<LiveTvOutcome<DiscoverTunersResponse>> DiscoverLiveTvTunersAsync(string? address, CancellationToken ct = default) =>
        LiveTvSendAsync<DiscoverTunersRequest, DiscoverTunersResponse>(
            HttpMethod.Post, $"{LiveTvBase}/tuners/discover", new DiscoverTunersRequest { Address = string.IsNullOrWhiteSpace(address) ? null : address.Trim() }, ct);

    public Task<LiveTvOutcome<LiveTvSourceDto>> ConfirmLiveTvTunerAsync(ConfirmTunerRequest request, CancellationToken ct = default) =>
        LiveTvSendAsync<ConfirmTunerRequest, LiveTvSourceDto>(HttpMethod.Post, $"{LiveTvBase}/tuners/confirm", request, ct);

    public Task<LiveTvOutcome<UsbTunersResponse>> GetLiveTvUsbTunersAsync(CancellationToken ct = default) =>
        LiveTvGetAsync<UsbTunersResponse>($"{LiveTvBase}/usb-tuners", ct);

    public Task<LiveTvOutcome<LiveTvSourceDto>> AddLiveTvIptvSourceAsync(AddIptvSourceRequest request, CancellationToken ct = default) =>
        LiveTvSendAsync<AddIptvSourceRequest, LiveTvSourceDto>(HttpMethod.Post, $"{LiveTvBase}/sources/iptv", request, ct);

    public Task<LiveTvOutcome<LiveTvSourceDto>> UpdateLiveTvSourceAsync(Guid sourceId, UpdateLiveTvSourceRequest request, CancellationToken ct = default) =>
        LiveTvSendAsync<UpdateLiveTvSourceRequest, LiveTvSourceDto>(HttpMethod.Put, $"{LiveTvBase}/sources/{sourceId:D}", request, ct);

    public Task<LiveTvOutcome<bool>> DeleteLiveTvSourceAsync(Guid sourceId, CancellationToken ct = default) =>
        LiveTvNoContentAsync(HttpMethod.Delete, $"{LiveTvBase}/sources/{sourceId:D}", ct);

    public Task<LiveTvOutcome<LiveTvRefreshQueuedResponse>> RefreshLiveTvSourceAsync(Guid sourceId, CancellationToken ct = default) =>
        LiveTvSendAsync<object, LiveTvRefreshQueuedResponse>(HttpMethod.Post, $"{LiveTvBase}/sources/{sourceId:D}/refresh", null, ct);

    public Task<LiveTvOutcome<LiveTvGroupsResponse>> GetLiveTvSourceGroupsAsync(Guid sourceId, string? search, int? limit, int? offset, CancellationToken ct = default) =>
        LiveTvGetAsync<LiveTvGroupsResponse>(PagedPath($"{LiveTvBase}/sources/{sourceId:D}/groups", search, limit, offset), ct);

    public Task<LiveTvOutcome<bool>> SetLiveTvSourceGroupsAsync(Guid sourceId, SetLiveTvGroupsRequest request, CancellationToken ct = default) =>
        LiveTvNoContentAsync(HttpMethod.Put, $"{LiveTvBase}/sources/{sourceId:D}/groups", ct, request);

    public Task<LiveTvOutcome<LiveTvChannelsResponse>> GetLiveTvSourceChannelsAsync(Guid sourceId, string? search, int? limit, int? offset, CancellationToken ct = default) =>
        LiveTvGetAsync<LiveTvChannelsResponse>(PagedPath($"{LiveTvBase}/sources/{sourceId:D}/channels", search, limit, offset), ct);

    public Task<LiveTvOutcome<bool>> EditLiveTvChannelsAsync(EditLiveTvChannelsRequest request, CancellationToken ct = default) =>
        LiveTvNoContentAsync(HttpMethod.Put, $"{LiveTvBase}/channels", ct, request);

    public Task<LiveTvOutcome<bool>> ReorderLiveTvChannelsAsync(Guid sourceId, ReorderLiveTvChannelsRequest request, CancellationToken ct = default) =>
        LiveTvNoContentAsync(HttpMethod.Put, $"{LiveTvBase}/sources/{sourceId:D}/channels/order", ct, request);

    public Task<LiveTvOutcome<LiveTvChannelsResponse>> GetLiveTvUnmatchedChannelsAsync(Guid sourceId, int? limit, int? offset, CancellationToken ct = default) =>
        LiveTvGetAsync<LiveTvChannelsResponse>(PagedPath($"{LiveTvBase}/sources/{sourceId:D}/unmatched", null, limit, offset), ct);

    public Task<LiveTvOutcome<LiveTvChannelsResponse>> GetLiveTvChannelsAsync(Guid? sourceId, string? search, int? limit, int? offset, CancellationToken ct = default) =>
        LiveTvGetAsync<LiveTvChannelsResponse>(
            PagedPath($"{LiveTvBase}/channels", search, limit, offset, new Dictionary<string, string?> { ["sourceId"] = sourceId?.ToString("D") }), ct);

    public Task<LiveTvOutcome<LiveTvNowNextResponse>> GetLiveTvNowNextAsync(Guid? sourceId, string? search, DateTimeOffset? at, int? limit, int? offset, CancellationToken ct = default) =>
        LiveTvGetAsync<LiveTvNowNextResponse>(
            PagedPath($"{LiveTvBase}/guide/now-next", search, limit, offset, new Dictionary<string, string?>
            {
                ["sourceId"] = sourceId?.ToString("D"),
                ["at"] = at?.ToString("o", CultureInfo.InvariantCulture),
            }), ct);

    // The player reports itself as the Dashboard's own browser, with the same random key the video manifest uses, so the Engine's playback
    // ladder picks the stream this browser can play.
    public Task<LiveTvOutcome<LiveTvStreamDto>> StartLiveTvStreamAsync(Guid channelId, CancellationToken ct = default) =>
        LiveTvSendAsync<StartLiveStreamRequest, LiveTvStreamDto>(
            HttpMethod.Post, $"{LiveTvBase}/streams", new StartLiveStreamRequest { ChannelId = channelId, Client = "web", Browser = _browserSessionKey }, ct);

    public Task<LiveTvOutcome<LiveTvStreamDto>> GetLiveTvStreamAsync(Guid streamId, CancellationToken ct = default) =>
        LiveTvGetAsync<LiveTvStreamDto>($"{LiveTvBase}/streams/{streamId:D}", ct);

    public Task<LiveTvOutcome<bool>> KeepLiveTvStreamAliveAsync(Guid streamId, CancellationToken ct = default) =>
        LiveTvNoContentAsync(HttpMethod.Post, $"{LiveTvBase}/streams/{streamId:D}/keepalive", ct);

    public Task<LiveTvOutcome<bool>> StopLiveTvStreamAsync(Guid streamId, CancellationToken ct = default) =>
        LiveTvNoContentAsync(HttpMethod.Delete, $"{LiveTvBase}/streams/{streamId:D}", ct);

    public Task<LiveTvOutcome<LiveTvTunerStatusResponse>> GetLiveTvTunersAsync(CancellationToken ct = default) =>
        LiveTvGetAsync<LiveTvTunerStatusResponse>($"{LiveTvBase}/tuners", ct);

    public Task<LiveTvOutcome<ScheduleLiveTvRecordingResponse>> ScheduleLiveTvRecordingAsync(ScheduleLiveTvRecordingRequest request, CancellationToken ct = default) =>
        LiveTvSendAsync<ScheduleLiveTvRecordingRequest, ScheduleLiveTvRecordingResponse>(HttpMethod.Post, $"{LiveTvBase}/recordings", request, ct);

    public Task<LiveTvOutcome<LiveTvRecordingDto>> RecordLiveTvNowAsync(RecordLiveTvNowRequest request, CancellationToken ct = default) =>
        LiveTvSendAsync<RecordLiveTvNowRequest, LiveTvRecordingDto>(HttpMethod.Post, $"{LiveTvBase}/recordings/now", request, ct);

    public Task<LiveTvOutcome<LiveTvRecordingsResponse>> GetLiveTvRecordingsAsync(string? state, string? show, bool mine, int? limit, int? offset, CancellationToken ct = default) =>
        LiveTvGetAsync<LiveTvRecordingsResponse>(
            PagedPath($"{LiveTvBase}/recordings", null, limit, offset, new Dictionary<string, string?>
            {
                ["state"] = state,
                ["show"] = show,
                ["mine"] = mine ? "true" : null,
            }), ct);

    public Task<LiveTvOutcome<LiveTvRecordedShowsResponse>> GetLiveTvRecordedShowsAsync(CancellationToken ct = default) =>
        LiveTvGetAsync<LiveTvRecordedShowsResponse>($"{LiveTvBase}/recordings/shows", ct);

    public Task<LiveTvOutcome<LiveTvRecordingSummaryDto>> GetLiveTvRecordingSummaryAsync(CancellationToken ct = default) =>
        LiveTvGetAsync<LiveTvRecordingSummaryDto>($"{LiveTvBase}/recordings/summary", ct);

    public Task<LiveTvOutcome<bool>> RemoveLiveTvRecordingAsync(Guid recordingId, CancellationToken ct = default) =>
        LiveTvNoContentAsync(HttpMethod.Delete, $"{LiveTvBase}/recordings/{recordingId:D}", ct);

    public Task<LiveTvOutcome<LiveTvRecordingRulesResponse>> GetLiveTvRecordingRulesAsync(CancellationToken ct = default) =>
        LiveTvGetAsync<LiveTvRecordingRulesResponse>($"{LiveTvBase}/recording-rules", ct);

    public Task<LiveTvOutcome<LiveTvRecordingRuleDto>> UpdateLiveTvRecordingRuleAsync(Guid ruleId, UpdateLiveTvRecordingRuleRequest request, CancellationToken ct = default) =>
        LiveTvSendAsync<UpdateLiveTvRecordingRuleRequest, LiveTvRecordingRuleDto>(HttpMethod.Put, $"{LiveTvBase}/recording-rules/{ruleId:D}", request, ct);

    public Task<LiveTvOutcome<bool>> DeleteLiveTvRecordingRuleAsync(Guid ruleId, CancellationToken ct = default) =>
        LiveTvNoContentAsync(HttpMethod.Delete, $"{LiveTvBase}/recording-rules/{ruleId:D}", ct);

    public Task<LiveTvOutcome<LiveTvRecordingSettingsDto>> GetLiveTvRecordingSettingsAsync(CancellationToken ct = default) =>
        LiveTvGetAsync<LiveTvRecordingSettingsDto>($"{LiveTvBase}/recording-settings", ct);

    public Task<LiveTvOutcome<LiveTvRecordingSettingsDto>> SetLiveTvRecordingSettingsAsync(SetLiveTvRecordingSettingsRequest request, CancellationToken ct = default) =>
        LiveTvSendAsync<SetLiveTvRecordingSettingsRequest, LiveTvRecordingSettingsDto>(HttpMethod.Put, $"{LiveTvBase}/recording-settings", request, ct);

    public Task<LiveTvOutcome<LiveTvRecordingPermissionsResponse>> GetLiveTvRecordingPermissionsAsync(CancellationToken ct = default) =>
        LiveTvGetAsync<LiveTvRecordingPermissionsResponse>($"{LiveTvBase}/recording-permissions", ct);

    public Task<LiveTvOutcome<bool>> SetLiveTvRecordingPermissionAsync(Guid profileId, SetLiveTvRecordingPermissionRequest request, CancellationToken ct = default) =>
        LiveTvNoContentAsync(HttpMethod.Put, $"{LiveTvBase}/recording-permissions/{profileId:D}", ct, request);

    private static string PagedPath(string path, string? search, int? limit, int? offset, Dictionary<string, string?>? extra = null)
    {
        var query = extra ?? [];
        query["search"] = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        query["limit"] = limit?.ToString(CultureInfo.InvariantCulture);
        query["offset"] = offset?.ToString(CultureInfo.InvariantCulture);
        return BuildEndpointPath(path, query);
    }

    private async Task<LiveTvOutcome<T>> LiveTvGetAsync<T>(string path, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        return await LiveTvRunAsync<T>(request, ct);
    }

    private async Task<LiveTvOutcome<TResponse>> LiveTvSendAsync<TRequest, TResponse>(
        HttpMethod method, string path, TRequest? body, CancellationToken ct) where TRequest : class
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await LiveTvRunAsync<TResponse>(request, ct);
    }

    private async Task<LiveTvOutcome<bool>> LiveTvNoContentAsync(HttpMethod method, string path, CancellationToken ct, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType());
        }

        return await LiveTvRunAsync<bool>(request, ct, noContent: true);
    }

    private async Task<LiveTvOutcome<T>> LiveTvRunAsync<T>(HttpRequestMessage request, CancellationToken ct, bool noContent = false)
    {
        var endpoint = $"{request.Method} {request.RequestUri}";
        try
        {
            using var response = await _http.SendAsync(request, ct);
            if (response.IsSuccessStatusCode)
            {
                ClearFailure(endpoint);
                if (noContent)
                {
                    return LiveTvOutcome<T>.Ok((T)(object)true);
                }

                var value = await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct);
                return value is null ? LiveTvOutcome<T>.Down() : LiveTvOutcome<T>.Ok(value);
            }

            // Not allowed, not found, a bad request, the tuners busy, or Live TV unavailable: the Engine's own sentence, shown as it is.
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.Conflict
                or HttpStatusCode.BadRequest or HttpStatusCode.ServiceUnavailable)
            {
                return await LiveTvRefusalAsync<T>(response, ct);
            }

            await RecordHttpFailureAsync(endpoint, response, ct);
            return LiveTvOutcome<T>.Down();
        }
        // Cancellation is not a failure: the caller moved on (the page closed, the window was dismissed).
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return LiveTvOutcome<T>.Down();
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or NotSupportedException or OperationCanceledException)
        {
            _logger.LogWarning(ex, "{Endpoint} failed", endpoint);
            RecordExceptionFailure(endpoint, ex);
            return LiveTvOutcome<T>.Down();
        }
    }

    private static async Task<LiveTvOutcome<T>> LiveTvRefusalAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        var status = (int)response.StatusCode;
        try
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                // The "tuners busy" answer is its own body: the sentence, what is using the streams and the choice to stop one.
                if (response.StatusCode == HttpStatusCode.Conflict
                    && root.TryGetProperty("in_use", out _)
                    && JsonSerializer.Deserialize<LiveTvBusyResponse>(body) is { } busy)
                {
                    return LiveTvOutcome<T>.TunersBusy(busy);
                }

                string? Text(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                return LiveTvOutcome<T>.Refused(status, Text("code"), Text("detail") ?? Text("message"));
            }
        }
        catch (JsonException)
        {
            // A refusal without a readable body is still a refusal; the status alone decides what the page says.
        }

        return LiveTvOutcome<T>.Refused(status, null, null);
    }
}
