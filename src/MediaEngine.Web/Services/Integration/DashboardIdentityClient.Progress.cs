using MediaEngine.Contracts.Progress;

namespace MediaEngine.Web.Services.Integration;

public sealed partial class DashboardIdentityClient
{
    public Task<List<ProgressConflict>?> GetProgressChoicesAsync(CancellationToken ct = default) =>
        GetAsync<List<ProgressConflict>>("/api/v1/progress/conflicts", ct);

    public Task<DashboardAccessMutationResult> ResolveProgressAsync(ProgressConflict item, bool useDevice, CancellationToken ct = default) =>
        SendMutationAsync(HttpMethod.Post, $"/api/v1/progress/{item.AssetId:D}/conflicts/{item.Id:D}",
            new ProgressChoice(item.Revision, useDevice), ct);
}
