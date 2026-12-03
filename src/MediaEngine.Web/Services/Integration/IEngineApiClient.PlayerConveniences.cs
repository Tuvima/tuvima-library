using MediaEngine.Contracts.Playback;

namespace MediaEngine.Web.Services.Integration;

public partial interface IEngineApiClient
{
    /// <summary>GET /api/v1/playback/conveniences/options - the "Skipping and skip lengths" list with this person's saved values (player conveniences D4, D5, D8). Null when the Engine could not be reached.</summary>
    Task<VideoPlaybackOptionsDto?> GetPlayerConvenienceOptionsAsync(CancellationToken ct = default);

    /// <summary>PUT /api/v1/playback/conveniences/options - saves one row and returns the refreshed list; null when the Engine refused or could not be reached.</summary>
    Task<VideoPlaybackOptionsDto?> SetPlayerConvenienceOptionAsync(string id, string value, CancellationToken ct = default);

    /// <summary>GET /api/v1/playback/{assetId}/conveniences - the language to start with, subtitle look and nudge, auto-skip choices and track names for this person and file. Null when unavailable.</summary>
    Task<PlaybackConveniencesDto?> GetPlaybackConveniencesAsync(Guid assetId, CancellationToken ct = default);

    /// <summary>PUT /api/v1/playback/{assetId}/conveniences/show-choice - "Use for this show". Null when the Engine refused.</summary>
    Task<ShowPlaybackChoiceDto?> SaveShowPlaybackChoiceAsync(Guid assetId, SaveShowPlaybackChoiceRequest request, CancellationToken ct = default);

    /// <summary>DELETE /api/v1/playback/{assetId}/conveniences/show-choice - puts the show back to the profile's own choices.</summary>
    Task<bool> ClearShowPlaybackChoiceAsync(Guid assetId, CancellationToken ct = default);

    /// <summary>PUT /api/v1/playback/{assetId}/conveniences/subtitle-offset - nudges the file's subtitles. Null when the Engine refused.</summary>
    Task<SubtitleOffsetDto?> SetSubtitleOffsetAsync(Guid assetId, double offsetSeconds, CancellationToken ct = default);

    /// <summary>POST /api/v1/playback/{assetId}/conveniences/subtitle-sync - lines one subtitle up against a second one. Null when the Engine could not be reached.</summary>
    Task<SubtitleSyncResultDto?> SyncSubtitlesAsync(Guid assetId, SubtitleSyncRequest request, CancellationToken ct = default);

    /// <summary>PUT /api/v1/playback/{assetId}/conveniences/track-name - gives one track the person's own name (blank puts the Engine's words back).</summary>
    Task<bool> SetPlaybackTrackNameAsync(Guid assetId, SetTrackNameRequest request, CancellationToken ct = default);
}
