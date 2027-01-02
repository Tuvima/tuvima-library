using MediaEngine.Contracts.Notifications;

namespace MediaEngine.Web.Services.Integration;

public sealed partial class DashboardIdentityClient
{
    private long _releaseRequest;
    internal event Action<DashboardSessionSnapshot, int>? ReleaseCountChanged;

    public Task<DashboardAccessMutationResult<ReleaseFeed>> UpdateReleasesAsync(
        ReleaseAction action, CancellationToken ct = default)
    {
        Interlocked.Increment(ref _releaseRequest);
        return SendMutationAsync<ReleaseAction, ReleaseFeed>(HttpMethod.Post, "/api/v1/me/releases", action, ct);
    }

    // Always use the active circuit's authorized summary. Never rebuild
    // another profile's private timeline under a service or admin identity.
    internal async Task CheckReleasesAsync(DashboardSessionAccessor session, CancellationToken ct)
    {
        var owner = session.CurrentSnapshot();
        if (owner.AccountId == null || owner.ActiveProfileId == null || owner.SessionId == null ||
            string.IsNullOrWhiteSpace(owner.SessionToken))
        {
            return;
        }
        var generation = Interlocked.Increment(ref _releaseRequest);
        var result = await SendMutationAsync<ReleaseAction, ReleaseFeed>(HttpMethod.Post,
            "/api/v1/me/releases", new("Summary"), ct);
        if (result.Value is { } feed && !ct.IsCancellationRequested &&
            generation == Interlocked.Read(ref _releaseRequest) && owner == session.CurrentSnapshot())
        {
            ReleaseCountChanged?.Invoke(owner, feed.Items.Count(item => item.Alert != null));
        }
    }
}
