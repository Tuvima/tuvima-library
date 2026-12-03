using MediaEngine.Contracts.LiveTv;
using MediaEngine.Web.Services.LiveTv;

namespace MediaEngine.Web.Services.Integration;

public partial interface IEngineApiClient
{
    // -- Live TV and recording (/api/v1/livetv, spec live-tv-and-dvr WP6) -------------------------------------------------------------
    // Every call answers a LiveTvOutcome: a refusal (not allowed, no tuner free, a bad address) is an expected answer carrying the Engine's
    // sentence, "tuners busy" carries what is using them, and an Engine that cannot be reached is its own outcome. None of them throws.

    /// <summary>GET /api/v1/livetv/status - whether any source has been added (Live TV shows in Watch only then).</summary>
    Task<LiveTvOutcome<LiveTvStatusDto>> GetLiveTvStatusAsync(CancellationToken ct = default);

    /// <summary>GET /api/v1/livetv/sources - every source with its counts and the note about its last refresh (administrators).</summary>
    Task<LiveTvOutcome<LiveTvSourcesResponse>> GetLiveTvSourcesAsync(CancellationToken ct = default);

    /// <summary>GET /api/v1/livetv/sources/{id} - one source.</summary>
    Task<LiveTvOutcome<LiveTvSourceDto>> GetLiveTvSourceAsync(Guid sourceId, CancellationToken ct = default);

    /// <summary>POST /api/v1/livetv/tuners/discover - look for network tuners on the home network, or ask one typed address.</summary>
    Task<LiveTvOutcome<DiscoverTunersResponse>> DiscoverLiveTvTunersAsync(string? address, CancellationToken ct = default);

    /// <summary>POST /api/v1/livetv/tuners/confirm - add a box that was found.</summary>
    Task<LiveTvOutcome<LiveTvSourceDto>> ConfirmLiveTvTunerAsync(ConfirmTunerRequest request, CancellationToken ct = default);

    /// <summary>GET /api/v1/livetv/usb-tuners - the USB tuners supported on this operating system and the ones the computer sees.</summary>
    Task<LiveTvOutcome<UsbTunersResponse>> GetLiveTvUsbTunersAsync(CancellationToken ct = default);

    /// <summary>POST /api/v1/livetv/sources/iptv - add an IPTV source from a playlist and an optional guide.</summary>
    Task<LiveTvOutcome<LiveTvSourceDto>> AddLiveTvIptvSourceAsync(AddIptvSourceRequest request, CancellationToken ct = default);

    /// <summary>PUT /api/v1/livetv/sources/{id} - rename, pause, change streams at once, the refresh schedule or the saved locations.</summary>
    Task<LiveTvOutcome<LiveTvSourceDto>> UpdateLiveTvSourceAsync(Guid sourceId, UpdateLiveTvSourceRequest request, CancellationToken ct = default);

    /// <summary>DELETE /api/v1/livetv/sources/{id} - remove a source with its channels and guide.</summary>
    Task<LiveTvOutcome<bool>> DeleteLiveTvSourceAsync(Guid sourceId, CancellationToken ct = default);

    /// <summary>POST /api/v1/livetv/sources/{id}/refresh - read the source's channels and guide now.</summary>
    Task<LiveTvOutcome<LiveTvRefreshQueuedResponse>> RefreshLiveTvSourceAsync(Guid sourceId, CancellationToken ct = default);

    /// <summary>GET /api/v1/livetv/sources/{id}/groups - an IPTV playlist's groups, searchable.</summary>
    Task<LiveTvOutcome<LiveTvGroupsResponse>> GetLiveTvSourceGroupsAsync(Guid sourceId, string? search, int? limit, int? offset, CancellationToken ct = default);

    /// <summary>PUT /api/v1/livetv/sources/{id}/groups - tick or untick groups.</summary>
    Task<LiveTvOutcome<bool>> SetLiveTvSourceGroupsAsync(Guid sourceId, SetLiveTvGroupsRequest request, CancellationToken ct = default);

    /// <summary>GET /api/v1/livetv/sources/{id}/channels - a source's channels for managing (hidden ones included).</summary>
    Task<LiveTvOutcome<LiveTvChannelsResponse>> GetLiveTvSourceChannelsAsync(Guid sourceId, string? search, int? limit, int? offset, CancellationToken ct = default);

    /// <summary>PUT /api/v1/livetv/channels - rename channels and hide or show them.</summary>
    Task<LiveTvOutcome<bool>> EditLiveTvChannelsAsync(EditLiveTvChannelsRequest request, CancellationToken ct = default);

    /// <summary>PUT /api/v1/livetv/sources/{id}/channels/order - put the listed channels first, in this order.</summary>
    Task<LiveTvOutcome<bool>> ReorderLiveTvChannelsAsync(Guid sourceId, ReorderLiveTvChannelsRequest request, CancellationToken ct = default);

    /// <summary>GET /api/v1/livetv/sources/{id}/unmatched - channels the guide file had no match for.</summary>
    Task<LiveTvOutcome<LiveTvChannelsResponse>> GetLiveTvUnmatchedChannelsAsync(Guid sourceId, int? limit, int? offset, CancellationToken ct = default);

    /// <summary>GET /api/v1/livetv/channels - the channels to watch, in the person's order (phone channel search).</summary>
    Task<LiveTvOutcome<LiveTvChannelsResponse>> GetLiveTvChannelsAsync(Guid? sourceId, string? search, int? limit, int? offset, CancellationToken ct = default);

    /// <summary>GET /api/v1/livetv/guide/now-next - what is on and what is next, for a page of channels at a moment.</summary>
    Task<LiveTvOutcome<LiveTvNowNextResponse>> GetLiveTvNowNextAsync(Guid? sourceId, string? search, DateTimeOffset? at, int? limit, int? offset, CancellationToken ct = default);

    /// <summary>POST /api/v1/livetv/streams - watch a channel live. The answer carries the playlist address and the live badge.</summary>
    Task<LiveTvOutcome<LiveTvStreamDto>> StartLiveTvStreamAsync(Guid channelId, CancellationToken ct = default);

    /// <summary>GET /api/v1/livetv/streams/{id} - the stream's state, how far back it can go and a fresh playlist address.</summary>
    Task<LiveTvOutcome<LiveTvStreamDto>> GetLiveTvStreamAsync(Guid streamId, CancellationToken ct = default);

    /// <summary>POST /api/v1/livetv/streams/{id}/keepalive - the player is still there (paused, for instance).</summary>
    Task<LiveTvOutcome<bool>> KeepLiveTvStreamAliveAsync(Guid streamId, CancellationToken ct = default);

    /// <summary>DELETE /api/v1/livetv/streams/{id} - end a stream and free its tuner.</summary>
    Task<LiveTvOutcome<bool>> StopLiveTvStreamAsync(Guid streamId, CancellationToken ct = default);

    /// <summary>GET /api/v1/livetv/tuners - how many streams each source allows and what is using them.</summary>
    Task<LiveTvOutcome<LiveTvTunerStatusResponse>> GetLiveTvTunersAsync(CancellationToken ct = default);

    /// <summary>POST /api/v1/livetv/recordings - book one showing or make a series rule.</summary>
    Task<LiveTvOutcome<ScheduleLiveTvRecordingResponse>> ScheduleLiveTvRecordingAsync(ScheduleLiveTvRecordingRequest request, CancellationToken ct = default);

    /// <summary>POST /api/v1/livetv/recordings/now - "Record this" while watching.</summary>
    Task<LiveTvOutcome<LiveTvRecordingDto>> RecordLiveTvNowAsync(RecordLiveTvNowRequest request, CancellationToken ct = default);

    /// <summary>GET /api/v1/livetv/recordings - recordings by state (upcoming, now, recorded, problems or all).</summary>
    Task<LiveTvOutcome<LiveTvRecordingsResponse>> GetLiveTvRecordingsAsync(string? state, string? show, bool mine, int? limit, int? offset, CancellationToken ct = default);

    /// <summary>GET /api/v1/livetv/recordings/shows - the recorded programs grouped by show.</summary>
    Task<LiveTvOutcome<LiveTvRecordedShowsResponse>> GetLiveTvRecordedShowsAsync(CancellationToken ct = default);

    /// <summary>GET /api/v1/livetv/recordings/summary - the Recordings page's numbers and the plain disk warning.</summary>
    Task<LiveTvOutcome<LiveTvRecordingSummaryDto>> GetLiveTvRecordingSummaryAsync(CancellationToken ct = default);

    /// <summary>DELETE /api/v1/livetv/recordings/{id} - cancel a booked recording, stop one that is running or clear a finished one.</summary>
    Task<LiveTvOutcome<bool>> RemoveLiveTvRecordingAsync(Guid recordingId, CancellationToken ct = default);

    /// <summary>GET /api/v1/livetv/recording-rules - the series rules.</summary>
    Task<LiveTvOutcome<LiveTvRecordingRulesResponse>> GetLiveTvRecordingRulesAsync(CancellationToken ct = default);

    /// <summary>PUT /api/v1/livetv/recording-rules/{id} - change a rule or pause it.</summary>
    Task<LiveTvOutcome<LiveTvRecordingRuleDto>> UpdateLiveTvRecordingRuleAsync(Guid ruleId, UpdateLiveTvRecordingRuleRequest request, CancellationToken ct = default);

    /// <summary>DELETE /api/v1/livetv/recording-rules/{id} - delete a rule and cancel the showings it booked that have not started.</summary>
    Task<LiveTvOutcome<bool>> DeleteLiveTvRecordingRuleAsync(Guid ruleId, CancellationToken ct = default);

    /// <summary>GET /api/v1/livetv/recording-settings - where recordings are saved (administrators).</summary>
    Task<LiveTvOutcome<LiveTvRecordingSettingsDto>> GetLiveTvRecordingSettingsAsync(CancellationToken ct = default);

    /// <summary>PUT /api/v1/livetv/recording-settings - choose the recordings folder (administrators).</summary>
    Task<LiveTvOutcome<LiveTvRecordingSettingsDto>> SetLiveTvRecordingSettingsAsync(SetLiveTvRecordingSettingsRequest request, CancellationToken ct = default);

    /// <summary>GET /api/v1/livetv/recording-permissions - every profile and whether it may record (administrators).</summary>
    Task<LiveTvOutcome<LiveTvRecordingPermissionsResponse>> GetLiveTvRecordingPermissionsAsync(CancellationToken ct = default);

    /// <summary>PUT /api/v1/livetv/recording-permissions/{profileId} - allow, stop or reset one profile (administrators).</summary>
    Task<LiveTvOutcome<bool>> SetLiveTvRecordingPermissionAsync(Guid profileId, SetLiveTvRecordingPermissionRequest request, CancellationToken ct = default);
}
