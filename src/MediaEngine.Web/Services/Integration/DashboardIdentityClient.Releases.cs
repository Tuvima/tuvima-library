using MediaEngine.Contracts.Notifications;

namespace MediaEngine.Web.Services.Integration;

public sealed partial class DashboardIdentityClient
{
    public Task<DashboardAccessMutationResult<ReleaseFeed>> UpdateReleasesAsync(
        ReleaseAction action, CancellationToken ct = default) =>
        SendMutationAsync<ReleaseAction, ReleaseFeed>(HttpMethod.Post, "/api/v1/me/releases", action, ct);
}
