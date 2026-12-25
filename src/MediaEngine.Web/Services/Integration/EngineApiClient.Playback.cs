using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Details;
using MediaEngine.Contracts.Display;
using MediaEngine.Contracts.Paging;
using MediaEngine.Contracts.Playback;
using MediaEngine.Contracts.Profiles;
using MediaEngine.Contracts.Progress;
using MediaEngine.Contracts.Reading;
using MediaEngine.Contracts.Settings;
using MediaEngine.Domain.Models;
using MediaEngine.Web.Models.ViewDTOs;
using MediaEngine.Web.Services.Branding;
using MediaEngine.Web.Services.Integration.Clients;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Web.Services.Integration;

public sealed partial class EngineApiClient
{
    public Task<bool> RemovePlayerQueueItemAsync(Guid queueItemId, PlayerQueueMutationDto request, CancellationToken ct = default)
        => DeleteAsync("DELETE /player/queue/items", $"/api/v1/player/queue/items/{queueItemId:D}?profileId={request.ProfileId:D}&deviceId={Uri.EscapeDataString(request.DeviceId ?? string.Empty)}&client={Uri.EscapeDataString(request.Client ?? "web")}&expectedStateVersion={request.ExpectedStateVersion}&force=false", ct: ct);

    // A random key for this circuit's browser, so the Engine can tell which measured abilities (and learned limits) belong to it. It is
    // sent with the browser's report, its failure reports and every manifest request; it names no person and no device.
    private readonly string _browserSessionKey = Guid.NewGuid().ToString("N");

    public Task<bool> ReportBrowserPlaybackCapabilitiesAsync(ClientCapabilitiesDto capabilities, CancellationToken ct = default)
        => PutAsync(
            "PUT /playback/browser-capabilities",
            "/api/v1/playback/browser-capabilities",
            new BrowserCapabilitiesReportDto { Browser = _browserSessionKey, Capabilities = capabilities },
            ct: ct);

    public Task<VideoPlaybackOptionsDto?> GetVideoPlaybackOptionsAsync(CancellationToken ct = default)
        => GetAsync<VideoPlaybackOptionsDto>(
            "GET /playback/video-options",
            "/api/v1/playback/video-options",
            new Dictionary<string, string?> { ["browser"] = _browserSessionKey },
            ct: ct);

    public Task<VideoPlaybackOptionsDto?> SetVideoPlaybackOptionAsync(string id, string value, CancellationToken ct = default)
        => PutAsync<SetVideoOptionRequest, VideoPlaybackOptionsDto>(
            "PUT /playback/video-options",
            "/api/v1/playback/video-options",
            new SetVideoOptionRequest { Id = id, Value = value, Browser = _browserSessionKey },
            ct: ct);

    public Task<bool> ReportPlaybackFailureAsync(Guid assetId, string rung, string? detail, CancellationToken ct = default)
        => PostAsync(
            "POST /playback/failure",
            $"/api/v1/playback/{assetId:D}/failure",
            new PlaybackFailureReportDto { Rung = rung, Detail = detail, Browser = _browserSessionKey },
            ct: ct);

    public async Task<PlaybackManifestDto?> GetPlaybackManifestAsync(
        Guid assetId,
        string client = "web",
        Guid? profileId = null,
        CancellationToken ct = default,
        PlaybackConnectionContextDto? connection = null,
        bool adaptive = false,
        int? burnSubtitleStream = null,
        double? startSeconds = null,
        bool subtitlesOnly = false)
    {
        var endpoint = $"GET /playback/{assetId}/manifest";
        try
        {
            var query = new List<string>
            {
                $"client={Uri.EscapeDataString(string.IsNullOrWhiteSpace(client) ? "web" : client)}",
                $"browser={_browserSessionKey}",
            };
            if (profileId.HasValue)
            {
                query.Add($"profileId={profileId.Value:D}");
            }

            if (adaptive)
            {
                query.Add("delivery=hls");
            }

            if (subtitlesOnly)
            {
                query.Add("subtitlesOnly=true");
            }

            if (burnSubtitleStream is >= 0)
            {
                query.Add($"burnSubtitle={burnSubtitleStream.Value}");
            }

            if (startSeconds is { } start && double.IsFinite(start) && start >= 0)
            {
                query.Add($"start={start.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            }

            if (connection is not null)
            {
                query.Add($"connectionPath={Uri.EscapeDataString(connection.ConnectionPath)}");
                if (!string.IsNullOrWhiteSpace(connection.RemoteConnectivityProvider))
                {
                    query.Add($"provider={Uri.EscapeDataString(connection.RemoteConnectivityProvider)}");
                }
                if (connection.EstimatedBandwidthMbps.HasValue)
                {
                    query.Add($"bandwidthMbps={connection.EstimatedBandwidthMbps.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
                }
                if (connection.LatencyMs.HasValue)
                {
                    query.Add($"latencyMs={connection.LatencyMs.Value}");
                }
                if (connection.RoomId.HasValue)
                {
                    query.Add($"roomId={connection.RoomId.Value:D}");
                }
            }

            var response = await _http.GetAsync($"/api/v1/playback/{assetId}/manifest?{string.Join("&", query)}", ct);
            if (!response.IsSuccessStatusCode)
            {
                await RecordHttpFailureAsync(endpoint, response, ct);
                return null;
            }

            var manifest = await response.Content.ReadFromJsonAsync<PlaybackManifestDto>(cancellationToken: ct);
            ClearFailure(endpoint);
            return manifest;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /playback/{AssetId}/manifest failed", assetId);
            RecordExceptionFailure(endpoint, ex);
            return null;
        }
    }

    // A refusal is an expected answer here (a Vault item, a bad session, a setting), so it is not logged as a warning; the caller logs why.
    public async Task<CastSessionAttempt> CreateCastSessionAsync(Guid assetId, CancellationToken ct = default)
    {
        var request = new CastSessionRequestDto { Receiver = CastReceivers.BrowserRemotePlayback };
        var session = await PostAsync<CastSessionRequestDto, CastSessionDto>(
            $"POST /playback/{assetId}/cast", $"/api/v1/playback/{assetId:D}/cast", request, logAsWarning: false, ct: ct);
        return session is null
            ? new CastSessionAttempt(null, LastStatusCode, LastError ?? LastFailureKind)
            : new CastSessionAttempt(session, 200, session.Message);
    }

    public Task<PlayerStateDto?> GetPlayerStateAsync(
        Guid? profileId = null,
        string? deviceId = null,
        string client = "web",
        CancellationToken ct = default) =>
        GetAsync<PlayerStateDto?>(
            "GET /player/state",
            "/api/v1/player/state",
            () => null,
            new Dictionary<string, string?>
            {
                ["profileId"] = profileId?.ToString("D"),
                ["deviceId"] = deviceId,
                ["client"] = string.IsNullOrWhiteSpace(client) ? "web" : client,
            },
            ct: ct);

    public Task<PlayerCapabilitiesDto?> GetPlayerCapabilitiesAsync(CancellationToken ct = default) =>
        GetAsync<PlayerCapabilitiesDto?>(
            "GET /player/capabilities",
            "/api/v1/player/capabilities",
            () => null,
            ct: ct);

    // Migrated to the shared PostAsync<TReq,TRes> helper (stage 5B wave 1 proof).
    public Task<PlayerStateDto?> ReplacePlayerQueueAsync(PlayerQueueMutationDto request, CancellationToken ct = default) =>
        PostAsync<PlayerQueueMutationDto, PlayerStateDto>("POST /api/v1/player/queue/replace", "/api/v1/player/queue/replace", request, ct: ct);

    public Task<PlayerStateDto?> ReorderPlayerQueueAsync(PlayerQueueMutationDto request, CancellationToken ct = default) =>
        PostAsync<PlayerQueueMutationDto, PlayerStateDto>("POST /api/v1/player/queue/order", "/api/v1/player/queue/order", request, ct: ct);

    // Migrated to the shared PostAsync<TReq,TRes> helper (stage 5B wave 2). The hand-written
    // PostPlayerMutationAsync helper this used to call is now dead code and has been removed.
    public Task<PlayerStateDto?> AddPlayerQueueItemsAsync(PlayerQueueMutationDto request, CancellationToken ct = default) =>
        PostAsync<PlayerQueueMutationDto, PlayerStateDto>("POST /api/v1/player/queue/items", "/api/v1/player/queue/items", request, ct: ct);

    // Migrated to the shared PostAsync<TReq,TRes> helper (stage 5B wave 1 proof).
    public Task<PlayerStateDto?> SendPlayerCommandAsync(PlayerCommandRequestDto request, CancellationToken ct = default) =>
        PostAsync<PlayerCommandRequestDto, PlayerStateDto>("POST /api/v1/player/command", "/api/v1/player/command", request, ct: ct);

    // Migrated to the shared PostAsync<TReq,TRes> helper (stage 5B wave 1 proof).
    public async Task<PlayerStateDto?> PostPlayerHeartbeatAsync(PlayerHeartbeatDto request, CancellationToken ct = default)
    {
        var profile = _progressProfile?.ProfileId;
        const string endpoint = "POST /api/v1/player/heartbeat";
        var state = await PostAsync<PlayerHeartbeatDto, PlayerStateDto>(endpoint, "/api/v1/player/heartbeat", request, logAsWarning: false, ct: ct);
        // The same profile watching in two tabs makes the Engine refuse a heartbeat with "Progress changed on another session". The next heartbeat
        // carries on, so it is not an error anyone should see: it is forgotten here instead of left as the last failure other screens read.
        if (state is null && IsProgressRevisionConflict(_failureState.LastError))
        {
            _failureState.Clear(endpoint);
        }
        if (state is not null && profile is { } id && id != Guid.Empty && _progressProfile?.ProfileId == id
            && state.ProfileId == id && (request.ProfileId is null || request.ProfileId == id) && request.AssetId is { } assetId)
        {
            _progressChanges?.Publish(id, assetId);
        }
        return state;
    }

    private static bool IsProgressRevisionConflict(string? error) =>
        error?.Contains("Progress changed on another session", StringComparison.OrdinalIgnoreCase) == true;

    public Task<PlayerStateDto?> TakeOverPlayerSessionAsync(PlayerSessionTakeoverRequestDto request, CancellationToken ct = default) =>
        PostAsync<PlayerSessionTakeoverRequestDto, PlayerStateDto>("POST /api/v1/player/session/takeover", "/api/v1/player/session/takeover", request, ct: ct);

    // Migrated to the shared GetAsync<T> fallback-overload helper (stage 5B wave 2).
    public Task<IReadOnlyList<AudiobookListenHistoryItemDto>> GetAudiobookListenHistoryAsync(Guid workId, Guid? profileId = null, int limit = 25, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<AudiobookListenHistoryItemDto>>(
            "GET /player/audiobooks/{workId}/history",
            $"/api/v1/player/audiobooks/{workId:D}/history",
            () => [],
            new Dictionary<string, string?>
            {
                ["limit"] = Math.Clamp(limit, 1, 50).ToString(),
                ["profileId"] = profileId?.ToString("D"),
            },
            ct: ct);

    public async Task<AudiobookBookmarkOperationResult<IReadOnlyList<AudiobookBookmarkDto>>> GetAudiobookBookmarksWithOutcomeAsync(
        Guid workId, Guid profileId, CancellationToken ct = default)
    {
        var path = BuildEndpointPath($"/api/v1/player/audiobooks/{workId:D}/bookmarks",
            new Dictionary<string, string?> { ["profileId"] = profileId.ToString("D") });
        try
        {
            using var response = await _http.GetAsync(path, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return BookmarkFailure<IReadOnlyList<AudiobookBookmarkDto>>(response.StatusCode, "load");
            }

            var value = await response.Content.ReadFromJsonAsync<IReadOnlyList<AudiobookBookmarkDto>>(cancellationToken: ct)
                .ConfigureAwait(false);
            return value is null
                ? AudiobookBookmarkOperationResult<IReadOnlyList<AudiobookBookmarkDto>>.Unknown("The bookmark list response was empty.")
                : AudiobookBookmarkOperationResult<IReadOnlyList<AudiobookBookmarkDto>>.Succeeded(value);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Loading audiobook bookmarks had no reliable response");
            return AudiobookBookmarkOperationResult<IReadOnlyList<AudiobookBookmarkDto>>.Unknown("The bookmark list could not be confirmed.");
        }
    }

    public async Task<AudiobookBookmarkOperationResult<AudiobookBookmarkDto>> CreateAudiobookBookmarkWithOutcomeAsync(
        Guid workId, CreateAudiobookBookmarkRequestDto request, Guid profileId, CancellationToken ct = default)
    {
        var path = BuildEndpointPath($"/api/v1/player/audiobooks/{workId:D}/bookmarks",
            new Dictionary<string, string?> { ["profileId"] = profileId.ToString("D") });
        try
        {
            using var response = await _http.PostAsJsonAsync(path, request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return BookmarkFailure<AudiobookBookmarkDto>(response.StatusCode, "save");
            }

            var value = await response.Content.ReadFromJsonAsync<AudiobookBookmarkDto>(cancellationToken: ct)
                .ConfigureAwait(false);
            return value is null
                ? AudiobookBookmarkOperationResult<AudiobookBookmarkDto>.Unknown("The save response was empty; the bookmark may have been created.")
                : AudiobookBookmarkOperationResult<AudiobookBookmarkDto>.Succeeded(value);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Saving an audiobook bookmark had no reliable response");
            return AudiobookBookmarkOperationResult<AudiobookBookmarkDto>.Unknown("The save outcome could not be confirmed. Check Saved before trying again.");
        }
    }

    public async Task<AudiobookBookmarkOperationResult<AudiobookBookmarkDto>> UpdateAudiobookBookmarkWithOutcomeAsync(
        Guid bookmarkId, UpdateAudiobookBookmarkRequestDto request, Guid profileId, CancellationToken ct = default)
    {
        var path = BuildEndpointPath($"/api/v1/player/audiobooks/bookmarks/{bookmarkId:D}",
            new Dictionary<string, string?> { ["profileId"] = profileId.ToString("D") });
        try
        {
            using var response = await _http.PutAsJsonAsync(path, request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return BookmarkFailure<AudiobookBookmarkDto>(response.StatusCode, "save");
            }

            var value = await response.Content.ReadFromJsonAsync<AudiobookBookmarkDto>(cancellationToken: ct).ConfigureAwait(false);
            return value is null
                ? AudiobookBookmarkOperationResult<AudiobookBookmarkDto>.Unknown("The save response was empty; the change may have been applied.")
                : AudiobookBookmarkOperationResult<AudiobookBookmarkDto>.Succeeded(value);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Changing an audiobook bookmark had no reliable response");
            return AudiobookBookmarkOperationResult<AudiobookBookmarkDto>.Unknown("The change could not be confirmed. Reload the bookmarks to check.");
        }
    }

    public async Task<AudiobookBookmarkOperationResult<bool>> DeleteAudiobookBookmarkWithOutcomeAsync(
        Guid bookmarkId, Guid profileId, CancellationToken ct = default)
    {
        var path = BuildEndpointPath($"/api/v1/player/audiobooks/bookmarks/{bookmarkId:D}",
            new Dictionary<string, string?> { ["profileId"] = profileId.ToString("D") });
        try
        {
            using var response = await _http.DeleteAsync(path, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return BookmarkFailure<bool>(response.StatusCode, "delete");
            }

            return AudiobookBookmarkOperationResult<bool>.Succeeded(true);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Deleting an audiobook bookmark had no reliable response");
            return AudiobookBookmarkOperationResult<bool>.Unknown("The delete outcome could not be confirmed. Reload Saved to check.");
        }
    }

    /// <summary>One bookmark call that returns a typed outcome: success with the body, a clear rejection, or "could not confirm".</summary>
    private async Task<AudiobookBookmarkOperationResult<T>> SendBookmarkAsync<T>(
        string endpoint, Guid profileId, string operation,
        Func<string, CancellationToken, Task<HttpResponseMessage>> send, CancellationToken ct)
    {
        var path = BuildEndpointPath(endpoint, new Dictionary<string, string?> { ["profileId"] = profileId.ToString("D") });
        try
        {
            using var response = await send(path, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return BookmarkFailure<T>(response.StatusCode, operation);
            }

            var value = await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct).ConfigureAwait(false);
            return value is null
                ? AudiobookBookmarkOperationResult<T>.Unknown("The response was empty; the change may have been applied.")
                : AudiobookBookmarkOperationResult<T>.Succeeded(value);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "A bookmark call had no reliable response");
            return AudiobookBookmarkOperationResult<T>.Unknown("The outcome could not be confirmed. Reload the bookmarks to check.");
        }
    }

    private static AudiobookBookmarkOperationResult<T> BookmarkFailure<T>(HttpStatusCode statusCode, string operation)
    {
        var verb = operation switch { "load" => "loaded", "save" => "saved", _ => "deleted" };
        var message = $"The bookmark could not be {verb} (HTTP {(int)statusCode}).";
        return (int)statusCode is >= 400 and < 500
            ? AudiobookBookmarkOperationResult<T>.Failed(message, statusCode,
                statusCode == HttpStatusCode.NotFound ? AudiobookBookmarkFailureKind.NotFound : AudiobookBookmarkFailureKind.Rejected)
            : AudiobookBookmarkOperationResult<T>.Unknown($"The bookmark {operation} outcome could not be confirmed (HTTP {(int)statusCode}). Reload Saved to check.", statusCode);
    }

    // Migrated to the shared GetAsync<T> fallback-overload helper (stage 5B wave 2).
    public Task<IReadOnlyList<AudiobookChapterTitleOverrideDto>> GetAudiobookChapterTitleOverridesAsync(Guid workId, Guid? assetId = null, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<AudiobookChapterTitleOverrideDto>>(
            "GET /player/audiobooks/{workId}/chapter-overrides",
            $"/api/v1/player/audiobooks/{workId:D}/chapter-overrides",
            () => [],
            new Dictionary<string, string?> { ["assetId"] = assetId?.ToString("D") },
            ct: ct);

    // Migrated to the shared PostAsync<TReq,TRes> helper (stage 5B wave 2).
    public Task<AudiobookChapterTitleOverrideDto?> UpsertAudiobookChapterTitleOverrideAsync(Guid workId, UpsertAudiobookChapterTitleOverrideRequestDto request, CancellationToken ct = default) =>
        PostAsync<UpsertAudiobookChapterTitleOverrideRequestDto, AudiobookChapterTitleOverrideDto>(
            "POST /player/audiobooks/{workId}/chapter-overrides",
            $"/api/v1/player/audiobooks/{workId:D}/chapter-overrides",
            request,
            ct: ct);

    // Migrated to the shared DeleteAsync helper (stage 5B wave 2).
    public Task<bool> DeleteAudiobookChapterTitleOverrideAsync(Guid workId, Guid assetId, int chapterIndex, CancellationToken ct = default) =>
        DeleteAsync(
            "DELETE /player/audiobooks/{workId}/chapter-overrides/{assetId}/{chapterIndex}",
            $"/api/v1/player/audiobooks/{workId:D}/chapter-overrides/{assetId:D}/{chapterIndex}",
            ct: ct);

    public async Task<IReadOnlyList<TextTrackDto>> GetTextTracksAsync(Guid assetId, CancellationToken ct = default)
    {
        try
        {
            var tracks = await _http.GetFromJsonAsync<List<TextTrackDto>>($"/stream/{assetId}/text-tracks", ct);
            if (tracks is null)
            {
                return [];
            }

            foreach (var track in tracks)
            {
                track.Url = AbsoluteUrl(track.Url);
            }

            return tracks;
        }
        catch (OperationCanceledException) { return []; }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "GET /stream/{AssetId}/text-tracks failed", assetId);
            return [];
        }
    }

    public Task<string?> GetLyricsAsync(Guid assetId, CancellationToken ct = default) =>
        GetRawTextAsync("GET /stream/{assetId}/lyrics", $"/stream/{assetId:D}/lyrics", ct);

    public Task<string?> GetTextTrackContentAsync(Guid assetId, Guid trackId, CancellationToken ct = default) =>
        GetRawTextAsync("GET /stream/{assetId}/text-tracks/{trackId}", $"/stream/{assetId:D}/text-tracks/{trackId:D}", ct);

    public async Task<RefreshTextTracksResponse?> QueueTextTrackRefreshAsync(Guid assetId, string kind, CancellationToken ct = default)
    {
        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"/stream/{assetId}/text-tracks/refresh?kind={Uri.EscapeDataString(kind)}");
            request.Headers.TryAddWithoutValidation("Idempotency-Key", Guid.NewGuid().ToString("N"));
            using var response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            return await response.Content.ReadFromJsonAsync<RefreshTextTracksResponse>(cancellationToken: ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "POST /stream/{AssetId}/text-tracks/refresh failed", assetId);
            return null;
        }
    }

    public async Task<RefreshTextTracksResponse?> GetTextTrackRefreshStatusAsync(Guid assetId, Guid operationId, CancellationToken ct = default)
    {
        try
        {
            return await _http.GetFromJsonAsync<RefreshTextTracksResponse>(
                $"/stream/{assetId:D}/text-tracks/refresh/{operationId:D}", ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /stream/{AssetId}/text-tracks/refresh/{OperationId} failed", assetId, operationId);
            return null;
        }
    }

    public async Task<RefreshTextTracksResponse?> GetPendingTextTrackRefreshAsync(Guid assetId, string kind, CancellationToken ct = default)
    {
        // 204 (nothing is waiting or running for this asset) has no body, so the shared raw read answers it with an empty string.
        var body = await GetRawTextAsync(
            "GET /stream/{assetId}/text-tracks/refresh",
            $"/stream/{assetId:D}/text-tracks/refresh?kind={Uri.EscapeDataString(kind)}", ct);
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<RefreshTextTracksResponse>(body, JsonSerializerOptions.Web);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "GET /stream/{AssetId}/text-tracks/refresh returned an unreadable answer", assetId);
            return null;
        }
    }

    public async Task<RefreshTextTracksResponse?> RefreshTextTracksAsync(Guid assetId, string kind, CancellationToken ct = default)
    {
        try
        {
            var queued = await QueueTextTrackRefreshAsync(assetId, kind, ct);
            if (queued?.operation_id is not { } operationId)
            {
                return queued;
            }

            for (var attempt = 0; attempt < 40; attempt++)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
                var detail = await GetMediaOperationAsync(operationId, ct);
                var operation = detail?.Operation;
                if (operation is null || operation.Status is "queued" or "leased" or "running" or "pending" or "interrupted")
                {
                    continue;
                }

                return queued with
                {
                    refreshed = operation.Status == "succeeded",
                    status = operation.Status,
                    message = operation.ResultSummary
                        ?? operation.LastError
                        ?? operation.MissingReason
                        ?? "The text-track refresh finished.",
                };
            }

            return queued with
            {
                status = "queued",
                message = "The text-track refresh is still running in the background. Its result will appear in activity history.",
            };
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "POST /stream/{AssetId}/text-tracks/refresh failed", assetId);
            return null;
        }
    }

    public async Task<RefreshTextTracksResponse?> ImportTextTrackAsync(
        Guid assetId,
        string kind,
        string language,
        string fileName,
        string contentType,
        Stream content,
        CancellationToken ct = default)
    {
        try
        {
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent(kind), "kind");
            form.Add(new StringContent(language), "language");
            var fileContent = new StreamContent(content);
            fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(
                string.IsNullOrWhiteSpace(contentType) ? "text/plain" : contentType);
            form.Add(fileContent, "file", fileName);
            using var response = await _http.PostAsync($"/stream/{assetId:D}/text-tracks/import", form, ct);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            return await response.Content.ReadFromJsonAsync<RefreshTextTracksResponse>(cancellationToken: ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "POST /stream/{AssetId}/text-tracks/import failed", assetId);
            return null;
        }
    }

    public async Task<bool> SetPreferredTextTrackAsync(Guid assetId, Guid trackId, CancellationToken ct = default)
    {
        try
        {
            using var response = await _http.PostAsync(
                $"/stream/{assetId:D}/text-tracks/{trackId:D}/preferred",
                content: null,
                ct);
            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "POST preferred text track failed for {AssetId}/{TrackId}", assetId, trackId);
            return false;
        }
    }

    public async Task<TextTrackAlternativesResponse?> GetTextTrackAlternativesAsync(Guid assetId, string kind, CancellationToken ct = default, string? language = null, string? query = null)
    {
        try
        {
            var queryString = $"kind={Uri.EscapeDataString(kind)}"
                + (string.IsNullOrWhiteSpace(language) ? string.Empty : $"&language={Uri.EscapeDataString(language)}")
                + (string.IsNullOrWhiteSpace(query) ? string.Empty : $"&query={Uri.EscapeDataString(query.Trim())}");
            if (kind == "subtitles")
            {
                queryString += "&deferSubtitlePreview=true";
            }
            return await _http.GetFromJsonAsync<TextTrackAlternativesResponse>(
                $"/stream/{assetId:D}/text-tracks/alternatives?{queryString}", ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Forbidden)
        {
            // The profile may not search: say so in place of "could not be completed" (video player follow-ups D11).
            return new() { asset_id = assetId, kind = kind, status = "NotAllowed" };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET text track alternatives failed for {AssetId}", assetId);
            return null;
        }
    }

    public async Task<TextTrackAlternativePreviewResponse?> GetTextTrackAlternativePreviewAsync(
        Guid assetId, string kind, string provider, string sourceId, CancellationToken ct = default, string? language = null, string? query = null)
    {
        try
        {
            var queryString = $"kind={Uri.EscapeDataString(kind)}&provider={Uri.EscapeDataString(provider)}&sourceId={Uri.EscapeDataString(sourceId)}"
                + (string.IsNullOrWhiteSpace(language) ? string.Empty : $"&language={Uri.EscapeDataString(language)}")
                + (string.IsNullOrWhiteSpace(query) ? string.Empty : $"&query={Uri.EscapeDataString(query.Trim())}");
            return await _http.GetFromJsonAsync<TextTrackAlternativePreviewResponse>(
                $"/stream/{assetId:D}/text-tracks/alternatives/preview?{queryString}", ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET text track alternative preview failed for {AssetId}", assetId);
            return null;
        }
    }

    public async Task<TextTrackSourcesResponse?> GetTextTrackSourcesAsync(Guid assetId, string kind, CancellationToken ct = default)
    {
        try
        {
            return await _http.GetFromJsonAsync<TextTrackSourcesResponse>(
                $"/stream/{assetId:D}/text-tracks/sources?kind={Uri.EscapeDataString(kind)}", ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET text track sources failed for {AssetId}", assetId);
            return null;
        }
    }

    public async Task<TextTrackChoiceResponse?> ChooseTextTrackAlternativeAsync(Guid assetId, ChooseTextTrackAlternativeRequest request, CancellationToken ct = default)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync($"/stream/{assetId:D}/text-tracks/alternatives/choose", request, ct);
            return await response.Content.ReadFromJsonAsync<TextTrackChoiceResponse>(cancellationToken: ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "POST choose text track alternative failed for {AssetId}", assetId);
            return null;
        }
    }

    public async Task<TextTrackChoiceResponse?> MarkTextTrackWrongAsync(Guid assetId, Guid trackId, CancellationToken ct = default)
    {
        try
        {
            using var response = await _http.PostAsync($"/stream/{assetId:D}/text-tracks/{trackId:D}/wrong", content: null, ct);
            return await response.Content.ReadFromJsonAsync<TextTrackChoiceResponse>(cancellationToken: ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "POST wrong text track failed for {AssetId}/{TrackId}", assetId, trackId);
            return null;
        }
    }

    public async Task<IReadOnlyList<PlayerPluginActionDto>> GetPlayerPluginActionsAsync(Guid assetId, CancellationToken ct = default)
    {
        try
        {
            return await _http.GetFromJsonAsync<List<PlayerPluginActionDto>>($"/stream/{assetId:D}/plugin-actions", ct) ?? [];
        }
        catch (OperationCanceledException) { return []; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET player plugin actions failed for {AssetId}", assetId);
            return [];
        }
    }

    public async Task<List<EncodeJobDto>> GetEncodeJobsAsync(CancellationToken ct = default)
    {
        try
        {
            return await _http.GetFromJsonAsync<List<EncodeJobDto>>("/api/v1/playback/encode/jobs", ct) ?? [];
        }
        catch (OperationCanceledException) { return []; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /playback/encode/jobs failed");
            return [];
        }
    }

    public async Task<bool> CancelEncodeJobAsync(Guid jobId, CancellationToken ct = default)
    {
        try
        {
            var response = await _http.PostAsJsonAsync($"/api/v1/playback/encode/jobs/{jobId}/cancel", new { }, ct);
            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "POST /playback/encode/jobs/{JobId}/cancel failed", jobId);
            return false;
        }
    }

    public async Task<PlaybackDiagnosticsDto?> GetPlaybackDiagnosticsAsync(CancellationToken ct = default)
    {
        try
        {
            return await _http.GetFromJsonAsync<PlaybackDiagnosticsDto>("/api/v1/playback/diagnostics", ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /playback/diagnostics failed");
            return null;
        }
    }

    // -- GET /system/status ----------------------------------------------------

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<TranscodingSettings, System.Net.Http.Headers.EntityTagHeaderValue> _revisions = new();

    private void RememberRevision(TranscodingSettings settings, HttpResponseMessage response)
    {
        if (response.Headers.ETag is { } revision)
        {
            _revisions.Add(settings, revision);
        }
    }

    public Task<TranscodingSettings?> GetTranscodingSettingsAsync(CancellationToken ct = default) =>
        GetSettingsResourceAsync<TranscodingSettings>("/settings/transcoding", ct, RememberRevision);

    public async Task<TranscodingSettings?> SaveTranscodingSettingsAsync(TranscodingSettings settings, CancellationToken ct = default, TranscodingSettings? baseline = null)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, "/settings/transcoding") { Content = JsonContent.Create(settings) };
            if (baseline is not null && _revisions.TryGetValue(baseline, out var revision))
            {
                request.Headers.IfMatch.Add(revision);
            }

            using var response = await _http.SendAsync(request, ct);
            if (response.StatusCode == System.Net.HttpStatusCode.PreconditionFailed)
            {
                throw new TranscodingConflictException();
            }

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var saved = await response.Content.ReadFromJsonAsync<TranscodingSettings>(cancellationToken: ct);
            if (saved is not null)
            {
                RememberRevision(saved, response);
            }

            return saved;
        }
        catch (TranscodingConflictException) { throw; }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "PUT /settings/transcoding failed");
            return null;
        }
    }

    public async Task<GraphicsHardwareDto?> GetPlaybackHardwareAsync(CancellationToken ct = default)
    {
        try
        {
            return await _http.GetFromJsonAsync<GraphicsHardwareDto>("/settings/playback/hardware", ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /settings/playback/hardware failed");
            return null;
        }
    }

    public async Task<GraphicsHardwareDto?> TestPlaybackHardwareAsync(CancellationToken ct = default)
    {
        try
        {
            using var response = await _http.PostAsync("/settings/playback/test-hardware", null, ct);
            return response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync<GraphicsHardwareDto>(cancellationToken: ct)
                : null;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "POST /settings/playback/test-hardware failed");
            return null;
        }
    }

    public async Task<PlaybackCapacityDto?> GetPlaybackCapacityAsync(CancellationToken ct = default)
    {
        try
        {
            return await _http.GetFromJsonAsync<PlaybackCapacityDto>("/settings/playback/capacity", ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /settings/playback/capacity failed");
            return null;
        }
    }

    public async Task<PlaybackCapacityDto?> TestPlaybackCapacityAsync(CancellationToken ct = default)
    {
        try
        {
            using var response = await _http.PostAsync("/settings/playback/test-capacity", null, ct);
            return response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync<PlaybackCapacityDto>(cancellationToken: ct)
                : null;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "POST /settings/playback/test-capacity failed");
            return null;
        }
    }

    public async Task<UserPlaybackSettingsDto?> GetPlaybackSettingsAsync(Guid profileId, CancellationToken ct = default)
    {
        try
        {
            return await _http.GetFromJsonAsync<UserPlaybackSettingsDto>(
                $"/profiles/{profileId:D}/settings/playback", ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            LastError = ex.Message;
            _logger.LogWarning(ex, "GET /profiles/{ProfileId}/settings/playback failed", profileId);
            return null;
        }
    }

    public async Task<UserPlaybackSettingsDto?> UpdatePlaybackSettingsAsync(
        Guid profileId,
        UserPlaybackSettingsDto settings,
        CancellationToken ct = default)
    {
        try
        {
            var response = await _http.PutAsJsonAsync(
                $"/profiles/{profileId:D}/settings/playback", settings, ct);
            if (!response.IsSuccessStatusCode)
            {
                var detail = await response.Content.ReadAsStringAsync(ct);
                LastError = $"HTTP {(int)response.StatusCode}: {detail}";
                return null;
            }

            return await response.Content.ReadFromJsonAsync<UserPlaybackSettingsDto>(cancellationToken: ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            LastError = ex.Message;
            _logger.LogWarning(ex, "PUT /profiles/{ProfileId}/settings/playback failed", profileId);
            return null;
        }
    }

    public Task<ProfileSpoilerPreferenceDto?> SaveSpoilerLevelAsync(
        Guid profileId,
        string spoilerLevel,
        CancellationToken ct = default) =>
        PutAsync<SaveProfileSpoilerPreferenceRequest, ProfileSpoilerPreferenceDto>(
            "Spoiler setting",
            $"/profiles/{profileId:D}/settings/spoilers",
            new SaveProfileSpoilerPreferenceRequest { SpoilerLevel = spoilerLevel },
            ct: ct);

    // -- Progress & Journey (/progress) ----------------------------------

    public async Task<List<JourneyItemViewModel>> GetJourneyAsync(
        Guid? userId = null, int limit = 5, Guid? collectionId = null, CancellationToken ct = default)
    {
        try
        {
            var url = $"/api/v1/progress/journey?limit={limit}";
            if (userId.HasValue)
            {
                url += $"&userId={userId.Value}";
            }

            if (collectionId.HasValue)
            {
                url += $"&collectionId={collectionId.Value}";
            }

            var raw = await _http.GetFromJsonAsync<List<JourneyItemDto>>(url, ct);
            return raw?.Select(j => new JourneyItemViewModel
            {
                AssetId = j.AssetId,
                WorkId = j.WorkId,
                CollectionId = j.CollectionId,
                Title = j.Title,
                Author = j.Author,
                CoverUrl = j.CoverUrl is not null ? AbsoluteUrl(j.CoverUrl) : null,
                BackgroundUrl = j.BackgroundUrl is not null ? AbsoluteUrl(j.BackgroundUrl) : null,
                BannerUrl = j.BannerUrl is not null ? AbsoluteUrl(j.BannerUrl) : null,
                HeroUrl = j.HeroUrl is not null ? AbsoluteUrl(j.HeroUrl) : null,
                LogoUrl = j.LogoUrl is not null ? AbsoluteUrl(j.LogoUrl) : null,
                CoverWidthPx = j.CoverWidthPx,
                CoverHeightPx = j.CoverHeightPx,
                BackgroundWidthPx = j.BackgroundWidthPx,
                BackgroundHeightPx = j.BackgroundHeightPx,
                BannerWidthPx = j.BannerWidthPx,
                BannerHeightPx = j.BannerHeightPx,
                Narrator = j.Narrator,
                Series = j.Series,
                SeriesPosition = j.SeriesPosition,
                Description = j.Description,
                MediaType = j.MediaType,
                ProgressPct = j.ProgressPct,
                LastAccessed = j.LastAccessed,
                CollectionDisplayName = j.CollectionDisplayName,
                ExtendedProperties = j.ExtendedProperties,
            }).ToList() ?? [];
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /progress/journey failed");
            LastError = ex.Message;
            return [];
        }
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid Profile, Guid Asset), long> _progressRevisions = new();

    public async Task<bool> SaveProgressAsync(
        Guid assetId, Guid? userId = null, double progressPct = 0,
        Dictionary<string, string>? extendedProperties = null,
        CancellationToken ct = default)
    {
        var profile = _progressProfile?.ProfileId;
        try
        {
            var body = new
            {
                expected_revision = _progressRevisions.GetValueOrDefault((profile ?? Guid.Empty, assetId)),
                user_id = userId?.ToString(),
                progress_pct = progressPct,
                extended_properties = extendedProperties,
            };
            var resp = await _http.PutAsJsonAsync($"/api/v1/progress/{assetId}", body, ct);
            if (!resp.IsSuccessStatusCode)
            {
                return false;
            }

            var saved = await resp.Content.ReadFromJsonAsync<UserStateResponse>(ct);
            if (saved is not null && profile is { } profileId && profileId != Guid.Empty
                && saved.UserId == profileId && saved.AssetId == assetId && _progressProfile?.ProfileId == profileId)
            {
                _progressRevisions[(profileId, assetId)] = saved.Revision;
                _progressChanges?.Publish(profileId, assetId);
            }

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "PUT /progress/{AssetId} failed", assetId);
            LastError = ex.Message;
            return false;
        }
    }

    // -- EPUB Reader (/read, /reader) ----------------------------------

    public Task<UserStateResponse?> GetProgressAsync(Guid assetId, CancellationToken ct = default) =>
        ReadProgressAsync(assetId, narration: false, ct);

    public Task<UserStateResponse?> GetNarrationProgressAsync(Guid assetId, CancellationToken ct = default) =>
        ReadProgressAsync(assetId, narration: true, ct);

    private async Task<UserStateResponse?> ReadProgressAsync(Guid assetId, bool narration, CancellationToken ct)
    {
        var profile = _progressProfile?.ProfileId;
        try
        {
            // Use GetAsync + manual deserialization so that 404 (no progress recorded)
            // returns null cleanly without throwing HttpRequestException.
            var path = $"/api/v1/progress/{assetId}" + (narration ? "/narration" : "");
            using var resp = await _http.GetAsync(path, ct);
            if (resp.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NoContent)
            {
                if (!narration && profile is { } missingProfileId && _progressProfile?.ProfileId == missingProfileId)
                {
                    _progressRevisions.TryRemove((missingProfileId, assetId), out _);
                }
                return null;
            }

            resp.EnsureSuccessStatusCode();
            var state = await resp.Content.ReadFromJsonAsync<UserStateResponse>(ct);
            if (!narration && state is not null && profile is { } profileId && profileId != Guid.Empty
                && state.UserId == profileId && state.AssetId == assetId && _progressProfile?.ProfileId == profileId)
            {
                _progressRevisions[(profileId, assetId)] = state.Revision;
            }

            return state;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /progress/{AssetId} failed", assetId);
            LastError = ex.Message;
            return null;
        }
    }

    public Task<ReadingSyncTargetDto?> GetReadingSyncTargetAsync(Guid audio, long? positionMs, CancellationToken ct = default) =>
        GetAsync<ReadingSyncTargetDto>("GET /player/reading-sync/{assetId}/target",
            $"/api/v1/player/reading-sync/{audio:D}/target",
            query: positionMs is long ms ? new Dictionary<string, string?> { ["positionMs"] = ms.ToString(System.Globalization.CultureInfo.InvariantCulture) } : null,
            ct: ct);

    public async Task<bool> CheckReadingSyncAsync(Guid book, Guid audio, long positionMs, CancellationToken ct = default)
    {
        using var response = await _http.PostAsync($"/api/v1/player/reading-sync/{book:D}/{audio:D}?positionMs={positionMs}", null, ct);
        return response.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.OK;
    }

    public int ReadingSyncLeadMs { get; private set; } = 8000;

    public async Task<bool> PredictReadingSyncAsync(Guid assetId, ReadingSyncHint hint, CancellationToken ct = default)
    {
        using var response = await _http.PostAsJsonAsync($"/api/v1/player/reading-sync/{assetId:D}/predict", hint, ct);
        if (response.IsSuccessStatusCode && hint.PositionMs.HasValue && response.Headers.TryGetValues(ReadingSyncHint.LeadHeader, out var values) &&
            int.TryParse(values.FirstOrDefault(), out var lead) && lead is >= 8000 and <= 30000 && !ct.IsCancellationRequested)
        {
            ReadingSyncLeadMs = lead;
        }
        return response.IsSuccessStatusCode && await response.Content.ReadFromJsonAsync<bool>(ct);
    }

    public Task<ReadingSyncMatchDto[]> GetReadingSyncMatchesAsync(Guid assetId, CancellationToken ct = default) =>
        GetAsync<ReadingSyncMatchDto[]>("GET /player/reading-sync/{assetId}", $"/api/v1/player/reading-sync/{assetId:D}", () => [], ct: ct);

    public async Task<ReaderFormatDto?> GetReaderFormatAsync(Guid assetId, CancellationToken ct = default)
    {
        try
        {
            var response = await _http.GetAsync($"read/{assetId}/format", ct);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            return await response.Content.ReadFromJsonAsync<ReaderFormatDto>(ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            LastError = ex.Message;
            return null;
        }
    }

    public Task<ReaderNextIssueDto?> GetReaderNextIssueAsync(Guid assetId, CancellationToken ct = default) =>
        // No later owned issue is a normal answer (404), so it is not logged as a warning.
        GetAsync<ReaderNextIssueDto>($"GET /read/{assetId}/next", $"read/{assetId}/next", logAsWarning: false, ct: ct);

    public async Task<List<PageBookmarkDto>> GetPageBookmarksAsync(Guid assetId, CancellationToken ct = default) =>
        await GetAsync<List<PageBookmarkDto>>($"GET /reader/{assetId}/page-bookmarks", $"reader/{assetId}/page-bookmarks", ct: ct) ?? [];

    public Task<PageBookmarkDto?> CreatePageBookmarkAsync(Guid assetId, int page, string? label, CancellationToken ct = default) =>
        PostAsync<CreatePageBookmarkRequestDto, PageBookmarkDto>(
            $"POST /reader/{assetId}/page-bookmarks", $"reader/{assetId}/page-bookmarks", new CreatePageBookmarkRequestDto { Page = page, Label = label }, ct: ct);

    public Task<bool> DeletePageBookmarkAsync(Guid bookmarkId, CancellationToken ct = default) =>
        DeleteAsync($"DELETE /reader/page-bookmarks/{bookmarkId}", $"reader/page-bookmarks/{bookmarkId}", ct: ct);

    public async Task<EpubBookMetadataDto?> GetBookMetadataAsync(Guid assetId, CancellationToken ct = default)
    {
        var endpoint = $"GET /read/{assetId}/metadata";
        try
        {
            var response = await _http.GetAsync($"read/{assetId}/metadata", ct);
            if (!response.IsSuccessStatusCode)
            {
                await RecordHttpFailureAsync(endpoint, response, ct);
                return null;
            }

            var metadata = await response.Content.ReadFromJsonAsync<EpubBookMetadataDto>(cancellationToken: ct);
            ClearFailure(endpoint);
            return metadata;
        }
        catch (Exception ex) { RecordExceptionFailure(endpoint, ex); return null; }
    }

    public async Task<List<EpubTocEntryDto>> GetTableOfContentsAsync(Guid assetId, CancellationToken ct = default)
    {
        var endpoint = $"GET /read/{assetId}/toc";
        try
        {
            var response = await _http.GetAsync($"read/{assetId}/toc", ct);
            if (!response.IsSuccessStatusCode)
            {
                await RecordHttpFailureAsync(endpoint, response, ct);
                return [];
            }

            var toc = await response.Content.ReadFromJsonAsync<List<EpubTocEntryDto>>(cancellationToken: ct) ?? [];
            ClearFailure(endpoint);
            return toc;
        }
        catch (Exception ex) { RecordExceptionFailure(endpoint, ex); return []; }
    }

    public async Task<List<EpubSearchHitDto>> SearchEpubAsync(Guid assetId, string query, CancellationToken ct = default)
    {
        try
        {
            var encoded = Uri.EscapeDataString(query);
            return await _http.GetFromJsonAsync<List<EpubSearchHitDto>>($"read/{assetId}/search?q={encoded}", ct) ?? [];
        }
        catch (Exception ex) { LastError = ex.Message; return []; }
    }

    public async Task<Guid?> ResolveWorkToAssetAsync(Guid workId, CancellationToken ct = default)
    {
        try
        {
            var result = await _http.GetFromJsonAsync<System.Text.Json.JsonElement>($"read/resolve/{workId}", ct);
            if (result.TryGetProperty("assetId", out var prop) && Guid.TryParse(prop.GetString(), out var id))
            {
                return id;
            }

            return null;
        }
        catch (Exception ex) { LastError = ex.Message; return null; }
    }

    public async Task<List<ReaderBookmarkDto>> GetBookmarksAsync(Guid assetId, CancellationToken ct = default)
    {
        try { return await _http.GetFromJsonAsync<List<ReaderBookmarkDto>>($"reader/{assetId}/bookmarks", ct) ?? []; }
        catch (Exception ex) { LastError = ex.Message; return []; }
    }

    public async Task<ReaderBookmarkDto?> CreateBookmarkAsync(Guid assetId, int chapterIndex, string? cfiPosition, string? label, CancellationToken ct = default)
    {
        try
        {
            var body = new CreateReaderBookmarkRequestDto(chapterIndex, cfiPosition, label);
            var resp = await _http.PostAsJsonAsync($"reader/{assetId}/bookmarks", body, ct);
            return resp.IsSuccessStatusCode
                ? await resp.Content.ReadFromJsonAsync<ReaderBookmarkDto>(cancellationToken: ct)
                : null;
        }
        catch (Exception ex) { LastError = ex.Message; return null; }
    }

    public async Task<bool> DeleteBookmarkAsync(Guid bookmarkId, CancellationToken ct = default)
    {
        try
        {
            var resp = await _http.DeleteAsync($"reader/bookmarks/{bookmarkId}", ct);
            return resp.IsSuccessStatusCode;
        }
        catch (Exception ex) { LastError = ex.Message; return false; }
    }

    public async Task<List<ReaderHighlightDto>> GetHighlightsAsync(Guid assetId, CancellationToken ct = default)
    {
        try { return await _http.GetFromJsonAsync<List<ReaderHighlightDto>>($"reader/{assetId}/highlights", ct) ?? []; }
        catch (Exception ex) { LastError = ex.Message; return []; }
    }

    public async Task<ReaderHighlightDto?> CreateHighlightAsync(Guid assetId, string cfiRange, string selectedText, string? color, string? noteText, CancellationToken ct = default)
    {
        try
        {
            // The offsets belong to the retired reader; the CFI range is the position.
            var body = new CreateReaderHighlightRequestDto(0, 0, 0, selectedText, color, noteText, cfiRange);
            var resp = await _http.PostAsJsonAsync($"reader/{assetId}/highlights", body, ct);
            return resp.IsSuccessStatusCode
                ? await resp.Content.ReadFromJsonAsync<ReaderHighlightDto>(cancellationToken: ct)
                : null;
        }
        catch (Exception ex) { LastError = ex.Message; return null; }
    }

    public async Task<bool> UpdateHighlightAsync(Guid highlightId, string? color, string? noteText, CancellationToken ct = default)
    {
        try
        {
            var resp = await _http.PutAsJsonAsync($"reader/highlights/{highlightId}", new UpdateReaderHighlightRequestDto(color, noteText), ct);
            return resp.IsSuccessStatusCode;
        }
        catch (Exception ex) { LastError = ex.Message; return false; }
    }

    public async Task<bool> DeleteHighlightAsync(Guid highlightId, CancellationToken ct = default)
    {
        try
        {
            var resp = await _http.DeleteAsync($"reader/highlights/{highlightId}", ct);
            return resp.IsSuccessStatusCode;
        }
        catch (Exception ex) { LastError = ex.Message; return false; }
    }

    public async Task<ReaderStatisticsDto?> GetReadingStatisticsAsync(Guid assetId, CancellationToken ct = default)
    {
        try { return await _http.GetFromJsonAsync<ReaderStatisticsDto>($"reader/{assetId}/statistics", ct); }
        catch (Exception ex) { LastError = ex.Message; return null; }
    }

    public async Task<bool> UpdateReadingStatisticsAsync(Guid assetId, UpdateReaderStatisticsRequestDto stats, CancellationToken ct = default)
    {
        try
        {
            var resp = await _http.PutAsJsonAsync($"reader/{assetId}/statistics", stats, ct);
            return resp.IsSuccessStatusCode;
        }
        catch (Exception ex) { LastError = ex.Message; return false; }
    }
}
