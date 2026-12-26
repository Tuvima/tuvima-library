using System.Globalization;
using System.Net.Http.Json;
using MediaEngine.Contracts.Playback;

namespace MediaEngine.Web.Services.Integration;

public sealed partial class EngineApiClient
{
    public Task<AdaptationBook[]?> FindAdaptationBooksAsync(Guid asset, AdaptationSearch request, CancellationToken ct = default) =>
        PostAsync<AdaptationSearch, AdaptationBook[]>("POST /api/v1/player/adaptations/{assetId}/books",
            $"/api/v1/player/adaptations/{asset:D}/books", request, ct: ct);

    internal Func<HttpClient>? CreateSpeechClient { get; init; }

    public async Task<AdaptationResult?> CompareAdaptationAsync(Guid asset, AdaptationRequest request, CancellationToken ct = default)
    {
        // Speech may need several minutes. Keep ordinary requests on their normal deadline
        // and preserve the circuit's credentials, cancellation and validation handlers.
        using var client = request.UseSpeech || request.UseLocalAi ? CreateSpeechClient?.Invoke() : null;
        if (client != null)
        {
            client.Timeout = TimeSpan.FromHours(2);
        }
        return await PostAsync<AdaptationRequest, AdaptationResult>("POST /api/v1/player/adaptations/{assetId}",
            $"/api/v1/player/adaptations/{asset:D}", request, ct: ct, client: client);
    }

    public async Task<byte[]?> PreviewSceneAsync(Guid asset, PassageRequest request, CancellationToken ct = default)
    {
        using var response = await _http.PostAsJsonAsync($"/api/v1/player/adaptations/{asset:D}/clip", request, ct);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType != "video/mp4" ||
            response.Content.Headers.ContentLength is not (> 0 and <= 4_000_000))
        {
            return null;
        }

        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    public Task<PassagePreview?> PreviewAdaptationAsync(Guid asset, PassageRequest request, CancellationToken ct = default) =>
        PostAsync<PassageRequest, PassagePreview>("POST /api/v1/player/adaptations/{assetId}/passage",
            $"/api/v1/player/adaptations/{asset:D}/passage", request, ct: ct);

    public Task<bool> ReviewAdaptationAsync(Guid asset, AdaptationReview request, CancellationToken ct = default) =>
        PutAsync("PUT /api/v1/player/adaptations/{assetId}/review",
            $"/api/v1/player/adaptations/{asset:D}/review", request, ct: ct);

    public Task<StoryMoments?> GetStoryMomentsAsync(Guid asset, StoryMomentRequest request, CancellationToken ct = default) =>
        PostAsync<StoryMomentRequest, StoryMoments>("POST /api/v1/player/story-moments/{assetId}",
            $"/api/v1/player/story-moments/{asset:D}", request, ct: ct);

    public Task<bool> LinkStoryBookmarksAsync(StoryBookmarkLink request, CancellationToken ct = default) =>
        PutAsync("PUT /api/v1/player/story-moments", "/api/v1/player/story-moments", request, ct: ct);
    // -- Phone companion (/api/v1/companion) ------------------------------------

    public Task<CompanionDeviceListDto?> GetCompanionDevicesAsync(Guid? profileId = null, CancellationToken ct = default) =>
        GetAsync<CompanionDeviceListDto>(
            "GET /api/v1/companion/devices",
            "/api/v1/companion/devices",
            new Dictionary<string, string?> { ["profileId"] = profileId?.ToString("D") },
            ct: ct);

    public Task<CompanionSessionDto?> GetCompanionSessionAsync(string companionDeviceId, Guid? profileId = null, CancellationToken ct = default) =>
        GetAsync<CompanionSessionDto>(
            "GET /api/v1/companion/session",
            "/api/v1/companion/session",
            new Dictionary<string, string?>
            {
                ["profileId"] = profileId?.ToString("D"),
                ["companionDeviceId"] = companionDeviceId,
            },
            ct: ct);

    public Task<CompanionSessionDto?> FollowCompanionDeviceAsync(CompanionFollowRequestDto request, CancellationToken ct = default) =>
        PutAsync<CompanionFollowRequestDto, CompanionSessionDto>(
            "PUT /api/v1/companion/session/follow", "/api/v1/companion/session/follow", request, ct: ct);

    public Task<CompanionSessionDto?> SetCompanionManualPositionAsync(CompanionManualPositionRequestDto request, CancellationToken ct = default) =>
        PutAsync<CompanionManualPositionRequestDto, CompanionSessionDto>(
            "PUT /api/v1/companion/session/manual", "/api/v1/companion/session/manual", request, ct: ct);

    public Task<bool> ClearCompanionSessionAsync(string companionDeviceId, Guid? profileId = null, CancellationToken ct = default) =>
        DeleteAsync(
            "DELETE /api/v1/companion/session",
            BuildEndpointPath(
                "/api/v1/companion/session",
                new Dictionary<string, string?>
                {
                    ["profileId"] = profileId?.ToString("D"),
                    ["companionDeviceId"] = companionDeviceId,
                }),
            ct: ct);

    public Task<CompanionContextDto?> GetCompanionContextAsync(Guid workId, int? chapterIndex = null, double? positionSeconds = null, Guid? profileId = null, CancellationToken ct = default) =>
        GetAsync<CompanionContextDto>(
            "GET /api/v1/companion/context",
            "/api/v1/companion/context",
            new Dictionary<string, string?>
            {
                ["workId"] = workId.ToString("D"),
                ["chapterIndex"] = chapterIndex?.ToString(CultureInfo.InvariantCulture),
                ["positionSeconds"] = positionSeconds?.ToString("0.###", CultureInfo.InvariantCulture),
                ["profileId"] = profileId?.ToString("D"),
            },
            logAsWarning: false,
            ct: ct);
}
