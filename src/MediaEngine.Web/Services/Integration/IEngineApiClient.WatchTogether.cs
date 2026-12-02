using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Web.Services.WatchTogether;

namespace MediaEngine.Web.Services.Integration;

public partial interface IEngineApiClient
{
    /// <summary>GET /api/v1/watch-together/invitees - the people who could be invited to watch one file together.</summary>
    Task<WatchTogetherOutcome<WatchTogetherInviteeListDto>> GetWatchTogetherInviteesAsync(Guid assetId, CancellationToken ct = default);

    /// <summary>GET /api/v1/watch-together/estimate - the plain "About 4 Mbps per person at 1080p" line for the host.</summary>
    Task<WatchTogetherOutcome<WatchTogetherBandwidthEstimateDto>> GetWatchTogetherEstimateAsync(int? height, int? people, CancellationToken ct = default);

    /// <summary>POST /api/v1/watch-together/sessions - start a room with the caller as host and invite the people named.</summary>
    Task<WatchTogetherOutcome<WatchTogetherStartResultDto>> StartWatchTogetherAsync(WatchTogetherStartRequestDto request, CancellationToken ct = default);

    /// <summary>GET /api/v1/watch-together/sessions/{id} - the room as a member sees it.</summary>
    Task<WatchTogetherOutcome<WatchTogetherSessionDto>> GetWatchTogetherSessionAsync(Guid sessionId, CancellationToken ct = default);

    /// <summary>POST /api/v1/watch-together/sessions/{id}/invite - invite more people to a room the caller is in.</summary>
    Task<WatchTogetherOutcome<WatchTogetherInviteResultDto>> InviteToWatchTogetherAsync(Guid sessionId, WatchTogetherInviteRequestDto request, CancellationToken ct = default);

    /// <summary>POST /api/v1/watch-together/sessions/{id}/join - join a room the caller was invited to.</summary>
    Task<WatchTogetherOutcome<WatchTogetherSessionDto>> JoinWatchTogetherAsync(Guid sessionId, CancellationToken ct = default);

    /// <summary>POST /api/v1/watch-together/sessions/{id}/decline - turn down an invitation.</summary>
    Task<WatchTogetherOutcome<bool>> DeclineWatchTogetherAsync(Guid sessionId, CancellationToken ct = default);

    /// <summary>POST /api/v1/watch-together/sessions/{id}/leave - leave a room.</summary>
    Task<WatchTogetherOutcome<bool>> LeaveWatchTogetherAsync(Guid sessionId, CancellationToken ct = default);

    /// <summary>POST /api/v1/watch-together/sessions/{id}/control - play, pause, seek, change speed or change the title for everyone.</summary>
    Task<WatchTogetherOutcome<WatchTogetherSessionDto>> ControlWatchTogetherAsync(Guid sessionId, WatchTogetherControlRequestDto request, CancellationToken ct = default);

    /// <summary>POST /api/v1/watch-together/sessions/{id}/report - this player's position; the answer says what to do to stay in step.</summary>
    Task<WatchTogetherOutcome<WatchTogetherSyncAdviceDto>> ReportWatchTogetherAsync(Guid sessionId, WatchTogetherReportDto report, CancellationToken ct = default);

    /// <summary>GET /api/v1/watch-together/announcements - the administrator's announcement choices (turn all off, titles).</summary>
    Task<WatchTogetherOutcome<WatchTogetherAnnouncementSettingsDto>> GetWatchTogetherAnnouncementSettingsAsync(CancellationToken ct = default);

    /// <summary>PUT /api/v1/watch-together/announcements - change them. Allowing titles first answers with <see cref="WatchTogetherOutcome{T}.Approval"/>; repeat with the approved hash.</summary>
    Task<WatchTogetherOutcome<WatchTogetherAnnouncementSettingsDto>> UpdateWatchTogetherAnnouncementSettingsAsync(WatchTogetherAnnouncementSettingsUpdateDto update, CancellationToken ct = default);

    /// <summary>GET /api/v1/watch-together/invites - invitations waiting for the signed-in person.</summary>
    Task<WatchTogetherOutcome<WatchTogetherInviteListDto>> GetWatchTogetherInvitesAsync(CancellationToken ct = default);

    /// <summary>GET /api/v1/watch-together/settings - "allow invites" and "a Kid's profile may join" for a profile (the person's own when none is named).</summary>
    Task<WatchTogetherOutcome<WatchTogetherSettingsDto>> GetWatchTogetherSettingsAsync(Guid? profileId = null, CancellationToken ct = default);

    /// <summary>PUT /api/v1/watch-together/settings/{profileId} - change one or both of those.</summary>
    Task<WatchTogetherOutcome<WatchTogetherSettingsDto>> UpdateWatchTogetherSettingsAsync(Guid profileId, WatchTogetherSettingsUpdateDto update, CancellationToken ct = default);
}
