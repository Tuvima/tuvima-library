using System.Text.Json;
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

namespace MediaEngine.Web.Services.Integration;

public partial interface IEngineApiClient
{
    Task<PlayerStateDto?> ReorderPlayerQueueAsync(PlayerQueueMutationDto request, CancellationToken ct = default);
    Task<bool> RemovePlayerQueueItemAsync(Guid queueItemId, PlayerQueueMutationDto request, CancellationToken ct = default);

    Task<PlaybackManifestDto?> GetPlaybackManifestAsync(
        Guid assetId,
        string client = "web",
        Guid? profileId = null,
        CancellationToken ct = default,
        PlaybackConnectionContextDto? connection = null,
        bool adaptive = false,
        int? burnSubtitleStream = null,
        double? startSeconds = null,
        bool subtitlesOnly = false);

    /// <summary>
    /// PUT /api/v1/playback/browser-capabilities  -  tells the Engine what this browser measured about the video it can play (playback-path spec D12).
    /// The Engine keeps it for this browser session and uses it in place of the fixed web list. False when the Engine refused or could not be reached.
    /// </summary>
    Task<bool> ReportBrowserPlaybackCapabilitiesAsync(ClientCapabilitiesDto capabilities, CancellationToken ct = default);

    /// <summary>
    /// GET /api/v1/playback/video-options  -  the "Video quality and devices" list with this person's and this browser's saved values
    /// (playback-path spec D15). Null when the Engine could not be reached.
    /// </summary>
    Task<VideoPlaybackOptionsDto?> GetVideoPlaybackOptionsAsync(CancellationToken ct = default);

    /// <summary>
    /// PUT /api/v1/playback/video-options  -  saves one row (a person's row or this browser's device row) and returns the refreshed list.
    /// Null when the Engine refused or could not be reached.
    /// </summary>
    Task<VideoPlaybackOptionsDto?> SetVideoPlaybackOptionAsync(string id, string value, CancellationToken ct = default);

    /// <summary>
    /// POST /api/v1/playback/{assetId}/failure  -  tells the Engine this browser could not play a title in the rung it chose, so the next
    /// start of that kind of file uses a heavier rung (playback-path spec D13). <paramref name="rung"/> is the manifest's playback path rung.
    /// </summary>
    Task<bool> ReportPlaybackFailureAsync(Guid assetId, string rung, string? detail, CancellationToken ct = default);

    /// <summary>
    /// POST /api/v1/playback/{assetId}/cast  -  asks the Engine for a short-lived, single-title link, bound to the live session or device, that a receiver can play with
    /// no sign-in (unified player v2 D28). The answer says why when the Engine refuses, so the caller can show a calm line and log the reason.
    /// </summary>
    Task<CastSessionAttempt> CreateCastSessionAsync(Guid assetId, CancellationToken ct = default);

    Task<PlayerStateDto?> GetPlayerStateAsync(Guid? profileId = null, string? deviceId = null, string client = "web", CancellationToken ct = default);

    Task<PlayerCapabilitiesDto?> GetPlayerCapabilitiesAsync(CancellationToken ct = default);

    Task<PlayerStateDto?> ReplacePlayerQueueAsync(PlayerQueueMutationDto request, CancellationToken ct = default);

    Task<PlayerStateDto?> AddPlayerQueueItemsAsync(PlayerQueueMutationDto request, CancellationToken ct = default);

    Task<PlayerStateDto?> SendPlayerCommandAsync(PlayerCommandRequestDto request, CancellationToken ct = default);

    Task<PlayerStateDto?> PostPlayerHeartbeatAsync(PlayerHeartbeatDto request, CancellationToken ct = default);

    Task<PlayerStateDto?> TakeOverPlayerSessionAsync(PlayerSessionTakeoverRequestDto request, CancellationToken ct = default);

    Task<IReadOnlyList<AudiobookListenHistoryItemDto>> GetAudiobookListenHistoryAsync(Guid workId, Guid? profileId = null, int limit = 25, CancellationToken ct = default);

    Task<AudiobookBookmarkOperationResult<IReadOnlyList<AudiobookBookmarkDto>>> GetAudiobookBookmarksWithOutcomeAsync(Guid workId, Guid profileId, CancellationToken ct = default);

    Task<AudiobookBookmarkOperationResult<AudiobookBookmarkDto>> CreateAudiobookBookmarkWithOutcomeAsync(Guid workId, CreateAudiobookBookmarkRequestDto request, Guid profileId, CancellationToken ct = default);

    /// <summary>PUT /api/v1/player/audiobooks/bookmarks/{id} - renames one of the caller's own bookmarks and changes its note.</summary>
    Task<AudiobookBookmarkOperationResult<AudiobookBookmarkDto>> UpdateAudiobookBookmarkWithOutcomeAsync(Guid bookmarkId, UpdateAudiobookBookmarkRequestDto request, Guid profileId, CancellationToken ct = default);

    Task<AudiobookBookmarkOperationResult<bool>> DeleteAudiobookBookmarkWithOutcomeAsync(Guid bookmarkId, Guid profileId, CancellationToken ct = default);

    Task<IReadOnlyList<AudiobookChapterTitleOverrideDto>> GetAudiobookChapterTitleOverridesAsync(Guid workId, Guid? assetId = null, CancellationToken ct = default);

    Task<AudiobookChapterTitleOverrideDto?> UpsertAudiobookChapterTitleOverrideAsync(Guid workId, UpsertAudiobookChapterTitleOverrideRequestDto request, CancellationToken ct = default);

    Task<bool> DeleteAudiobookChapterTitleOverrideAsync(Guid workId, Guid assetId, int chapterIndex, CancellationToken ct = default);

    Task<IReadOnlyList<TextTrackDto>> GetTextTracksAsync(Guid assetId, CancellationToken ct = default);

    Task<RefreshTextTracksResponse?> RefreshTextTracksAsync(Guid assetId, string kind, CancellationToken ct = default);

    /// <summary>Queues a lyrics or subtitle lookup and answers at once with the queued operation (it does not wait for the lookup). Null when the Engine refused or could not be reached.</summary>
    Task<RefreshTextTracksResponse?> QueueTextTrackRefreshAsync(Guid assetId, string kind, CancellationToken ct = default);

    /// <summary>How one queued lookup of this asset is going (open to any profile that may queue it). Null when it could not be read right now.</summary>
    Task<RefreshTextTracksResponse?> GetTextTrackRefreshStatusAsync(Guid assetId, Guid operationId, CancellationToken ct = default);

    /// <summary>The newest lookup of this kind ("lyrics" or "subtitles") for this asset that is still queued or running, including one the Library queued itself after ingestion. Null when there is none or it could not be read right now.</summary>
    Task<RefreshTextTracksResponse?> GetPendingTextTrackRefreshAsync(Guid assetId, string kind, CancellationToken ct = default);

    Task<RefreshTextTracksResponse?> ImportTextTrackAsync(
        Guid assetId, string kind, string language, string fileName, string contentType, Stream content, CancellationToken ct = default);

    Task<bool> SetPreferredTextTrackAsync(Guid assetId, Guid trackId, CancellationToken ct = default);

    /// <summary>Asks the sources live for other lyrics or subtitles for the item ("Not right? Find another"). Null when the Engine could not be reached.</summary>
    /// <param name="query">Search text the person typed in the shared "pick a result" window; null when the box was left as filled in (the Engine's own lookup).</param>
    Task<TextTrackAlternativesResponse?> GetTextTrackAlternativesAsync(Guid assetId, string kind, CancellationToken ct = default, string? language = null, string? query = null);

    /// <summary>Reads one result of Find another on request (a subtitle row other than the best match); null when the Engine could not be reached.</summary>
    Task<TextTrackAlternativePreviewResponse?> GetTextTrackAlternativePreviewAsync(Guid assetId, string kind, string provider, string sourceId, CancellationToken ct = default, string? language = null, string? query = null);

    /// <summary>Whether a lyrics or subtitle source is switched on for the item, from settings alone (no source is contacted). Null when the Engine could not be reached.</summary>
    Task<TextTrackSourcesResponse?> GetTextTrackSourcesAsync(Guid assetId, string kind, CancellationToken ct = default);

    Task<TextTrackChoiceResponse?> ChooseTextTrackAlternativeAsync(Guid assetId, ChooseTextTrackAlternativeRequest request, CancellationToken ct = default);

    /// <summary>Marks a track as wrong so it is not offered again, and goes back to the previous one when there is one.</summary>
    Task<TextTrackChoiceResponse?> MarkTextTrackWrongAsync(Guid assetId, Guid trackId, CancellationToken ct = default);

    /// <summary>The actions switched-on plugins offer on the player for this item to the person asking.</summary>
    Task<IReadOnlyList<PlayerPluginActionDto>> GetPlayerPluginActionsAsync(Guid assetId, CancellationToken ct = default);

    Task<string?> GetLyricsAsync(Guid assetId, CancellationToken ct = default);
    Task<string?> GetTextTrackContentAsync(Guid assetId, Guid trackId, CancellationToken ct = default);

    Task<List<EncodeJobDto>> GetEncodeJobsAsync(CancellationToken ct = default);

    Task<bool> CancelEncodeJobAsync(Guid jobId, CancellationToken ct = default);

    Task<PlaybackDiagnosticsDto?> GetPlaybackDiagnosticsAsync(CancellationToken ct = default);

    Task<TranscodingSettings?> GetTranscodingSettingsAsync(CancellationToken ct = default);

    Task<TranscodingSettings?> SaveTranscodingSettingsAsync(TranscodingSettings settings, CancellationToken ct = default, TranscodingSettings? baseline = null);

    /// <summary>What the Engine's last graphics hardware test found (Settings > Playback > Quality), or null when the Engine could not be reached.</summary>
    Task<GraphicsHardwareDto?> GetPlaybackHardwareAsync(CancellationToken ct = default);

    /// <summary>The Test hardware button: the Engine tests the graphics encoders again and returns what it found, or null when it could not be reached.</summary>
    Task<GraphicsHardwareDto?> TestPlaybackHardwareAsync(CancellationToken ct = default);

    /// <summary>What the Engine's last computer capacity test measured (Settings > Tools, Computer capacity), or null when the Engine could not be reached.</summary>
    Task<PlaybackCapacityDto?> GetPlaybackCapacityAsync(CancellationToken ct = default);

    /// <summary>Run again: the Engine measures this computer now (about a minute) and returns the numbers, or null when it could not be reached.</summary>
    Task<PlaybackCapacityDto?> TestPlaybackCapacityAsync(CancellationToken ct = default);

    Task<UserPlaybackSettingsDto?> GetPlaybackSettingsAsync(Guid profileId, CancellationToken ct = default);

    Task<UserPlaybackSettingsDto?> UpdatePlaybackSettingsAsync(Guid profileId, UserPlaybackSettingsDto settings, CancellationToken ct = default);

    /// <summary>Chooses the signed-in profile's spoiler level (<c>up_to_progress</c> or <c>everything</c>); null when the Engine did not accept it.</summary>
    Task<ProfileSpoilerPreferenceDto?> SaveSpoilerLevelAsync(Guid profileId, string spoilerLevel, CancellationToken ct = default);

    // ── Progress & Journey (/progress) ─────────────────────────────────

    /// <summary>GET /progress/journey?userId={id}&amp;limit= — incomplete items with Work+Collection context.
    /// Pass collectionId to filter server-side to assets belonging to a specific collection.</summary>
    Task<List<JourneyItemViewModel>> GetJourneyAsync(Guid? userId = null, int limit = 5, Guid? collectionId = null, CancellationToken ct = default);

    /// <summary>Latest linked audio progress if it is newer than the reading position.</summary>
    Task<UserStateResponse?> GetNarrationProgressAsync(Guid assetId, CancellationToken ct = default);

    /// <summary>GET /progress/{assetId} - current progress for an asset.</summary>
    Task<UserStateResponse?> GetProgressAsync(Guid assetId, CancellationToken ct = default);
    /// <summary>PUT /progress/{assetId} — upsert progress for a media asset.</summary>
    Task<bool> SaveProgressAsync(Guid assetId, Guid? userId = null, double progressPct = 0,
        Dictionary<string, string>? extendedProperties = null, CancellationToken ct = default);

    // -- EPUB Reader (/read, /reader) ----------------------------------

    /// <summary>GET /read/{assetId}/metadata  -  book metadata.</summary>
    Task<EpubBookMetadataDto?> GetBookMetadataAsync(Guid assetId, CancellationToken ct = default);

    Task<ReadingSyncTargetDto?> GetReadingSyncTargetAsync(Guid audio, long? positionMs, CancellationToken ct = default);
    Task<bool> CheckReadingSyncAsync(Guid book, Guid audio, long positionMs, CancellationToken ct = default);
    int ReadingSyncLeadMs => 8000;

    Task<bool> PredictReadingSyncAsync(Guid assetId, ReadingSyncHint hint, CancellationToken ct = default);
    Task<ReadingSyncMatchDto[]> GetReadingSyncMatchesAsync(Guid assetId, CancellationToken ct = default);

    /// <summary>GET /read/{assetId}/format  -  which reader opens the title: "epub", "comic", "pdf" or "unsupported"; plus the title lines for the top line; null when the Engine cannot say.</summary>
    Task<ReaderFormatDto?> GetReaderFormatAsync(Guid assetId, CancellationToken ct = default);

    /// <summary>GET /read/{assetId}/next  -  the next owned issue in the comic's Series; null when there is none.</summary>
    Task<ReaderNextIssueDto?> GetReaderNextIssueAsync(Guid assetId, CancellationToken ct = default);

    /// <summary>GET /reader/{assetId}/page-bookmarks  -  the signed-in person's page bookmarks of a comic or PDF, plus Everyone's.</summary>
    Task<List<PageBookmarkDto>> GetPageBookmarksAsync(Guid assetId, CancellationToken ct = default);

    /// <summary>POST /reader/{assetId}/page-bookmarks  -  bookmark a page (private until an administrator promotes it).</summary>
    Task<PageBookmarkDto?> CreatePageBookmarkAsync(Guid assetId, int page, string? label, CancellationToken ct = default);

    /// <summary>DELETE /reader/page-bookmarks/{id}  -  delete one of the person's own page bookmarks.</summary>
    Task<bool> DeletePageBookmarkAsync(Guid bookmarkId, CancellationToken ct = default);

    /// <summary>GET /read/{assetId}/toc  -  table of contents.</summary>
    Task<List<EpubTocEntryDto>> GetTableOfContentsAsync(Guid assetId, CancellationToken ct = default);

    /// <summary>GET /read/{assetId}/search?q={query}  -  full-text search.</summary>
    Task<List<EpubSearchHitDto>> SearchEpubAsync(Guid assetId, string query, CancellationToken ct = default);

    /// <summary>GET /read/resolve/{workId}  -  resolve Work ID to Asset ID.</summary>
    Task<Guid?> ResolveWorkToAssetAsync(Guid workId, CancellationToken ct = default);

    /// <summary>GET /reader/{assetId}/bookmarks  -  list bookmarks.</summary>
    Task<List<ReaderBookmarkDto>> GetBookmarksAsync(Guid assetId, CancellationToken ct = default);

    /// <summary>POST /reader/{assetId}/bookmarks  -  create bookmark.</summary>
    Task<ReaderBookmarkDto?> CreateBookmarkAsync(Guid assetId, int chapterIndex, string? cfiPosition, string? label, CancellationToken ct = default);

    /// <summary>DELETE /reader/bookmarks/{id}  -  delete bookmark.</summary>
    Task<bool> DeleteBookmarkAsync(Guid bookmarkId, CancellationToken ct = default);

    /// <summary>GET /reader/{assetId}/highlights  -  list highlights.</summary>
    Task<List<ReaderHighlightDto>> GetHighlightsAsync(Guid assetId, CancellationToken ct = default);

    /// <summary>POST /reader/{assetId}/highlights  -  create a highlight anchored by an EPUB CFI range.</summary>
    Task<ReaderHighlightDto?> CreateHighlightAsync(Guid assetId, string cfiRange, string selectedText, string? color, string? noteText, CancellationToken ct = default);

    /// <summary>PUT /reader/highlights/{id}  -  change a highlight's colour and/or note.</summary>
    Task<bool> UpdateHighlightAsync(Guid highlightId, string? color, string? noteText, CancellationToken ct = default);

    /// <summary>DELETE /reader/highlights/{id}  -  delete a highlight.</summary>
    Task<bool> DeleteHighlightAsync(Guid highlightId, CancellationToken ct = default);

    /// <summary>GET /reader/{assetId}/statistics  -  reading statistics.</summary>
    Task<ReaderStatisticsDto?> GetReadingStatisticsAsync(Guid assetId, CancellationToken ct = default);

    /// <summary>PUT /reader/{assetId}/statistics  -  update reading statistics.</summary>
    Task<bool> UpdateReadingStatisticsAsync(Guid assetId, UpdateReaderStatisticsRequestDto stats, CancellationToken ct = default);

    /// <summary>

}

public sealed class TranscodingConflictException : Exception;
