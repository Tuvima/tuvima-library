using MediaEngine.Contracts.TuvimaId;

namespace MediaEngine.Web.Services.Integration;

public partial interface IEngineApiClient
{
    /// <summary>GET /settings/tuvima-id - the link as the Settings card needs it. Makes no call to Tuvima. Null when the Engine could not be reached. Administrators only.</summary>
    Task<TuvimaIdStatusResponse?> GetTuvimaIdStatusAsync(CancellationToken ct = default);

    /// <summary>POST /settings/tuvima-id/link - starts linking and returns the code to approve. A blank name uses the Library's own server name. Null when the Engine could not be reached.</summary>
    Task<TuvimaIdStartLinkResponse?> StartTuvimaIdLinkAsync(string? serverName, CancellationToken ct = default);

    /// <summary>POST /settings/tuvima-id/link/check - whether the owner approved the code. Asking sooner than the interval is answered without bothering Tuvima ID. Null when the Engine could not be reached.</summary>
    Task<TuvimaIdLinkPollResponse?> CheckTuvimaIdLinkAsync(CancellationToken ct = default);

    /// <summary>POST /settings/tuvima-id/unlink - removes only the link and key; local accounts are untouched. Null when the Engine could not be reached.</summary>
    Task<TuvimaIdUnlinkResponse?> UnlinkTuvimaIdAsync(CancellationToken ct = default);
}
