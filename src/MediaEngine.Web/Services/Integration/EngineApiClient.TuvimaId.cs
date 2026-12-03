using MediaEngine.Contracts.TuvimaId;

namespace MediaEngine.Web.Services.Integration;

/// <summary>Linking this server to Tuvima ID (spec tuvima-id-sign-in): the Settings card (ID-WP3) is built on these four calls. Administrators only.</summary>
public sealed partial class EngineApiClient
{
    public Task<TuvimaIdStatusResponse?> GetTuvimaIdStatusAsync(CancellationToken ct = default) =>
        GetAsync<TuvimaIdStatusResponse>("GET /settings/tuvima-id", TuvimaIdRoutes.Base, ct: ct);

    public Task<TuvimaIdStartLinkResponse?> StartTuvimaIdLinkAsync(string? serverName, CancellationToken ct = default) =>
        PostAsync<TuvimaIdStartLinkRequest, TuvimaIdStartLinkResponse>(
            "POST /settings/tuvima-id/link", TuvimaIdRoutes.Base + "/link", new TuvimaIdStartLinkRequest { ServerName = serverName }, ct: ct);

    public Task<TuvimaIdLinkPollResponse?> CheckTuvimaIdLinkAsync(CancellationToken ct = default) =>
        PostAsync<object, TuvimaIdLinkPollResponse>("POST /settings/tuvima-id/link/check", TuvimaIdRoutes.Base + "/link/check", new { }, ct: ct);

    public Task<TuvimaIdUnlinkResponse?> UnlinkTuvimaIdAsync(CancellationToken ct = default) =>
        PostAsync<object, TuvimaIdUnlinkResponse>("POST /settings/tuvima-id/unlink", TuvimaIdRoutes.Base + "/unlink", new { }, ct: ct);
}
