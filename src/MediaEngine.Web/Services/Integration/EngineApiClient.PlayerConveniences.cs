using MediaEngine.Contracts.Playback;

namespace MediaEngine.Web.Services.Integration;

public sealed partial class EngineApiClient
{
    public Task<VideoPlaybackOptionsDto?> GetPlayerConvenienceOptionsAsync(CancellationToken ct = default) =>
        GetAsync<VideoPlaybackOptionsDto>("GET /playback/conveniences/options", "/api/v1/playback/conveniences/options", ct: ct);

    public Task<VideoPlaybackOptionsDto?> SetPlayerConvenienceOptionAsync(string id, string value, CancellationToken ct = default) =>
        PutAsync<SetVideoOptionRequest, VideoPlaybackOptionsDto>(
            "PUT /playback/conveniences/options",
            "/api/v1/playback/conveniences/options",
            new SetVideoOptionRequest { Id = id, Value = value },
            ct: ct);

    public Task<PlaybackConveniencesDto?> GetPlaybackConveniencesAsync(Guid assetId, CancellationToken ct = default) =>
        GetAsync<PlaybackConveniencesDto>("GET /playback/{id}/conveniences", $"/api/v1/playback/{assetId:D}/conveniences", ct: ct);

    public Task<ShowPlaybackChoiceDto?> SaveShowPlaybackChoiceAsync(Guid assetId, SaveShowPlaybackChoiceRequest request, CancellationToken ct = default) =>
        PutAsync<SaveShowPlaybackChoiceRequest, ShowPlaybackChoiceDto>(
            "PUT /playback/{id}/conveniences/show-choice", $"/api/v1/playback/{assetId:D}/conveniences/show-choice", request, ct: ct);

    public Task<bool> ClearShowPlaybackChoiceAsync(Guid assetId, CancellationToken ct = default) =>
        DeleteAsync("DELETE /playback/{id}/conveniences/show-choice", $"/api/v1/playback/{assetId:D}/conveniences/show-choice", ct: ct);

    public Task<SubtitleOffsetDto?> SetSubtitleOffsetAsync(Guid assetId, double offsetSeconds, CancellationToken ct = default) =>
        PutAsync<SetSubtitleOffsetRequest, SubtitleOffsetDto>(
            "PUT /playback/{id}/conveniences/subtitle-offset",
            $"/api/v1/playback/{assetId:D}/conveniences/subtitle-offset",
            new SetSubtitleOffsetRequest { OffsetSeconds = offsetSeconds },
            ct: ct);

    public Task<SubtitleSyncResultDto?> SyncSubtitlesAsync(Guid assetId, SubtitleSyncRequest request, CancellationToken ct = default) =>
        PostAsync<SubtitleSyncRequest, SubtitleSyncResultDto>(
            "POST /playback/{id}/conveniences/subtitle-sync", $"/api/v1/playback/{assetId:D}/conveniences/subtitle-sync", request, ct: ct);

    public Task<bool> SetPlaybackTrackNameAsync(Guid assetId, SetTrackNameRequest request, CancellationToken ct = default) =>
        PutAsync(
            "PUT /playback/{id}/conveniences/track-name", $"/api/v1/playback/{assetId:D}/conveniences/track-name", request, ct: ct);
}
