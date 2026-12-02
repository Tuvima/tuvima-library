using System.Globalization;
using System.Net.Http.Json;
using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Web.Services.WatchTogether;

namespace MediaEngine.Web.Services.Integration;

public sealed partial class EngineApiClient
{
    // -- Watch Together (/api/v1/watch-together) ---------------------------------
    // Every call answers a WatchTogetherOutcome: a refusal is an expected answer carrying the Engine's code and sentence, and an Engine that
    // cannot be reached is its own outcome. Neither throws; only a real failure (not a refusal) is recorded.

    private const string WatchTogetherBase = WatchTogetherRoutes.Base;

    public Task<WatchTogetherOutcome<WatchTogetherInviteeListDto>> GetWatchTogetherInviteesAsync(Guid assetId, CancellationToken ct = default) =>
        WatchTogetherGetAsync<WatchTogetherInviteeListDto>($"{WatchTogetherBase}/invitees?assetId={assetId:D}", ct);

    public Task<WatchTogetherOutcome<WatchTogetherBandwidthEstimateDto>> GetWatchTogetherEstimateAsync(int? height, int? people, CancellationToken ct = default) =>
        WatchTogetherGetAsync<WatchTogetherBandwidthEstimateDto>(
            BuildEndpointPath(
                $"{WatchTogetherBase}/estimate",
                new Dictionary<string, string?>
                {
                    ["height"] = height?.ToString(CultureInfo.InvariantCulture),
                    ["people"] = people?.ToString(CultureInfo.InvariantCulture),
                }),
            ct);

    public Task<WatchTogetherOutcome<WatchTogetherStartResultDto>> StartWatchTogetherAsync(WatchTogetherStartRequestDto request, CancellationToken ct = default) =>
        WatchTogetherSendAsync<WatchTogetherStartRequestDto, WatchTogetherStartResultDto>(HttpMethod.Post, $"{WatchTogetherBase}/sessions", request, ct);

    public Task<WatchTogetherOutcome<WatchTogetherSessionDto>> GetWatchTogetherSessionAsync(Guid sessionId, CancellationToken ct = default) =>
        WatchTogetherGetAsync<WatchTogetherSessionDto>($"{WatchTogetherBase}/sessions/{sessionId:D}", ct);

    public Task<WatchTogetherOutcome<WatchTogetherInviteResultDto>> InviteToWatchTogetherAsync(Guid sessionId, WatchTogetherInviteRequestDto request, CancellationToken ct = default) =>
        WatchTogetherSendAsync<WatchTogetherInviteRequestDto, WatchTogetherInviteResultDto>(HttpMethod.Post, $"{WatchTogetherBase}/sessions/{sessionId:D}/invite", request, ct);

    public Task<WatchTogetherOutcome<WatchTogetherSessionDto>> JoinWatchTogetherAsync(Guid sessionId, CancellationToken ct = default) =>
        WatchTogetherSendAsync<object, WatchTogetherSessionDto>(HttpMethod.Post, $"{WatchTogetherBase}/sessions/{sessionId:D}/join", null, ct);

    public Task<WatchTogetherOutcome<bool>> DeclineWatchTogetherAsync(Guid sessionId, CancellationToken ct = default) =>
        WatchTogetherSendNoContentAsync($"{WatchTogetherBase}/sessions/{sessionId:D}/decline", ct);

    public Task<WatchTogetherOutcome<bool>> LeaveWatchTogetherAsync(Guid sessionId, CancellationToken ct = default) =>
        WatchTogetherSendNoContentAsync($"{WatchTogetherBase}/sessions/{sessionId:D}/leave", ct);

    public Task<WatchTogetherOutcome<WatchTogetherSessionDto>> ControlWatchTogetherAsync(Guid sessionId, WatchTogetherControlRequestDto request, CancellationToken ct = default) =>
        WatchTogetherSendAsync<WatchTogetherControlRequestDto, WatchTogetherSessionDto>(HttpMethod.Post, $"{WatchTogetherBase}/sessions/{sessionId:D}/control", request, ct);

    public Task<WatchTogetherOutcome<WatchTogetherSyncAdviceDto>> ReportWatchTogetherAsync(Guid sessionId, WatchTogetherReportDto report, CancellationToken ct = default) =>
        WatchTogetherSendAsync<WatchTogetherReportDto, WatchTogetherSyncAdviceDto>(HttpMethod.Post, $"{WatchTogetherBase}/sessions/{sessionId:D}/report", report, ct);

    public Task<WatchTogetherOutcome<WatchTogetherInviteListDto>> GetWatchTogetherInvitesAsync(CancellationToken ct = default) =>
        WatchTogetherGetAsync<WatchTogetherInviteListDto>($"{WatchTogetherBase}/invites", ct);

    public Task<WatchTogetherOutcome<WatchTogetherSettingsDto>> GetWatchTogetherSettingsAsync(Guid? profileId = null, CancellationToken ct = default) =>
        WatchTogetherGetAsync<WatchTogetherSettingsDto>(
            BuildEndpointPath($"{WatchTogetherBase}/settings", new Dictionary<string, string?> { ["profileId"] = profileId?.ToString("D") }),
            ct);

    public Task<WatchTogetherOutcome<WatchTogetherSettingsDto>> UpdateWatchTogetherSettingsAsync(Guid profileId, WatchTogetherSettingsUpdateDto update, CancellationToken ct = default) =>
        WatchTogetherSendAsync<WatchTogetherSettingsUpdateDto, WatchTogetherSettingsDto>(HttpMethod.Put, $"{WatchTogetherBase}/settings/{profileId:D}", update, ct);

    public Task<WatchTogetherOutcome<WatchTogetherAnnouncementSettingsDto>> GetWatchTogetherAnnouncementSettingsAsync(CancellationToken ct = default) =>
        WatchTogetherGetAsync<WatchTogetherAnnouncementSettingsDto>($"{WatchTogetherBase}/announcements", ct);

    public Task<WatchTogetherOutcome<WatchTogetherAnnouncementSettingsDto>> UpdateWatchTogetherAnnouncementSettingsAsync(WatchTogetherAnnouncementSettingsUpdateDto update, CancellationToken ct = default) =>
        WatchTogetherSendAsync<WatchTogetherAnnouncementSettingsUpdateDto, WatchTogetherAnnouncementSettingsDto>(HttpMethod.Put, $"{WatchTogetherBase}/announcements", update, ct);

    private async Task<WatchTogetherOutcome<T>> WatchTogetherGetAsync<T>(string path, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        return await WatchTogetherRunAsync<T>(request, ct);
    }

    private async Task<WatchTogetherOutcome<TResponse>> WatchTogetherSendAsync<TRequest, TResponse>(
        HttpMethod method, string path, TRequest? body, CancellationToken ct) where TRequest : class
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await WatchTogetherRunAsync<TResponse>(request, ct);
    }

    private async Task<WatchTogetherOutcome<bool>> WatchTogetherSendNoContentAsync(string path, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        return await WatchTogetherRunAsync<bool>(request, ct, noContent: true);
    }

    private async Task<WatchTogetherOutcome<T>> WatchTogetherRunAsync<T>(HttpRequestMessage request, CancellationToken ct, bool noContent = false)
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
                    return WatchTogetherOutcome<T>.Ok((T)(object)true);
                }

                var value = await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct);
                return value is null ? WatchTogetherOutcome<T>.Down() : WatchTogetherOutcome<T>.Ok(value);
            }

            // The Engine may ask for an approval first (a plain-words statement to show); that is an answer, not a refusal.
            if (await ApprovalResponses.TryReadAsync(response, _logger, ct) is { } approval)
            {
                return WatchTogetherOutcome<T>.NeedsApproval(approval);
            }

            // Not signed in, not allowed, not found, or full: the Engine's own sentence, shown as it is. Anything else is a real failure.
            if (response.StatusCode is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.NotFound
                or System.Net.HttpStatusCode.Conflict or System.Net.HttpStatusCode.BadRequest)
            {
                var (code, detail) = await ReadProblemAsync(response, ct);
                return WatchTogetherOutcome<T>.Refused(code ?? WatchTogetherCodeFor(response.StatusCode), detail);
            }

            await RecordHttpFailureAsync(endpoint, response, ct);
            return WatchTogetherOutcome<T>.Down();
        }
        // Cancellation is not a failure: the caller moved on (the player closed, the window was dismissed).
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return WatchTogetherOutcome<T>.Down();
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or NotSupportedException or OperationCanceledException)
        {
            _logger.LogWarning(ex, "{Endpoint} failed", endpoint);
            RecordExceptionFailure(endpoint, ex);
            return WatchTogetherOutcome<T>.Down();
        }
    }

    // A 404 or 409 with no code of its own still says which of the two it was.
    private static string WatchTogetherCodeFor(System.Net.HttpStatusCode status) => status switch
    {
        System.Net.HttpStatusCode.NotFound => WatchTogetherRefusals.NotFound,
        System.Net.HttpStatusCode.Conflict => WatchTogetherRefusals.Full,
        _ => WatchTogetherRefusals.Unavailable,
    };
}
