using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediaEngine.Contracts.Approvals;
using MediaEngine.Contracts.Details;
using MediaEngine.Contracts.Display;
using MediaEngine.Contracts.Paging;
using MediaEngine.Contracts.Playback;
using MediaEngine.Contracts.Profiles;
using MediaEngine.Contracts.Settings;
using MediaEngine.Contracts.System;
using MediaEngine.Web.Models.ViewDTOs;
using MediaEngine.Web.Services.Branding;
using MediaEngine.Web.Services.Integration.Clients;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Web.Services.Integration;

/// <summary>
/// Strongly-typed HTTP client for the Engine API.
/// Registered as a circuit-scoped client in Program.cs so profile-bound View
/// assertions remain isolated to the active Dashboard session.
/// </summary>
public sealed partial class EngineApiClient : IEngineApiClient, IDisposable
{
    private readonly HttpClient _http;
    private readonly IActiveProfileAccessor? _progressProfile;
    private readonly UserProgressChangeNotifier? _progressChanges;
    private readonly ILogger<EngineApiClient> _logger;
    private readonly StreamingServiceLogoResolver _streamingServiceLogos;
    private readonly EngineApiFailureState _failureState;
    private readonly SystemClient _systemClient;
    private readonly ProviderClient _providerClient;

    public EngineApiClient(
        HttpClient http,
        ILogger<EngineApiClient> logger,
        StreamingServiceLogoResolver? streamingServiceLogos = null,
        ILoggerFactory? loggerFactory = null,
        EngineApiFailureState? failureState = null,
        IActiveProfileAccessor? progressProfile = null)
    {
        _http = http;
        _progressProfile = progressProfile;
        _logger = logger;
        _streamingServiceLogos = streamingServiceLogos ?? new StreamingServiceLogoResolver();
        _failureState = failureState ?? new EngineApiFailureState();
        var factory = loggerFactory ?? NullLoggerFactory.Instance;
        _systemClient = new SystemClient(_http, factory.CreateLogger<SystemClient>(), _failureState);
        _providerClient = new ProviderClient(_http, factory.CreateLogger<ProviderClient>(), _failureState);
    }

    internal EngineApiClient(HttpClient http, ILogger<EngineApiClient> logger, UserProgressChangeNotifier progressChanges,
        IActiveProfileAccessor? progressProfile = null, StreamingServiceLogoResolver? streamingServiceLogos = null, ILoggerFactory? loggerFactory = null, EngineApiFailureState? failureState = null)
        : this(http, logger, streamingServiceLogos, loggerFactory, failureState, progressProfile) => _progressChanges = progressChanges;

    public string ToAbsoluteEngineUrl(string value) => AbsoluteUrl(value);

    public void Dispose() => _http.Dispose();

    public async Task<IReadOnlyList<PluginSummaryResponse>> GetPluginsAsync(CancellationToken ct = default)
    {
        try
        {
            return await _http.GetFromJsonAsync<List<PluginSummaryResponse>>("/plugins", ct) ?? [];
        }
        catch (OperationCanceledException) { return []; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /plugins failed");
            return [];
        }
    }

    public Task<PluginSourcesResponse?> GetPluginSourcesAsync(CancellationToken ct = default) =>
        GetAsync<PluginSourcesResponse>("GET /plugin-sources", "/plugin-sources", ct: ct);

    public Task<PluginSourceImpactDto?> GetPluginSourceSwitchOffImpactAsync(string name, CancellationToken ct = default) =>
        GetAsync<PluginSourceImpactDto>("GET /plugin-sources/{name}/switch-off-impact", $"/plugin-sources/{Uri.EscapeDataString(name)}/switch-off-impact", ct: ct);

    public Task<PluginSourceComparisonDto?> ComparePluginSourcesAsync(string from, string to, CancellationToken ct = default) =>
        GetAsync<PluginSourceComparisonDto>("GET /plugin-sources/compare", $"/plugin-sources/compare?from={Uri.EscapeDataString(from)}&to={Uri.EscapeDataString(to)}", ct: ct);

    public Task<PluginDirectoryResponse?> GetPluginDirectoryAsync(CancellationToken ct = default) =>
        GetAsync<PluginDirectoryResponse>("GET /plugins/directory", "/plugins/directory", ct: ct);

    public Task<PluginDirectoryResponse?> CheckPluginDirectoryAsync(CancellationToken ct = default) =>
        PostAsync<object, PluginDirectoryResponse>("POST /plugins/directory/check", "/plugins/directory/check", new { }, ct: ct);

    public Task<PluginDirectoryResponse?> MarkPluginDirectorySeenAsync(CancellationToken ct = default) =>
        PostAsync<object, PluginDirectoryResponse>("POST /plugins/directory/seen", "/plugins/directory/seen", new { }, ct: ct);

    public Task<bool> SavePluginDirectoryEnabledAsync(bool enabled, CancellationToken ct = default) =>
        PutAsync("PUT /plugins/directory/settings", "/plugins/directory/settings", new PluginDirectorySettingsRequest { Enabled = enabled }, ct: ct);

    public Task<ApprovalPreviewResponse?> PreviewPluginDirectoryInstallAsync(string pluginId, CancellationToken ct = default) =>
        PostAsync<object, ApprovalPreviewResponse>(
            "POST /plugins/directory/{id}/approval-preview",
            $"/plugins/directory/{Uri.EscapeDataString(pluginId)}/approval-preview",
            new { },
            ct: ct);

    public async Task<PluginInstallOutcome> InstallDirectoryPluginAsync(string pluginId, CancellationToken ct = default)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync(
                $"/plugins/directory/{Uri.EscapeDataString(pluginId)}/install", new { }, ct);
            if (response.IsSuccessStatusCode)
            {
                return new PluginInstallOutcome(await response.Content.ReadFromJsonAsync<PluginInstallResponse>(ct));
            }

            return new PluginInstallOutcome(null, await ReadProblemDetailAsync(response, ct));
        }
        catch (OperationCanceledException) { return new PluginInstallOutcome(null); }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "POST /plugins/directory/{PluginId}/install failed", pluginId);
            return new PluginInstallOutcome(null);
        }
    }

    public async Task<PluginInstallOutcome> UploadPluginAsync(Stream package, string fileName, CancellationToken ct = default)
    {
        try
        {
            using var content = new MultipartFormDataContent();
            content.Add(new StreamContent(package), "file", fileName);
            using var response = await _http.PostAsync("/plugins/upload", content, ct);
            if (response.IsSuccessStatusCode)
            {
                return new PluginInstallOutcome(await response.Content.ReadFromJsonAsync<PluginInstallResponse>(ct));
            }

            return new PluginInstallOutcome(null, await ReadProblemDetailAsync(response, ct));
        }
        catch (OperationCanceledException) { return new PluginInstallOutcome(null); }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "POST /plugins/upload failed");
            return new PluginInstallOutcome(null);
        }
    }

    public Task<PluginRemovalImpactResponse?> GetPluginRemovalImpactAsync(string pluginId, CancellationToken ct = default) =>
        GetAsync<PluginRemovalImpactResponse>("GET /plugins/{id}/removal-impact", $"/plugins/{Uri.EscapeDataString(pluginId)}/removal-impact", ct: ct);

    public async Task<PluginActionResult> SetPluginEnabledAsync(string pluginId, bool enabled, string? approvalHash = null, CancellationToken ct = default)
    {
        try
        {
            var encoded = Uri.EscapeDataString(pluginId);
            using var response = await _http.PostAsJsonAsync(
                $"/plugins/{encoded}/{(enabled ? "enable" : "disable")}",
                new PluginEnableRequest { ApprovalHash = enabled ? approvalHash : null },
                ct);
            if (response.IsSuccessStatusCode)
            {
                return PluginActionResult.Success;
            }

            // 409 can mean the Engine wants the person to see what the plugin can do first (approval required), or that it
            // refused to switch the plugin on and says why in plain English (problem detail).
            if (await ApprovalResponses.TryReadAsync(response, _logger, ct) is { } approval)
            {
                return PluginActionResult.ApprovalRequired(approval);
            }

            return PluginActionResult.Failure(response.StatusCode == System.Net.HttpStatusCode.Conflict
                ? await ReadProblemDetailAsync(response, ct)
                : null);
        }
        catch (OperationCanceledException) { return PluginActionResult.Failure(); }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "POST /plugins/{PluginId}/enable|disable failed", pluginId);
            return PluginActionResult.Failure();
        }
    }

    public async Task<bool> SavePluginSettingsAsync(string pluginId, Dictionary<string, JsonElement> settings, CancellationToken ct = default)
    {
        try
        {
            var encoded = Uri.EscapeDataString(pluginId);
            using var response = await _http.PutAsJsonAsync($"/plugins/{encoded}/settings", settings, ct);
            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "PUT /plugins/{PluginId}/settings failed", pluginId);
            return false;
        }
    }

    public async Task<string?> GetPluginManifestJsonAsync(string pluginId, CancellationToken ct = default)
    {
        try
        {
            var encoded = Uri.EscapeDataString(pluginId);
            var result = await _http.GetFromJsonAsync<PluginManifestJsonResponse>($"/plugins/{encoded}/manifest", ct);
            return result?.json;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /plugins/{PluginId}/manifest failed", pluginId);
            return null;
        }
    }

    public async Task<bool> SavePluginManifestJsonAsync(string pluginId, string json, CancellationToken ct = default)
    {
        try
        {
            var encoded = Uri.EscapeDataString(pluginId);
            using var response = await _http.PutAsJsonAsync($"/plugins/{encoded}/manifest", new { json }, ct);
            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "PUT /plugins/{PluginId}/manifest failed", pluginId);
            return false;
        }
    }

    public async Task<bool> DeletePluginAsync(string pluginId, CancellationToken ct = default)
    {
        try
        {
            var encoded = Uri.EscapeDataString(pluginId);
            using var response = await _http.DeleteAsync($"/plugins/{encoded}", ct);
            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "DELETE /plugins/{PluginId} failed", pluginId);
            return false;
        }
    }

    public async Task<PluginHealthResponse?> CheckPluginHealthAsync(string pluginId, CancellationToken ct = default)
    {
        try
        {
            var encoded = Uri.EscapeDataString(pluginId);
            using var response = await _http.PostAsJsonAsync($"/plugins/{encoded}/health", new { }, ct);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            return await response.Content.ReadFromJsonAsync<PluginHealthResponse>(cancellationToken: ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "POST /plugins/{PluginId}/health failed", pluginId);
            return null;
        }
    }

    public async Task<IReadOnlyList<OperationDto>> GetPluginJobsAsync(string pluginId, CancellationToken ct = default)
    {
        try
        {
            var encoded = Uri.EscapeDataString(pluginId);
            return await _http.GetFromJsonAsync<List<OperationDto>>($"/plugins/{encoded}/jobs", ct) ?? [];
        }
        catch (OperationCanceledException) { return []; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /plugins/{PluginId}/jobs failed", pluginId);
            return [];
        }
    }

    public async Task<IReadOnlyList<PluginJobSnapshot>> RunPluginSegmentDetectionJobsAsync(CancellationToken ct = default)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync("/plugins/jobs/segment-detection/run", new { }, ct);
            if (!response.IsSuccessStatusCode)
            {
                return [];
            }

            return await response.Content.ReadFromJsonAsync<List<PluginJobSnapshot>>(cancellationToken: ct) ?? [];
        }
        catch (OperationCanceledException) { return []; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "POST /plugins/jobs/segment-detection/run failed");
            return [];
        }
    }

    public async Task<SystemStatusViewModel?> GetSystemStatusAsync(CancellationToken ct = default)
        => await _systemClient.GetSystemStatusAsync(ct);

    public async Task<StartupReadinessResponse?> GetStartupReadinessAsync(CancellationToken ct = default)
        => await _systemClient.GetStartupReadinessAsync(ct);

    public async Task<StartupReadinessResponse?> GetStorageReadinessAsync(CancellationToken ct = default)
        => await _systemClient.GetStorageReadinessAsync(ct);

    public async Task<DevelopmentToolsResponse?> GetDevelopmentToolsAsync(CancellationToken ct = default)
        => await _systemClient.GetDevelopmentToolsAsync(ct);

    public async Task<IReadOnlyList<SystemActivityOperationViewModel>> GetSystemActivityOperationsAsync(CancellationToken ct = default)
    {
        try
        {
            var response = await _http.GetFromJsonAsync<List<MediaEngine.Contracts.System.SystemActivityOperationDto>>(
                "/system/activity-status",
                ct);
            return response?.Select(SystemActivityOperationViewModel.FromContract).ToList() ?? [];
        }
        catch (OperationCanceledException)
        {
            return [];
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "GET /system/activity-status failed");
            return [];
        }
    }

    public async Task<UniversalSearchResponseDto?> GetUniversalSearchAsync(
        string query,
        int? limit = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Trim().Length < 2)
        {
            return new UniversalSearchResponseDto(string.Empty, null, [], 0);
        }

        try
        {
            var values = new List<string>
            {
                $"q={Uri.EscapeDataString(query.Trim())}",
            };
            if (limit is > 0)
            {
                values.Add($"limit={Math.Clamp(limit.Value, 6, 80)}");
            }

            LastError = null;
            return await _http.GetFromJsonAsync<UniversalSearchResponseDto>(
                $"/api/v1/display/search?{string.Join("&", values)}",
                ct);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            _logger.LogWarning(ex, "GET /api/v1/display/search failed");
            return null;
        }
    }

    // -- Review queue (/review) -------------------------------------------

    public async Task<List<ReviewItemViewModel>> GetPendingReviewsAsync(
        int limit = 50, CancellationToken ct = default)
        => (await GetPendingReviewsAttemptAsync(limit, ct)).Items ?? [];

    public Task<ReviewListAttempt> GetPendingReviewsAttemptAsync(
        int limit = 50, CancellationToken ct = default)
        => LoadPendingReviewsAsync(limit, null, ct);

    public Task<ReviewListAttempt> GetPendingReviewsForLibraryAttemptAsync(
        string libraryId, int limit = 50, CancellationToken ct = default)
        => LoadPendingReviewsAsync(limit, libraryId, ct);

    private async Task<ReviewListAttempt> LoadPendingReviewsAsync(int limit, string? libraryId, CancellationToken ct)
    {
        const string endpoint = "GET /review/pending";
        try
        {
            var address = string.IsNullOrWhiteSpace(libraryId)
                ? $"/review/pending?limit={limit}"
                : $"/review/pending?limit={limit}&library={Uri.EscapeDataString(libraryId)}";
            var response = await _http.GetAsync(address, ct);
            if (!response.IsSuccessStatusCode)
            {
                await RecordHttpFailureAsync(endpoint, response, ct);
                return new ReviewListAttempt(null, $"The Engine answered {(int)response.StatusCode}.");
            }

            var raw = await response.Content.ReadFromJsonAsync<List<MediaEngine.Contracts.Review.ReviewItemDto>>(
                cancellationToken: ct);
            ClearFailure(endpoint);
            return new ReviewListAttempt(raw?.Select(item => item.ToViewModel()).ToList() ?? [], null);
        }
        // Cancellation is not a failure: the caller abandoned the request. A timeout is a failure.
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return new ReviewListAttempt([], null); }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /review/pending failed");
            RecordExceptionFailure(endpoint, ex);
            return new ReviewListAttempt(null, ex.Message);
        }
    }

    public async Task<NeedsReviewListAttempt> GetNeedsReviewListAsync(
        string? libraryId, int skip, int take, bool kept = false, CancellationToken ct = default)
    {
        var query = new Dictionary<string, string?>
        {
            ["skip"] = skip.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["take"] = take.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["library"] = string.IsNullOrWhiteSpace(libraryId) ? null : libraryId,
            ["kept"] = kept ? "true" : null,
        };
        // A failed load is reported, never returned as an empty list.
        var list = await GetAsync<MediaEngine.Contracts.Review.NeedsReviewListDto>("GET /review/queue", "/review/queue", query, ct: ct);
        return list is null
            ? ct.IsCancellationRequested
                ? new NeedsReviewListAttempt(new MediaEngine.Contracts.Review.NeedsReviewListDto(), null)
                : new NeedsReviewListAttempt(null, LastError ?? "The Engine did not return the review list.")
            : new NeedsReviewListAttempt(ThroughPictureRoute(list), null);
    }

    /// <summary>
    /// Every picture on a Needs Review row (its own, its family's, the best guess and each choice) is an Engine address; the browser can only
    /// fetch it through the Dashboard's picture route (issue 988).
    /// </summary>
    private MediaEngine.Contracts.Review.NeedsReviewListDto ThroughPictureRoute(MediaEngine.Contracts.Review.NeedsReviewListDto list)
    {
        foreach (var row in list.Items)
        {
            row.CoverUrl = ProxiedPicture(row.CoverUrl);
            row.FamilyCoverUrl = ProxiedPicture(row.FamilyCoverUrl);
            if (row.BestGuess is { } guess)
            {
                guess.ImageUrl = ProxiedPicture(guess.ImageUrl);
            }

            foreach (var choice in row.Choices)
            {
                choice.ImageUrl = ProxiedPicture(choice.ImageUrl);
            }
        }

        return list;
    }

    public async Task<ReviewItemViewModel?> GetReviewItemAsync(
        Guid id, CancellationToken ct = default)
    {
        try
        {
            var item = await _http.GetFromJsonAsync<MediaEngine.Contracts.Review.ReviewItemDto>(
                $"/review/{id}", ct);
            return item?.ToViewModel();
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /review/{Id} failed", id);
            return null;
        }
    }

    public async Task<int?> GetReviewCountAsync(CancellationToken ct = default)
    {
        const string endpoint = "GET /review/count";
        try
        {
            var response = await _http.GetAsync("/review/count", ct);
            if (!response.IsSuccessStatusCode)
            {
                await RecordHttpFailureAsync(endpoint, response, ct, logAsWarning: false);
                return null;
            }

            var raw = await response.Content.ReadFromJsonAsync<MediaEngine.Contracts.Review.ReviewCountResponse>(
                cancellationToken: ct);
            ClearFailure(endpoint);
            return raw?.PendingCount;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            // Debug level: this is polled for the badge count.
            _logger.LogDebug(ex, "GET /review/count failed");
            RecordExceptionFailure(endpoint, ex, logAsWarning: false);
            return null;
        }
    }

    public async Task<bool> ResolveReviewItemAsync(
        Guid id, ReviewResolveRequestDto request, CancellationToken ct = default)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync($"/review/{id}/resolve", request, ct);
            return resp.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "POST /review/{Id}/resolve failed", id);
            return false;
        }
    }

    public async Task<bool> DismissReviewItemAsync(Guid id, CancellationToken ct = default)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync($"/review/{id}/dismiss", new { }, ct);
            return resp.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "POST /review/{Id}/dismiss failed", id);
            return false;
        }
    }

    public async Task<bool> ReopenReviewItemAsync(Guid id, CancellationToken ct = default)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync($"/review/{id}/reopen", new { }, ct);
            return resp.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "POST /review/{Id}/reopen failed", id);
            return false;
        }
    }

    public async Task<bool> SkipUniverseAsync(Guid id, CancellationToken ct = default)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync($"/review/{id}/skip-universe", new { }, ct);
            return resp.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "POST /review/{Id}/skip-universe failed", id);
            return false;
        }
    }

    public async Task<bool> ReclassifyMediaTypeAsync(
        Guid entityId, string mediaType, CancellationToken ct = default)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync(
                $"/metadata/{entityId}/reclassify",
                new { media_type = mediaType }, ct);
            if (!resp.IsSuccessStatusCode)
            {
                var error = await resp.Content.ReadAsStringAsync(ct);
                LastError = string.IsNullOrWhiteSpace(error)
                    ? $"POST /metadata/.../reclassify failed: {resp.StatusCode}"
                    : $"POST /metadata/.../reclassify failed: {resp.StatusCode} - {error}";
                return false;
            }

            return resp.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "POST /metadata/{EntityId}/reclassify failed", entityId);
            return false;
        }
    }

    // -- Persons by Collection (/persons/by-collection) ---------------------------------

    // -- Universe Graph (Chronicle Explorer) -----------------------------------

    public async Task<UniverseGraphResponse?> GetUniverseGraphAsync(
        string qid,
        int? timelineYear = null,
        string? types = null,
        string? center = null,
        int? depth = null,
        bool includeSupplementalLore = false,
        CancellationToken ct = default)
    {
        try
        {
            var url = $"universe/{Uri.EscapeDataString(qid)}/graph";
            var queryParams = new List<string>();
            if (timelineYear.HasValue)
            {
                queryParams.Add($"timeline_year={timelineYear.Value}");
            }

            if (!string.IsNullOrWhiteSpace(types))
            {
                queryParams.Add($"types={Uri.EscapeDataString(types)}");
            }

            if (!string.IsNullOrWhiteSpace(center))
            {
                queryParams.Add($"center={Uri.EscapeDataString(center)}");
            }

            if (depth.HasValue)
            {
                queryParams.Add($"depth={depth.Value}");
            }

            if (includeSupplementalLore)
            {
                queryParams.Add("include_supplemental_lore=true");
            }

            if (queryParams.Count > 0)
            {
                url += "?" + string.Join("&", queryParams);
            }

            return await _http.GetFromJsonAsync<UniverseGraphResponse>(url, ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /universe/{Qid}/graph failed", qid);
            LastError = ex.Message;
            return null;
        }
    }

    public async Task<IReadOnlyList<UniverseLoreDeltaResponse>> CheckLoreDeltaAsync(
        string qid, CancellationToken ct = default)
    {
        try
        {
            var raw = await _http.GetFromJsonAsync<List<UniverseLoreDeltaResponse>>(
                $"universe/{Uri.EscapeDataString(qid)}/lore-delta", ct);
            return raw ?? [];
        }
        catch (OperationCanceledException) { return []; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /universe/{Qid}/lore-delta failed", qid);
            LastError = ex.Message;
            return [];
        }
    }

    public async Task<IReadOnlyList<UniverseLoreSourceResponse>> GetUniverseLoreSourcesAsync(
        string qid, CancellationToken ct = default)
    {
        try
        {
            return await _http.GetFromJsonAsync<List<UniverseLoreSourceResponse>>(
                $"universe/{Uri.EscapeDataString(qid)}/lore-sources", ct) ?? [];
        }
        catch (OperationCanceledException) { return []; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /universe/{Qid}/lore-sources failed", qid);
            LastError = ex.Message;
            return [];
        }
    }

    public async Task<IReadOnlyList<UniverseLoreSourceResponse>> DiscoverUniverseLoreSourcesAsync(
        string qid, CancellationToken ct = default)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync(
                $"universe/{Uri.EscapeDataString(qid)}/lore-sources/discover", new { }, ct);
            if (!response.IsSuccessStatusCode)
            {
                return [];
            }

            return await response.Content.ReadFromJsonAsync<List<UniverseLoreSourceResponse>>(cancellationToken: ct) ?? [];
        }
        catch (OperationCanceledException) { return []; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "POST /universe/{Qid}/lore-sources/discover failed", qid);
            LastError = ex.Message;
            return [];
        }
    }

    public async Task<UniverseLoreSourceResponse?> AddUniverseLoreSourceAsync(
        string qid, UniverseLoreManualSourceRequest request, CancellationToken ct = default)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync(
                $"universe/{Uri.EscapeDataString(qid)}/lore-sources/manual", request, ct);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            return await response.Content.ReadFromJsonAsync<UniverseLoreSourceResponse>(cancellationToken: ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "POST /universe/{Qid}/lore-sources/manual failed", qid);
            LastError = ex.Message;
            return null;
        }
    }

    public Task<IReadOnlyList<UniverseLoreSourceResponse>> ApproveUniverseLoreSourceAsync(
        string qid, Guid sourceId, CancellationToken ct = default) =>
        SetUniverseLoreSourceStatusAsync(qid, sourceId, "approve", ct);

    public Task<IReadOnlyList<UniverseLoreSourceResponse>> RejectUniverseLoreSourceAsync(
        string qid, Guid sourceId, CancellationToken ct = default) =>
        SetUniverseLoreSourceStatusAsync(qid, sourceId, "reject", ct);

    public async Task<UniverseLoreEnrichResponse?> EnrichUniverseLoreAsync(
        string qid, CancellationToken ct = default)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync(
                $"universe/{Uri.EscapeDataString(qid)}/lore/enrich", new { }, ct);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            return await response.Content.ReadFromJsonAsync<UniverseLoreEnrichResponse>(cancellationToken: ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "POST /universe/{Qid}/lore/enrich failed", qid);
            LastError = ex.Message;
            return null;
        }
    }

    private async Task<IReadOnlyList<UniverseLoreSourceResponse>> SetUniverseLoreSourceStatusAsync(
        string qid,
        Guid sourceId,
        string statusAction,
        CancellationToken ct)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync(
                $"universe/{Uri.EscapeDataString(qid)}/lore-sources/{sourceId:D}/{statusAction}", new { }, ct);
            if (!response.IsSuccessStatusCode)
            {
                return [];
            }

            return await response.Content.ReadFromJsonAsync<List<UniverseLoreSourceResponse>>(cancellationToken: ct) ?? [];
        }
        catch (OperationCanceledException) { return []; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "POST /universe/{Qid}/lore-sources/{SourceId}/{StatusAction} failed", qid, sourceId, statusAction);
            LastError = ex.Message;
            return [];
        }
    }

    // -- Universe Explorer (Phase 2 modes) ------------------------------------

    public async Task<UniverseCastResponse?> GetUniverseCastAsync(string qid, CancellationToken ct = default)
    {
        try
        {
            return await _http.GetFromJsonAsync<UniverseCastResponse>(
                $"universe/{Uri.EscapeDataString(qid)}/cast", ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /universe/{Qid}/cast failed", qid);
            LastError = ex.Message;
            return null;
        }
    }

    public async Task<UniverseAdaptationTreeResponse?> GetUniverseAdaptationsAsync(string qid, CancellationToken ct = default)
    {
        try
        {
            return await _http.GetFromJsonAsync<UniverseAdaptationTreeResponse>(
                $"universe/{Uri.EscapeDataString(qid)}/adaptations", ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /universe/{Qid}/adaptations failed", qid);
            LastError = ex.Message;
            return null;
        }
    }

    public async Task<UniversePathsResponse?> FindPathsAsync(
        string qid, string fromQid, string toQid, int maxHops = 4, CancellationToken ct = default)
    {
        try
        {
            var url = $"universe/{Uri.EscapeDataString(qid)}/paths" +
                      $"?from={Uri.EscapeDataString(fromQid)}" +
                      $"&to={Uri.EscapeDataString(toQid)}" +
                      $"&maxHops={maxHops}";
            return await _http.GetFromJsonAsync<UniversePathsResponse>(url, ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /universe/{Qid}/paths failed", qid);
            LastError = ex.Message;
            return null;
        }
    }

    public async Task<UniverseFamilyTreeResponse?> GetFamilyTreeAsync(
        string qid, string characterQid, int generations = 3, CancellationToken ct = default)
    {
        try
        {
            var url = $"universe/{Uri.EscapeDataString(qid)}/family-tree" +
                      $"?character={Uri.EscapeDataString(characterQid)}" +
                      $"&generations={generations}";
            return await _http.GetFromJsonAsync<UniverseFamilyTreeResponse>(url, ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /universe/{Qid}/family-tree failed", qid);
            LastError = ex.Message;
            return null;
        }
    }

    // -- Search (/search) -----------------------------------------------------

    public async Task<SearchUniverseResponseDto?> SearchUniverseAsync(
        string query, string mediaType, int maxCandidates = 5,
        string? localAuthor = null, CancellationToken ct = default)
    {
        try
        {
            var payload = new SearchUniverseRequestDto
            {
                Query = query,
                MediaType = mediaType,
                MaxCandidates = maxCandidates,
                LocalAuthor = localAuthor,
            };
            var resp = await _http.PostAsJsonAsync("/search/universe", payload, ct);
            if (!resp.IsSuccessStatusCode)
            {
                LastError = $"POST /search/universe failed: {resp.StatusCode}";
                return null;
            }
            return await resp.Content.ReadFromJsonAsync<SearchUniverseResponseDto>(ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            LastError = ex.Message;
            _logger.LogWarning(ex, "POST /search/universe failed");
            return null;
        }
    }

    public async Task<SearchRetailResponseDto?> SearchRetailAsync(
        string query, string mediaType, int maxCandidates = 5,
        string? localTitle = null, string? localAuthor = null, string? localYear = null,
        Dictionary<string, string>? fileHints = null,
        Dictionary<string, string>? searchFields = null,
        CancellationToken ct = default)
    {
        try
        {
            var payload = new SearchRetailRequestDto
            {
                Query = query,
                MediaType = mediaType,
                MaxCandidates = maxCandidates,
                LocalTitle = localTitle,
                LocalAuthor = localAuthor,
                LocalYear = localYear,
                FileHints = fileHints,
                SearchFields = searchFields,
            };
            var resp = await _http.PostAsJsonAsync("/search/retail", payload, ct);
            if (!resp.IsSuccessStatusCode)
            {
                LastError = $"POST /search/retail failed: {resp.StatusCode}";
                return null;
            }
            return await resp.Content.ReadFromJsonAsync<SearchRetailResponseDto>(ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            LastError = ex.Message;
            _logger.LogWarning(ex, "POST /search/retail failed");
            return null;
        }
    }

    public async Task<SearchResolveResponseDto?> SearchResolveAsync(
        string query, string mediaType, int maxCandidates,
        Dictionary<string, string>? fileHints, CancellationToken ct = default)
    {
        try
        {
            var payload = new SearchResolveRequestDto
            {
                Query = query,
                MediaType = mediaType,
                MaxCandidates = maxCandidates,
                FileHints = fileHints,
            };
            var resp = await _http.PostAsJsonAsync("/search/resolve", payload, ct);
            if (!resp.IsSuccessStatusCode)
            {
                LastError = $"POST /search/resolve failed: {resp.StatusCode}";
                return null;
            }
            return await resp.Content.ReadFromJsonAsync<SearchResolveResponseDto>(ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            LastError = ex.Message;
            _logger.LogWarning(ex, "POST /search/resolve failed");
            return null;
        }
    }

    public async Task<RetailCandidateDetailDto?> GetRetailCandidateDetailAsync(
        RetailCandidateDetailRequestDto request, CancellationToken ct = default)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/search/retail/detail", request, ct);
            if (!resp.IsSuccessStatusCode)
            {
                LastError = $"POST /search/retail/detail failed: {resp.StatusCode}";
                return null;
            }
            return await resp.Content.ReadFromJsonAsync<RetailCandidateDetailDto>(ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            LastError = ex.Message;
            _logger.LogWarning(ex, "POST /search/retail/detail failed");
            return null;
        }
    }

    public async Task<ItemCanonicalSearchResponseDto?> SearchItemCanonicalAsync(
        Guid entityId, ItemCanonicalSearchRequestDto request, CancellationToken ct = default)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync($"/library/items/{entityId}/canonical-search", request, ct);
            if (!resp.IsSuccessStatusCode)
            {
                var error = await resp.Content.ReadAsStringAsync(ct);
                LastError = string.IsNullOrWhiteSpace(error)
                    ? $"POST /library/items/.../canonical-search failed: {resp.StatusCode}"
                    : $"POST /library/items/.../canonical-search failed: {resp.StatusCode} - {error}";
                return null;
            }

            return await resp.Content.ReadFromJsonAsync<ItemCanonicalSearchResponseDto>(ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            LastError = ex.Message;
            _logger.LogWarning(ex, "POST /library/items/{EntityId}/canonical-search failed", entityId);
            return null;
        }
    }

    public async Task<ItemCanonicalApplyResponseDto?> ApplyItemCanonicalAsync(
        Guid entityId, ItemCanonicalApplyRequestDto request, CancellationToken ct = default)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync($"/library/items/{entityId}/canonical-apply", request, ct);
            if (!resp.IsSuccessStatusCode)
            {
                LastError = $"POST /library/items/.../canonical-apply failed: {resp.StatusCode}";
                return null;
            }

            return await resp.Content.ReadFromJsonAsync<ItemCanonicalApplyResponseDto>(ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            LastError = ex.Message;
            _logger.LogWarning(ex, "POST /library/items/{EntityId}/canonical-apply failed", entityId);
            return null;
        }
    }

    public async Task<ItemCanonicalApplyResponseDto?> ReplaceRetailMatchAsync(
        Guid entityId, ReplaceRetailMatchRequestDto request, CancellationToken ct = default)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync($"/library/items/{entityId}/retail-match", request, ct);
            if (!resp.IsSuccessStatusCode)
            {
                var error = await resp.Content.ReadAsStringAsync(ct);
                LastError = string.IsNullOrWhiteSpace(error)
                    ? $"POST /library/items/.../retail-match failed: {resp.StatusCode}"
                    : $"POST /library/items/.../retail-match failed: {resp.StatusCode} - {error}";
                return null;
            }

            return await resp.Content.ReadFromJsonAsync<ItemCanonicalApplyResponseDto>(ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            LastError = ex.Message;
            _logger.LogWarning(ex, "POST /library/items/{EntityId}/retail-match failed", entityId);
            return null;
        }
    }

    public Task<RetailMatchMovePreviewDto?> PreviewRetailMatchAsync(
        Guid entityId, ReplaceRetailMatchRequestDto request, CancellationToken ct = default) =>
        PostAsync<ReplaceRetailMatchRequestDto, RetailMatchMovePreviewDto>(
            "POST /library/items/{entityId}/retail-match-preview",
            $"/library/items/{entityId}/retail-match-preview", request, ct: ct);

    public async Task<ItemCanonicalApplyResponseDto?> ReplaceWikidataMatchAsync(
        Guid entityId, ReplaceWikidataMatchRequestDto request, CancellationToken ct = default)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync($"/library/items/{entityId}/wikidata-match", request, ct);
            if (!resp.IsSuccessStatusCode)
            {
                var error = await resp.Content.ReadAsStringAsync(ct);
                LastError = string.IsNullOrWhiteSpace(error)
                    ? $"POST /library/items/.../wikidata-match failed: {resp.StatusCode}"
                    : $"POST /library/items/.../wikidata-match failed: {resp.StatusCode} - {error}";
                return null;
            }

            return await resp.Content.ReadFromJsonAsync<ItemCanonicalApplyResponseDto>(ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            LastError = ex.Message;
            _logger.LogWarning(ex, "POST /library/items/{EntityId}/wikidata-match failed", entityId);
            return null;
        }
    }

    public async Task<(List<LibraryItemHistoryDto> Items, string? Error)> GetItemHistoryWithStatusAsync(
        Guid entityId, CancellationToken ct = default, bool detailed = false, long? beforeId = null)
    {
        try
        {
            var result = await _http.GetFromJsonAsync<List<MediaEngine.Contracts.Items.LibraryItemHistoryDto>>(
                $"/library/items/{entityId}/history?detailed={detailed}" +
                (beforeId is { } cursor ? $"&beforeId={cursor}" : ""), ct);
            return (result?.Select(item => new LibraryItemHistoryDto
            {
                Id = item.Id,
                EntityId = item.EntityId,
                OccurredAt = item.OccurredAt,
                EventType = item.EventType,
                Label = item.Label,
                Detail = item.Detail,
                Category = item.Category,
                ActorLabel = item.ActorLabel,
            }).ToList() ?? [], null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return ([], "History loading was cancelled."); }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /library/items/{EntityId}/history failed", entityId);
            return ([], ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden }
                ? "You do not have permission to view this item's history."
                : "History could not be loaded. Try again later.");
        }
    }

    public string? LastError
    {
        get => _failureState.LastError;
        private set => _failureState.SetError(value);
    }

    public int? LastStatusCode => _failureState.LastStatusCode;

    public string? LastFailedEndpoint => _failureState.LastFailedEndpoint;

    public string? LastFailureKind => _failureState.LastFailureKind;

    public TimeSpan? LastRetryAfter => _failureState.LastRetryAfter;

    private void ClearFailure(string endpoint)
        => _failureState.Clear(endpoint);

    private async Task RecordHttpFailureAsync(
        string endpoint,
        HttpResponseMessage response,
        CancellationToken ct,
        bool logAsWarning = true)
        => await _failureState.RecordHttpFailureAsync(endpoint, response, _logger, ct, logAsWarning);

    private void RecordExceptionFailure(string endpoint, Exception ex, bool logAsWarning = true)
        => _failureState.RecordExceptionFailure(endpoint, ex, _logger, logAsWarning);

    // ------------------------------------------------------------------------------------------------
    // MIGRATION RECIPE (stage 5B wave 2)
    // ------------------------------------------------------------------------------------------------
    // This file hand-writes the same HTTP envelope ~270 more times. The five helpers below extract the
    // "endpoint-label" envelope variant — the one used by SendPlayerCommandAsync, PostPlayerHeartbeatAsync,
    // and ReplacePlayerQueueAsync (migrated here as the wave 1 proof). Apply this decision table mechanically;
    // do not invent new shapes without escalating.
    //
    // Recognize the envelope variant a method uses, then transform it:
    //
    //   Shape found in the method                                              | Replace with
    //   -------------------------------------------------------------------------------------------------------
    //   GetFromJsonAsync<T>(url, ct) directly (no manual status check), single | GetAsync<T>(label, path, query, ct)
    //   catch(Exception) -> RecordExceptionFailure only, e.g.                  |   (returns T?; if the method currently
    //   GetAudiobookListenHistoryAsync, GetAudiobookChapterTitleOverridesAsync |   falls back to [] / a default value on
    //   GetAudiobookChapterTitleOverridesAsync, GetEncodeJobsAsync            |   null, use the GetAsync<T>(label, path,
    //                                                                         |   fallback, query, ct) overload instead.)
    //   -------------------------------------------------------------------------------------------------------
    //   PostAsJsonAsync + manual IsSuccessStatusCode check + ReadFromJsonAsync | PostAsync<TReq,TRes>(label, path, body, ct)
    //   for the typed result, e.g. SendPlayerCommandAsync, PostPlayerHeartbeat |
    //   Async, PostPlayerMutationAsync, TriggerRescanAsync, UpsertAudiobook...   |
    //   -------------------------------------------------------------------------------------------------------
    //   PostAsJsonAsync + manual IsSuccessStatusCode check, no response body   | PostAsync<TReq>(label, path, body, ct)
    //   read, returns bool, e.g. TriggerRescanAsync, CancelEncodeJobAsync     |   (bool-returning overload)
    //   -------------------------------------------------------------------------------------------------------
    //   DeleteAsync(url, ct) + manual IsSuccessStatusCode check, returns bool, | DeleteAsync(label, path, ct)
    //   e.g. DeleteAudiobookChapterTitleOverrideAsync                         |
    //   Async                                                                 |
    //   -------------------------------------------------------------------------------------------------------
    //   PutAsJsonAsync + manual IsSuccessStatusCode check, returns bool       | PutAsync<TReq>(label, path, body, ct)
    //                                                                         |   ONLY if the method already follows the
    //                                                                         |   endpoint-label + RecordHttpFailureAsync/
    //                                                                         |   ClearFailure/RecordExceptionFailure
    //                                                                         |   pattern. As of wave 1, NO existing PUT
    //                                                                         |   method does — see "NOT covered" below.
    //                                                                         |   Do not point a LastError-only PUT method
    //                                                                         |   at this helper without a deliberate,
    //                                                                         |   reviewed decision to add failure-state
    //                                                                         |   bookkeeping that did not exist before.
    //
    // Mechanical steps once a method matches a row above:
    //   1. Delete the `const string endpoint = "..."` local (it becomes the helper's first argument).
    //   2. Replace the whole try/catch body with a single expression-bodied call to the matching helper,
    //      passing the same path string(s) the method already builds (including any interpolated
    //      {workId}/{assetId} segments and query-string suffixes — do not change the wire path).
    //   3. If the method builds a query string by hand (e.g. `var suffix = "?" + string.Join("&", query)`),
    //      convert it to an `IReadOnlyDictionary<string, string?>` and let BuildEndpointPath assemble it —
    //      do NOT silently drop a query parameter or reorder it in a way that changes the escaped output.
    //   4. If the method passes `logAsWarning: false` to RecordHttpFailureAsync/RecordExceptionFailure today
    //      (e.g. GetReviewCountAsync), pass the same `logAsWarning: false` through to the helper call —
    //      the default is `true` to match the majority shape (and the three wave-1 proof methods).
    //   5. Keep the async method non-async (`=>` expression body returning the helper's Task) exactly like
    //      the three migrated methods here — do not add a redundant `async`/`await` wrapper.
    //
    // Envelope variants this file ALSO contains that these helpers deliberately do NOT cover — leave these
    // methods hand-written, do not force them onto the helpers above:
    //   - "LastError-only" shape (the majority of PUT methods, e.g.
    //     SaveTranscodingSettingsAsync, UpdatePlaybackSettingsAsync, TestPathAsync): sets `LastError` directly
    //     via the property setter, never touches `_failureState.RecordHttpFailureAsync`/`ClearFailure`/
    //     `RecordExceptionFailure`, so `LastFailedEndpoint`/`LastFailureKind`/`LastStatusCode` are never
    //     populated for these calls today. Routing them through PutAsync<TReq>/PostAsync<TReq,TRes> would
    //     start populating those fields — an observable behavior change, not a mechanical rename. Only do
    //     this as an explicit, reviewed decision (and note it in the stage 5B write-up), never silently.
    //   - "Manual GetAsync + explicit status check" GET shape (e.g. GetReviewCountAsync,
    //     GetPlaybackManifestAsync): uses `_http.GetAsync` + `IsSuccessStatusCode` + `RecordHttpFailureAsync`
    //     instead of relying on GetFromJsonAsync's auto-throw, often because it also projects the DTO into a
    //     scalar (e.g. `raw?.PendingCount ?? 0`) or needs the raw response for other reasons. GetAsync<T> here
    //     mirrors the auto-throw shape instead, because that is what most GET methods use and it is what
    //     keeps `LastFailureKind` classification (not_found/unauthorized/http_failure vs
    //     engine_unavailable/unexpected_failure) identical to today. Do not mechanically retarget shape-2 GETs
    //     at GetAsync<T> — the failure classification would silently change.
    //   - Methods with no failure-state bookkeeping at all: a single
    //     catch(Exception) that only logs and returns false/null, never calling ClearFailure/
    //     RecordHttpFailureAsync/RecordExceptionFailure. Leave these as-is unless deliberately upgrading them.
    //   - Methods whose catch(Exception) interpolates additional structured arguments beyond the endpoint
    //     label (e.g. `_logger.LogDebug(ex, "GET /player/audiobooks/{WorkId}/history failed", workId)`): the
    //     helpers below only log `"{Endpoint} failed"` with the endpoint label as the sole argument. Losing
    //     the extra structured arg is usually acceptable (the id is still visible as literal route text in
    //     the endpoint label string), but if a call site depends on the structured field for log queries,
    //     leave it hand-written instead of silently flattening it.
    //   - RunDevHarnessAsync: returns full diagnostic payload (status, body, timing) on both success AND
    //     failure paths and never returns a bare null/false/default on error. Not helper-shaped; leave as-is.
    //   - Endpoints reading the emerging application/problem+json body for anything beyond title/detail
    //     (stage 5A is concurrently migrating error shapes): RecordHttpFailureAsync already tolerates both
    //     ProblemDetails (title/detail/traceId) and plain free-text bodies via
    //     EngineApiFailureState.ReadProblemSummaryAsync, which falls back to the raw string on any parse
    //     failure — the helpers below inherit that tolerance for free and require no extra parsing.
    // ------------------------------------------------------------------------------------------------

    /// <summary>
    /// GET envelope: calls <c>GetFromJsonAsync&lt;T&gt;</c> directly (relying on it to throw on a non-success
    /// status) and reports failures through <see cref="RecordExceptionFailure(string, Exception, bool)"/> only —
    /// this mirrors the majority "auto-throw" GET shape already used by e.g. GetAudiobookListenHistoryAsync.
    /// See the "manual GetAsync + explicit status check" note above for the GET shape this does NOT cover.
    /// </summary>
    private async Task<T?> GetAsync<T>(
        string endpointLabel,
        string path,
        IReadOnlyDictionary<string, string?>? query = null,
        bool logAsWarning = true,
        CancellationToken ct = default)
    {
        try
        {
            var result = await _http.GetFromJsonAsync<T>(BuildEndpointPath(path, query), ct);
            ClearFailure(endpointLabel);
            return result;
        }
        catch (OperationCanceledException) { return default; }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "{Endpoint} failed", endpointLabel);
            RecordExceptionFailure(endpointLabel, ex, logAsWarning);
            return default;
        }
    }

    /// <summary>
    /// Overload for GET methods that fall back to a non-null default (commonly <c>[]</c>) instead of
    /// returning null on failure/cancellation, e.g. GetEncodeJobsAsync's <c>?? []</c>.
    /// </summary>
    private async Task<T> GetAsync<T>(
        string endpointLabel,
        string path,
        Func<T> fallback,
        IReadOnlyDictionary<string, string?>? query = null,
        bool logAsWarning = true,
        CancellationToken ct = default)
    {
        var result = await GetAsync<T>(endpointLabel, path, query, logAsWarning, ct);
        return result is null ? fallback() : result;
    }

    private async Task<string?> GetRawTextAsync(string endpointLabel, string path, CancellationToken ct)
    {
        try
        {
            using var response = await _http.GetAsync(path, ct);
            if (!response.IsSuccessStatusCode)
            {
                await RecordHttpFailureAsync(endpointLabel, response, ct, logAsWarning: false);
                return null;
            }

            var content = await response.Content.ReadAsStringAsync(ct);
            ClearFailure(endpointLabel);
            return content;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "{Endpoint} failed", endpointLabel);
            RecordExceptionFailure(endpointLabel, ex, logAsWarning: false);
            return null;
        }
    }

    /// <summary>
    /// POST envelope with a typed JSON response body. This is the shape proven by the wave 1 migration of
    /// SendPlayerCommandAsync, PostPlayerHeartbeatAsync, and ReplacePlayerQueueAsync (via PostPlayerMutationAsync).
    /// </summary>
    private async Task<TRes?> PostAsync<TReq, TRes>(
        string endpointLabel,
        string path,
        TReq body,
        bool logAsWarning = true,
        CancellationToken ct = default)
    {
        try
        {
            var response = await _http.PostAsJsonAsync(path, body, ct);
            if (!response.IsSuccessStatusCode)
            {
                await RecordHttpFailureAsync(endpointLabel, response, ct, logAsWarning);
                return default;
            }

            var result = await response.Content.ReadFromJsonAsync<TRes>(cancellationToken: ct);
            ClearFailure(endpointLabel);
            return result;
        }
        catch (OperationCanceledException) { return default; }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "{Endpoint} failed", endpointLabel);
            RecordExceptionFailure(endpointLabel, ex, logAsWarning);
            return default;
        }
    }

    /// <summary>
    /// Fire-and-check POST envelope for methods that only need a success/failure bool, e.g. TriggerRescanAsync.
    /// </summary>
    private async Task<bool> PostAsync<TReq>(
        string endpointLabel,
        string path,
        TReq body,
        bool logAsWarning = true,
        CancellationToken ct = default)
    {
        try
        {
            var response = await _http.PostAsJsonAsync(path, body, ct);
            if (!response.IsSuccessStatusCode)
            {
                await RecordHttpFailureAsync(endpointLabel, response, ct, logAsWarning);
                return false;
            }

            ClearFailure(endpointLabel);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "{Endpoint} failed", endpointLabel);
            RecordExceptionFailure(endpointLabel, ex, logAsWarning);
            return false;
        }
    }

    /// <summary>
    /// PUT envelope matching the endpoint-label pattern (see the recipe note above: no current PUT method
    /// actually uses this shape yet — every PUT today uses the "LastError-only" variant instead).
    /// Provided so wave 2 has it available for any PUT this pattern legitimately applies to, and so future
    /// endpoints don't reinvent it. Do not point an existing LastError-only PUT at this without a deliberate
    /// decision to add failure-state bookkeeping that was not there before.
    /// </summary>
    private async Task<bool> PutAsync<TReq>(
        string endpointLabel,
        string path,
        TReq body,
        bool logAsWarning = true,
        CancellationToken ct = default)
    {
        try
        {
            var response = await _http.PutAsJsonAsync(path, body, ct);
            if (!response.IsSuccessStatusCode)
            {
                await RecordHttpFailureAsync(endpointLabel, response, ct, logAsWarning);
                return false;
            }

            ClearFailure(endpointLabel);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "{Endpoint} failed", endpointLabel);
            RecordExceptionFailure(endpointLabel, ex, logAsWarning);
            return false;
        }
    }

    private async Task<TRes?> PutAsync<TReq, TRes>(
        string endpointLabel,
        string path,
        TReq body,
        bool logAsWarning = true,
        CancellationToken ct = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, path)
            {
                Content = JsonContent.Create(body),
            };
            using var response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                await RecordHttpFailureAsync(endpointLabel, response, ct, logAsWarning);
                return default;
            }

            var result = await response.Content.ReadFromJsonAsync<TRes>(cancellationToken: ct);
            ClearFailure(endpointLabel);
            return result;
        }
        catch (OperationCanceledException) { return default; }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "{Endpoint} failed", endpointLabel);
            RecordExceptionFailure(endpointLabel, ex, logAsWarning);
            return default;
        }
    }

    /// <summary>
    /// DELETE envelope matching e.g. DeleteAudiobookChapterTitleOverrideAsync.
    /// </summary>
    private async Task<bool> DeleteAsync(
        string endpointLabel,
        string path,
        bool logAsWarning = true,
        CancellationToken ct = default)
    {
        try
        {
            var response = await _http.DeleteAsync(path, ct);
            if (!response.IsSuccessStatusCode)
            {
                await RecordHttpFailureAsync(endpointLabel, response, ct, logAsWarning);
                return false;
            }

            ClearFailure(endpointLabel);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "{Endpoint} failed", endpointLabel);
            RecordExceptionFailure(endpointLabel, ex, logAsWarning);
            return false;
        }
    }

    private static string BuildEndpointPath(string path, IReadOnlyDictionary<string, string?>? query)
    {
        var normalizedPath = string.IsNullOrWhiteSpace(path)
            ? "/"
            : path.StartsWith("/", StringComparison.Ordinal) ? path : $"/{path}";

        if (query is null || query.Count == 0)
        {
            return normalizedPath;
        }

        var parts = query
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
            .Select(pair => $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value!)}")
            .ToArray();

        return parts.Length == 0
            ? normalizedPath
            : $"{normalizedPath}?{string.Join("&", parts)}";
    }

    private static string SummarizeResponseBody(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return "Request failed";
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                var error = TryGetString(doc.RootElement, "error");
                var title = TryGetString(doc.RootElement, "title");
                var detail = TryGetString(doc.RootElement, "detail");
                var summary = string.Join(" ", new[] { error, title, detail }
                    .Where(static part => !string.IsNullOrWhiteSpace(part)));

                if (!string.IsNullOrWhiteSpace(summary))
                {
                    return summary;
                }
            }
        }
        catch (JsonException)
        {
            // Non-JSON harness responses are expected for the HTML integration report.
        }

        var compact = body.ReplaceLineEndings(" ").Trim();
        return compact.Length <= 500 ? compact : $"{compact[..500]}...";
    }

    private static async Task<string> ReadProblemSummaryAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var raw = await response.Content.ReadAsStringAsync(ct);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return response.ReasonPhrase ?? "Request failed";
        }

        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return raw;
            }

            var title = TryGetString(doc.RootElement, "title");
            var detail = TryGetString(doc.RootElement, "detail");
            var traceId = TryGetString(doc.RootElement, "traceId") ?? TryGetString(doc.RootElement, "trace_id");
            var parts = new[] { title, detail, string.IsNullOrWhiteSpace(traceId) ? null : $"Trace: {traceId}" }
                .Where(static part => !string.IsNullOrWhiteSpace(part));
            var summary = string.Join(" ", parts);
            return string.IsNullOrWhiteSpace(summary) ? raw : summary;
        }
        catch (JsonException)
        {
            return raw;
        }
    }

    /// <summary>The problem's <c>detail</c> text alone (the reason an action was refused), or null when the body has none.</summary>
    private static async Task<string?> ReadProblemDetailAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var raw = await response.Content.ReadAsStringAsync(ct);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(raw);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                ? TryGetString(doc.RootElement, "detail")
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? TryGetString(JsonElement element, string propertyName)
        => element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    // -- Private mapping -------------------------------------------------------

    private void NormalizeCollectionGroupDetail(CollectionGroupDetailViewModel? detail)
    {
        if (detail is null)
        {
            return;
        }

        if (detail.CoverUrl is not null)
        {
            detail.CoverUrl = AbsoluteUrl(detail.CoverUrl);
        }

        if (detail.BackgroundUrl is not null)
        {
            detail.BackgroundUrl = AbsoluteUrl(detail.BackgroundUrl);
        }

        if (detail.BannerUrl is not null)
        {
            detail.BannerUrl = AbsoluteUrl(detail.BannerUrl);
        }

        if (detail.HeroUrl is not null)
        {
            detail.HeroUrl = AbsoluteUrl(detail.HeroUrl);
        }

        if (detail.LogoUrl is not null)
        {
            detail.LogoUrl = AbsoluteUrl(detail.LogoUrl);
        }

        if (detail.ArtistPhotoUrl is not null)
        {
            detail.ArtistPhotoUrl = AbsoluteUrl(detail.ArtistPhotoUrl);
        }

        detail.TopCast = NormalizeCastCredits(detail.TopCast);

        foreach (var season in detail.Seasons)
        {
            if (season.CoverUrl is not null)
            {
                season.CoverUrl = AbsoluteUrl(season.CoverUrl);
            }

            foreach (var episode in season.Episodes)
            {
                NormalizeCollectionGroupWork(episode);
            }
        }

        foreach (var work in detail.Works)
        {
            NormalizeCollectionGroupWork(work);
        }
    }

    private void NormalizeCollectionGroupWork(CollectionGroupWorkDto work)
    {
        if (work.CoverUrl is not null)
        {
            work.CoverUrl = AbsoluteUrl(work.CoverUrl);
        }

        if (work.BackgroundUrl is not null)
        {
            work.BackgroundUrl = AbsoluteUrl(work.BackgroundUrl);
        }

        if (work.BannerUrl is not null)
        {
            work.BannerUrl = AbsoluteUrl(work.BannerUrl);
        }

        if (work.HeroUrl is not null)
        {
            work.HeroUrl = AbsoluteUrl(work.HeroUrl);
        }
    }

    private List<CastCreditDto> NormalizeCastCredits(IEnumerable<CastCreditDto>? castCredits)
    {
        if (castCredits is null)
        {
            return [];
        }

        return castCredits.Select(cast => new CastCreditDto
        {
            PersonId = cast.PersonId,
            Name = cast.Name,
            WikidataQid = cast.WikidataQid,
            HeadshotUrl = string.IsNullOrWhiteSpace(cast.HeadshotUrl)
                ? cast.HeadshotUrl
                : AbsoluteUrl(cast.HeadshotUrl),
            Characters = cast.Characters.Select(character => new CharacterPortrayalDto
            {
                FictionalEntityId = character.FictionalEntityId,
                CharacterName = character.CharacterName,
                CharacterQid = character.CharacterQid,
                PortraitUrl = string.IsNullOrWhiteSpace(character.PortraitUrl)
                    ? character.PortraitUrl
                    : AbsoluteUrl(character.PortraitUrl),
            }).ToList(),
        }).ToList();
    }

    private DisplayPageDto? NormalizeDisplayPage(DisplayPageDto? page)
    {
        if (page is null)
        {
            return null;
        }

        return page with
        {
            Hero = page.Hero is null ? null : NormalizeDisplayHero(page.Hero),
            Spotlights = page.Spotlights.Select(NormalizeDisplayHero).ToList(),
            Shelves = page.Shelves
                .Select(shelf => shelf with { Items = shelf.Items.Select(NormalizeDisplayCard).ToList() })
                .ToList(),
            Catalog = page.Catalog.Select(NormalizeDisplayCard).ToList(),
        };
    }

    private DisplayHeroDto NormalizeDisplayHero(DisplayHeroDto hero) => hero with
    {
        Artwork = NormalizeDisplayArtwork(hero.Artwork),
        PreviewItems = hero.PreviewItems.Select(NormalizeDisplayPreviewItem).ToList(),
    };

    private DisplayCardDto NormalizeDisplayCard(DisplayCardDto card) =>
        card with
        {
            Artwork = NormalizeDisplayArtwork(card.Artwork),
            PreviewItems = card.PreviewItems.Select(NormalizeDisplayPreviewItem).ToList(),
        };

    private DisplayCardPreviewItemDto NormalizeDisplayPreviewItem(DisplayCardPreviewItemDto item) =>
        item with { ImageUrl = AbsoluteUrl(item.ImageUrl) };

    private DisplayArtworkDto NormalizeDisplayArtwork(DisplayArtworkDto artwork) =>
        artwork with
        {
            CoverUrl = artwork.CoverUrl is null ? null : AbsoluteUrl(artwork.CoverUrl),
            CoverSmallUrl = artwork.CoverSmallUrl is null ? null : AbsoluteUrl(artwork.CoverSmallUrl),
            CoverMediumUrl = artwork.CoverMediumUrl is null ? null : AbsoluteUrl(artwork.CoverMediumUrl),
            CoverLargeUrl = artwork.CoverLargeUrl is null ? null : AbsoluteUrl(artwork.CoverLargeUrl),
            SquareUrl = artwork.SquareUrl is null ? null : AbsoluteUrl(artwork.SquareUrl),
            SquareSmallUrl = artwork.SquareSmallUrl is null ? null : AbsoluteUrl(artwork.SquareSmallUrl),
            SquareMediumUrl = artwork.SquareMediumUrl is null ? null : AbsoluteUrl(artwork.SquareMediumUrl),
            SquareLargeUrl = artwork.SquareLargeUrl is null ? null : AbsoluteUrl(artwork.SquareLargeUrl),
            BannerUrl = artwork.BannerUrl is null ? null : AbsoluteUrl(artwork.BannerUrl),
            BannerSmallUrl = artwork.BannerSmallUrl is null ? null : AbsoluteUrl(artwork.BannerSmallUrl),
            BannerMediumUrl = artwork.BannerMediumUrl is null ? null : AbsoluteUrl(artwork.BannerMediumUrl),
            BannerLargeUrl = artwork.BannerLargeUrl is null ? null : AbsoluteUrl(artwork.BannerLargeUrl),
            BackgroundUrl = artwork.BackgroundUrl is null ? null : AbsoluteUrl(artwork.BackgroundUrl),
            BackgroundSmallUrl = artwork.BackgroundSmallUrl is null ? null : AbsoluteUrl(artwork.BackgroundSmallUrl),
            BackgroundMediumUrl = artwork.BackgroundMediumUrl is null ? null : AbsoluteUrl(artwork.BackgroundMediumUrl),
            BackgroundLargeUrl = artwork.BackgroundLargeUrl is null ? null : AbsoluteUrl(artwork.BackgroundLargeUrl),
            LogoUrl = artwork.LogoUrl is null ? null : AbsoluteUrl(artwork.LogoUrl),
        };

    private DetailPageViewModel NormalizeDetailArtwork(DetailPageViewModel detail)
    {
        var artwork = detail.Artwork;
        return new DetailPageViewModel
        {
            Id = detail.Id,
            EntityType = detail.EntityType,
            PresentationContext = detail.PresentationContext,
            EditorTarget = detail.EditorTarget,
            Title = detail.Title,
            Subtitle = detail.Subtitle,
            Tagline = detail.Tagline,
            SecondaryTitleText = detail.SecondaryTitleText,
            SecondaryTitleTextKind = detail.SecondaryTitleTextKind,
            SecondaryTitleTextHasMore = detail.SecondaryTitleTextHasMore,
            Description = detail.Description,
            DescriptionAttribution = detail.DescriptionAttribution,
            SourceLinks = detail.SourceLinks,
            TitleLinks = detail.TitleLinks,
            PersonDetails = NormalizePersonDetails(detail.PersonDetails),
            Facts = detail.Facts,
            Artwork = new ArtworkSet
            {
                EmbeddedTitle = artwork.EmbeddedTitle,
                BackdropUrl = NormalizeOptionalUrl(artwork.BackdropUrl),
                BannerUrl = NormalizeOptionalUrl(artwork.BannerUrl),
                PosterUrl = NormalizeOptionalUrl(artwork.PosterUrl),
                CoverUrl = NormalizeOptionalUrl(artwork.CoverUrl),
                LogoUrl = NormalizeOptionalUrl(artwork.LogoUrl),
                PortraitUrl = NormalizeOptionalUrl(artwork.PortraitUrl),
                RelatedArtworkUrls = artwork.RelatedArtworkUrls.Select(AbsoluteUrl).ToList(),
                DominantColors = artwork.DominantColors,
                PrimaryColor = artwork.PrimaryColor,
                SecondaryColor = artwork.SecondaryColor,
                AccentColor = artwork.AccentColor,
                HeroArtwork = NormalizeHeroArtwork(artwork.HeroArtwork),
                PresentationMode = artwork.PresentationMode,
                Source = artwork.Source,
            },
            HeroBrand = NormalizeHeroBrand(detail.HeroBrand),
            Progress = detail.Progress,
            OwnedFormats = detail.OwnedFormats.Select(format => new OwnedFormatViewModel
            {
                Id = format.Id,
                FormatType = format.FormatType,
                DisplayName = format.DisplayName,
                CoverUrl = NormalizeOptionalUrl(format.CoverUrl),
                EditionTitle = format.EditionTitle,
                Publisher = format.Publisher,
                ReleaseDate = format.ReleaseDate,
                PrimaryContributor = format.PrimaryContributor,
                FileFormat = format.FileFormat,
                Runtime = format.Runtime,
                PageCount = format.PageCount,
                ChapterCount = format.ChapterCount,
                Progress = format.Progress,
                Actions = format.Actions,
            }).ToList(),
            MultiFormatState = detail.MultiFormatState,
            SequencePlacement = NormalizeSequencePlacement(detail.SequencePlacement),
            UniverseLink = detail.UniverseLink,
            Metadata = detail.Metadata,
            PrimaryActions = detail.PrimaryActions,
            SecondaryActions = detail.SecondaryActions,
            OverflowActions = detail.OverflowActions,
            ContributorGroups = detail.ContributorGroups.Select(NormalizeCreditGroup).ToList(),
            PreviewContributors = detail.PreviewContributors.Select(NormalizeCredit).ToList(),
            Tabs = detail.Tabs,
            PrimaryModule = detail.PrimaryModule,
            MusicAlbumCompanion = NormalizeMusicAlbumCompanion(detail.MusicAlbumCompanion),
            MediaGroups = detail.MediaGroups.Select(group => new MediaGroupingViewModel
            {
                Key = group.Key,
                Title = group.Title,
                OwnedCount = group.OwnedCount,
                TotalCount = group.TotalCount,
                MissingCount = group.MissingCount,
                CompletionPercent = group.CompletionPercent,
                InitiallyCollapsed = group.InitiallyCollapsed,
                Items = group.Items.Select(item => new MediaGroupingItemViewModel
                {
                    Id = item.Id,
                    EntityType = item.EntityType,
                    Title = item.Title,
                    Subtitle = item.Subtitle,
                    Description = item.Description,
                    ArtworkUrl = NormalizeOptionalUrl(item.ArtworkUrl),
                    TrackNumber = item.TrackNumber,
                    Duration = item.Duration,
                    DurationSeconds = item.DurationSeconds,
                    Artist = item.Artist,
                    AssetId = item.AssetId,
                    ChapterIndex = item.ChapterIndex,
                    StartSeconds = item.StartSeconds,
                    EndSeconds = item.EndSeconds,
                    ResumePositionSeconds = item.ResumePositionSeconds,
                    IsExplicit = item.IsExplicit,
                    Quality = item.Quality,
                    ProgressPercent = item.ProgressPercent,
                    Lane = item.Lane,
                    Year = item.Year,
                    Roles = item.Roles,
                    Metadata = item.Metadata,
                    Actions = item.Actions,
                    IsOwned = item.IsOwned,
                    IsFavorite = item.IsFavorite,
                    ProgressState = item.ProgressState,
                }).ToList(),
            }).ToList(),
            LibraryStatus = detail.LibraryStatus,
            // The parts the Engine adds after composing the page. This copy is built field by field, so each of these has to be named here or the
            // page never receives it (the Extras row, the Your copy row and the Unmatched actions were lost this way: issue 1242).
            UsesEpisodeArtwork = detail.UsesEpisodeArtwork,
            FullContributorGroups = detail.FullContributorGroups.Select(NormalizeCreditGroup).ToList(),
            PersonalStatus = detail.PersonalStatus,
            IsUnmatched = detail.IsUnmatched,
            UnmatchedAssets = detail.UnmatchedAssets,
            Extras = detail.Extras,
            ExtrasCardsPerGroup = detail.ExtrasCardsPerGroup,
            YourCopy = detail.YourCopy,
            CollectionInfo = detail.CollectionInfo,
        };
    }

    private MusicAlbumCompanionViewModel? NormalizeMusicAlbumCompanion(MusicAlbumCompanionViewModel? companion)
        => companion is null
            ? null
            : new MusicAlbumCompanionViewModel
            {
                PrimaryArtistId = companion.PrimaryArtistId,
                PrimaryArtistName = companion.PrimaryArtistName,
                PrimaryArtistRoute = companion.PrimaryArtistRoute,
                MoreByAlbums = companion.MoreByAlbums.Select(album => new MusicAlbumPreviewViewModel
                {
                    Id = album.Id,
                    Title = album.Title,
                    Year = album.Year,
                    ArtworkUrl = NormalizeOptionalUrl(album.ArtworkUrl),
                    Route = album.Route,
                }).ToList(),
            };

    private HeroArtworkViewModel NormalizeHeroArtwork(HeroArtworkViewModel? heroArtwork)
    {
        if (heroArtwork is null)
        {
            return new HeroArtworkViewModel();
        }

        return new HeroArtworkViewModel
        {
            Url = NormalizeOptionalUrl(heroArtwork.Url),
            SmallUrl = NormalizeOptionalUrl(heroArtwork.SmallUrl),
            MediumUrl = NormalizeOptionalUrl(heroArtwork.MediumUrl),
            LargeUrl = NormalizeOptionalUrl(heroArtwork.LargeUrl),
            Mode = heroArtwork.Mode,
            HasImage = heroArtwork.HasImage && !string.IsNullOrWhiteSpace(heroArtwork.Url),
            AspectRatio = heroArtwork.AspectRatio,
            BackgroundPosition = heroArtwork.BackgroundPosition,
            MobilePosition = heroArtwork.MobilePosition,
        };
    }

    private HeroBrandViewModel? NormalizeHeroBrand(HeroBrandViewModel? heroBrand)
    {
        if (heroBrand is null)
        {
            return null;
        }

        var imageUrl = NormalizeOptionalUrl(heroBrand.ImageUrl)
            ?? _streamingServiceLogos.ResolveLogoPath(heroBrand.Label);

        return new HeroBrandViewModel
        {
            Label = heroBrand.Label,
            ImageUrl = imageUrl,
        };
    }

    private PersonDetailFacts? NormalizePersonDetails(PersonDetailFacts? details)
    {
        if (details is null)
        {
            return null;
        }

        return new PersonDetailFacts
        {
            WikidataQid = details.WikidataQid,
            WikidataUrl = details.WikidataUrl,
            Biography = details.Biography,
            Occupation = details.Occupation,
            Roles = details.Roles,
            DateOfBirth = details.DateOfBirth,
            DateOfDeath = details.DateOfDeath,
            PlaceOfBirth = details.PlaceOfBirth,
            PlaceOfDeath = details.PlaceOfDeath,
            Nationality = details.Nationality,
            IsPseudonym = details.IsPseudonym,
            IsGroup = details.IsGroup,
            CreatedAt = details.CreatedAt,
            EnrichedAt = details.EnrichedAt,
            ExternalLinks = details.ExternalLinks,
            Aliases = details.Aliases.Select(NormalizePersonRelatedLink).ToList(),
            GroupMembers = details.GroupMembers.Select(NormalizePersonRelatedLink).ToList(),
            MemberOfGroups = details.MemberOfGroups.Select(NormalizePersonRelatedLink).ToList(),
        };
    }

    private PersonRelatedLink NormalizePersonRelatedLink(PersonRelatedLink link) => new()
    {
        Id = link.Id,
        Name = link.Name,
        Subtitle = link.Subtitle,
        ImageUrl = NormalizeOptionalUrl(link.ImageUrl),
        Route = link.Route,
    };

    private CreditGroupViewModel NormalizeCreditGroup(CreditGroupViewModel group) => new()
    {
        DisplayPriority = group.DisplayPriority,
        InitialVisibleCount = group.InitialVisibleCount,
        IsInitiallyExpanded = group.IsInitiallyExpanded,
        Title = group.Title,
        GroupType = group.GroupType,
        Credits = group.Credits.Select(NormalizeCredit).ToList(),
    };

    private EntityCreditViewModel NormalizeCredit(EntityCreditViewModel credit) => new()
    {
        EpisodeCoverage = credit.EpisodeCoverage,
        Seasons = credit.Seasons,
        IsUpdatingDetails = credit.IsUpdatingDetails,
        EntityId = credit.EntityId,
        EntityType = credit.EntityType,
        DisplayName = credit.DisplayName,
        ImageUrl = NormalizeOptionalUrl(credit.ImageUrl),
        FallbackInitials = credit.FallbackInitials,
        PrimaryRole = credit.PrimaryRole,
        SecondaryRole = credit.SecondaryRole,
        CharacterName = credit.CharacterName,
        CharacterEntityId = credit.CharacterEntityId,
        CharacterImageUrl = NormalizeOptionalUrl(credit.CharacterImageUrl),
        SortOrder = credit.SortOrder,
        IsPrimary = credit.IsPrimary,
        IsCanonical = credit.IsCanonical,
        SourceName = credit.SourceName,
        SourceId = credit.SourceId,
    };

    private SequencePlacementViewModel? NormalizeSequencePlacement(SequencePlacementViewModel? placement)
        => placement is null
            ? null
            : new SequencePlacementViewModel
            {
                ContainerId = placement.ContainerId,
                SourceContainerId = placement.SourceContainerId,
                ContainerTitle = placement.ContainerTitle,
                ContainerDescription = placement.ContainerDescription,
                ContainerWikipediaUrl = NormalizeOptionalUrl(placement.ContainerWikipediaUrl),
                SelectedContainerId = placement.SelectedContainerId,
                CanChooseContainer = placement.CanChooseContainer,
                CanSetDefaultContainer = placement.CanSetDefaultContainer,
                AvailableContainers = placement.AvailableContainers.Select(NormalizeSequenceContainerOption).ToList(),
                UniverseId = placement.UniverseId,
                UniverseTitle = placement.UniverseTitle,
                ContainerLabel = placement.ContainerLabel,
                ItemLabel = placement.ItemLabel,
                ItemPluralLabel = placement.ItemPluralLabel,
                GroupLabel = placement.GroupLabel,
                CurrentGroupKey = placement.CurrentGroupKey,
                PositionNumber = placement.PositionNumber,
                PositionSort = placement.PositionSort,
                TotalKnownItems = placement.TotalKnownItems,
                HasAuthoritativeTotal = placement.HasAuthoritativeTotal,
                PositionLabel = placement.PositionLabel,
                PositionText = placement.PositionText,
                PositionSummary = placement.PositionSummary,
                StandInBackdropUrl = NormalizeOptionalUrl(placement.StandInBackdropUrl),
                OrderingType = placement.OrderingType,
                PreviousItem = NormalizeSequenceItem(placement.PreviousItem),
                CurrentItem = NormalizeSequenceItem(placement.CurrentItem) ?? new SequenceItemViewModel(),
                NextItem = NormalizeSequenceItem(placement.NextItem),
                OrderedItems = placement.OrderedItems.Select(NormalizeSequenceItem).OfType<SequenceItemViewModel>().ToList(),
                Groups = placement.Groups.Select(NormalizeSequenceGroup).ToList(),
            };

    private static SequenceContainerOptionViewModel NormalizeSequenceContainerOption(SequenceContainerOptionViewModel option)
        => new()
        {
            ContainerId = option.ContainerId,
            SourceContainerId = option.SourceContainerId,
            ContainerTitle = option.ContainerTitle,
            IsSelected = option.IsSelected,
            IsDefault = option.IsDefault,
            MediaScope = option.MediaScope,
            EquivalentContainerIds = option.EquivalentContainerIds,
        };

    private SequenceGroupViewModel NormalizeSequenceGroup(SequenceGroupViewModel group)
        => new()
        {
            Key = group.Key,
            Title = group.Title,
            EntityId = group.EntityId,
            ArtworkSmallUrl = NormalizeOptionalUrl(group.ArtworkSmallUrl),
            ArtworkUrl = NormalizeOptionalUrl(group.ArtworkUrl),
            BackgroundArtworkUrl = NormalizeOptionalUrl(group.BackgroundArtworkUrl),
            TotalKnownItems = group.TotalKnownItems,
            HasAuthoritativeTotal = group.HasAuthoritativeTotal,
            ItemCount = group.ItemCount,
            ItemOffset = group.ItemOffset,
            Items = group.Items.Select(NormalizeSequenceItem).OfType<SequenceItemViewModel>().ToList(),
            TitleLinks = group.TitleLinks,
            OwnedCount = group.OwnedCount,
            CompletedCount = group.CompletedCount,
        };

    private SequenceItemViewModel? NormalizeSequenceItem(SequenceItemViewModel? item)
        => item is null
            ? null
            : new SequenceItemViewModel
            {
                EpisodeStillUrl = NormalizeOptionalUrl(item.EpisodeStillUrl),
                EpisodeStillWidthPx = item.EpisodeStillWidthPx,
                EpisodeStillHeightPx = item.EpisodeStillHeightPx,
                PictureIsStandIn = item.PictureIsStandIn,
                StandInRetryAfter = item.StandInRetryAfter,
                Id = item.Id,
                EntityType = item.EntityType,
                Title = item.Title,
                ArtworkUrl = NormalizeOptionalUrl(item.ArtworkUrl),
                Route = item.Route,
                Description = item.Description,
                Duration = item.Duration,
                PublicationDate = item.PublicationDate,
                PositionNumber = item.PositionNumber,
                PositionSort = item.PositionSort,
                PositionLabel = item.PositionLabel,
                PositionText = item.PositionText,
                GroupKey = item.GroupKey,
                GroupTitle = item.GroupTitle,
                MembershipScope = item.MembershipScope,
                IsCurrent = item.IsCurrent,
                IsOwned = item.IsOwned,
                ProgressState = item.ProgressState,
                EpisodeContext = item.EpisodeContext,
                ProgressPercent = item.ProgressPercent,
                PositionSeconds = item.PositionSeconds,
                DurationSeconds = item.DurationSeconds,
                RemainingSeconds = item.RemainingSeconds,
                ProgressLabel = item.ProgressLabel,
                CoveredWith = item.CoveredWith,
                EpisodeCount = item.EpisodeCount,
            };

    private string? NormalizeOptionalUrl(string? value)
        => string.IsNullOrWhiteSpace(value) ? value : AbsoluteUrl(value);

    /// <summary>
    /// Converts browser-visible Engine artwork to an authenticated, same-origin
    /// Dashboard URL. Other relative Engine URLs remain absolute server URLs.
    /// </summary>
    private string AbsoluteUrl(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return value;
        }

        return EngineImageProxyPath.ToBrowserUrl(value, _http.BaseAddress);
    }

    private static string GetImageContentType(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".webp" => "image/webp",
            _ => "image/jpeg",
        };

    private string? ResolvePersonHeadshotUrl(Guid personId, bool hasLocalHeadshot, string? headshotUrl)
    {
        if (!hasLocalHeadshot && string.IsNullOrWhiteSpace(headshotUrl))
        {
            return null;
        }

        // Keep the Engine's own face address when it sent one: it carries the picture's change marker (?v=),
        // so an unchanged face stays in the browser's keep. Provider links are replaced by the Engine route.
        var engineRoute = $"/persons/{personId}/headshot";
        return AbsoluteUrl(headshotUrl is not null && headshotUrl.StartsWith(engineRoute, StringComparison.OrdinalIgnoreCase)
            ? headshotUrl
            : engineRoute);
    }

    private static void AddQuery(ICollection<string> query, string name, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        query.Add($"{Uri.EscapeDataString(name)}={Uri.EscapeDataString(value)}");
    }

    private string NormalizeCanonicalValue(string key, string value) =>
        IsArtworkCanonicalKey(key)
            ? AbsoluteUrl(value)
            : value;

    private static bool IsArtworkCanonicalKey(string? key)
    {
        var normalized = key?.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return false;
        }

        return normalized switch
        {
            "cover" or "cover_url" or
            "square" or "square_url" or
            "background" or "background_url" or
            "banner" or "banner_url" or
            "hero" or "hero_url" or
            "logo" or "logo_url" or
            "artist_photo_url" or "headshot_url" or
            "season_poster" or "season_poster_url" or
            "season_thumb" or "season_thumb_url" or
            "episode_still" or "episode_still_url" or
            "character_portrait" or "character_portrait_url" => true,
            _ when normalized.EndsWith("_url_s", StringComparison.Ordinal)
                || normalized.EndsWith("_url_m", StringComparison.Ordinal)
                || normalized.EndsWith("_url_l", StringComparison.Ordinal) => true,
            _ => false,
        };
    }

    private WorkViewModel MapLibraryWork(MediaEngine.Contracts.Collections.LibraryWorkListItemDto work)
    {
        var canonicalValues = (work.CanonicalValues ?? new())
            .Select(kv => new CanonicalValueViewModel
            {
                Key = kv.Key,
                Value = NormalizeCanonicalValue(kv.Key, kv.Value),
            })
            .ToList();

        return new WorkViewModel
        {
            Id = work.Id,
            CollectionId = work.CollectionId,
            RootWorkId = work.RootWorkId,
            AssetId = work.AssetId,
            MediaType = work.MediaType ?? "Unknown",
            WorkKind = work.WorkKind,
            Ordinal = work.Ordinal,
            CreatedAt = ParseDateTimeOffset(work.CreatedAt),
            ResolvedCoverUrl = work.CoverUrl is not null ? AbsoluteUrl(work.CoverUrl) : SelectCanonicalUrl(canonicalValues, "cover_url", "cover"),
            ResolvedBackgroundUrl = work.BackgroundUrl is not null ? AbsoluteUrl(work.BackgroundUrl) : SelectCanonicalUrl(canonicalValues, "background_url", "background"),
            ResolvedBannerUrl = work.BannerUrl is not null ? AbsoluteUrl(work.BannerUrl) : SelectCanonicalUrl(canonicalValues, "banner_url", "banner"),
            ResolvedHeroUrl = null,
            ResolvedLogoUrl = work.LogoUrl is not null ? AbsoluteUrl(work.LogoUrl) : SelectCanonicalUrl(canonicalValues, "logo_url", "logo"),
            CanonicalValues = canonicalValues,
        };
    }

    private WorkViewModel MapWork(MediaEngine.Contracts.Collections.WorkDto work)
    {
        var canonicalValues = work.CanonicalValues.Select(cv => new CanonicalValueViewModel
        {
            Key = cv.Key,
            Value = NormalizeCanonicalValue(cv.Key, cv.Value),
            LastScoredAt = cv.LastScoredAt,
        }).ToList();

        return new WorkViewModel
        {
            Id = work.Id,
            CollectionId = work.CollectionId,
            MediaType = work.MediaType,
            Ordinal = work.Ordinal,
            ResolvedCoverUrl = SelectCanonicalUrl(canonicalValues, "cover_url", "cover"),
            ResolvedBackgroundUrl = SelectCanonicalUrl(canonicalValues, "background_url", "background"),
            ResolvedBannerUrl = SelectCanonicalUrl(canonicalValues, "banner_url", "banner"),
            ResolvedHeroUrl = null,
            ResolvedLogoUrl = SelectCanonicalUrl(canonicalValues, "logo_url", "logo"),
            CanonicalValues = canonicalValues,
        };
    }

    private static DateTimeOffset ParseDateTimeOffset(string? value) =>
        DateTimeOffset.TryParse(value, out var parsed)
            ? parsed
            : DateTimeOffset.MinValue;

    private string? SelectCanonicalUrl(IEnumerable<CanonicalValueViewModel> values, params string[] keys)
    {
        foreach (var key in keys)
        {
            var match = values.FirstOrDefault(value => value.Key.Equals(key, StringComparison.OrdinalIgnoreCase))?.Value;
            if (!string.IsNullOrWhiteSpace(match))
            {
                return AbsoluteUrl(match);
            }
        }

        return null;
    }

    private CollectionViewModel MapCollection(MediaEngine.Contracts.Collections.CollectionDto h) => CollectionViewModel.FromApiDto(
        h.Id,
        h.UniverseId,
        h.CreatedAt,
        h.Works.Select(MapWork),
        displayName: h.DisplayName,
        parentCollectionId: h.ParentCollectionId,
        parentCollectionName: null,
        childCollectionCount: 0);

    private CollectionViewModel MapParentCollection(MediaEngine.Contracts.Collections.ParentCollectionDto h) => CollectionViewModel.FromParentCollection(
        h.Id,
        h.UniverseId,
        h.CreatedAt,
        displayName: h.DisplayName,
        description: h.Description,
        wikidataQid: h.WikidataQid,
        childCollectionCount: h.ChildCollectionCount,
        mediaTypes: h.MediaTypes,
        totalWorks: h.TotalWorks);

    // -- Raw response shapes (mirror API Dtos.cs) ------------------------------

    private sealed record StatusRaw(
        [property: JsonPropertyName("status")] string Status,
        [property: JsonPropertyName("version")] string Version,
        [property: JsonPropertyName("language")] string? Language);


    // -- Character data -------------------------------------
    public async Task<List<CastCreditDto>> GetWorkCastAsync(Guid workId, CancellationToken ct = default)
    {
        try
        {
            var cast = await _http.GetFromJsonAsync<List<CastCreditDto>>(
                $"/works/{workId}/cast", ct);

            return NormalizeCastCredits(cast);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /works/{WorkId}/cast failed", workId);
            LastError = ex.Message;
            return [];
        }
    }

    public async Task<ArtworkEditorDto?> GetArtworkAsync(Guid entityId, CancellationToken ct = default)
    {
        try
        {
            var raw = await _http.GetFromJsonAsync<ArtworkEditorDto>($"/metadata/{entityId}/artwork", ct);
            if (raw is null)
            {
                return null;
            }

            return NormalizeArtworkEditor(raw);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /metadata/{EntityId}/artwork failed", entityId);
            return null;
        }
    }

    public async Task<ArtworkEditorDto?> GetScopeArtworkAsync(Guid entityId, string scopeId, CancellationToken ct = default)
    {
        try
        {
            var encodedScope = Uri.EscapeDataString(scopeId);
            var raw = await _http.GetFromJsonAsync<ArtworkEditorDto>($"/metadata/{entityId}/artwork/{encodedScope}", ct);
            if (raw is null)
            {
                return null;
            }

            return NormalizeArtworkEditor(raw);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /metadata/{EntityId}/artwork/{ScopeId} failed", entityId, scopeId);
            return null;
        }
    }

    private ArtworkEditorDto NormalizeArtworkEditor(ArtworkEditorDto raw)
    {
        foreach (var slot in raw.Slots)
        {
            slot.AssetType ??= string.Empty;
            foreach (var variant in slot.Variants)
            {
                variant.AssetType = string.IsNullOrWhiteSpace(variant.AssetType)
                    ? slot.AssetType
                    : variant.AssetType;
                variant.ImageUrl = variant.ImageUrl is null ? null : AbsoluteUrl(variant.ImageUrl);
                variant.Origin = string.IsNullOrWhiteSpace(variant.Origin) ? "Stored" : variant.Origin;
            }
        }

        return raw;
    }

    public async Task<ProviderArtworkRefreshDto?> RefreshScopeProviderArtworkAsync(Guid entityId, string scopeId, CancellationToken ct = default)
    {
        var encodedScope = Uri.EscapeDataString(scopeId);
        var result = await PostAsync<object, ProviderArtworkRefreshDto>(
            "POST /metadata/{entityId}/artwork/{scopeId}/refresh-provider",
            $"/metadata/{entityId}/artwork/{encodedScope}/refresh-provider",
            new { },
            ct: ct);
        if (result is not null)
        {
            result.StoredVariantCounts = new Dictionary<string, int>(
                result.StoredVariantCounts,
                StringComparer.OrdinalIgnoreCase);
        }

        return result;
    }
}
