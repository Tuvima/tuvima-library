using MediaEngine.Contracts.LocalAssets;

namespace MediaEngine.Web.Services.Integration;

public partial interface IEngineApiClient
{
    Task<IReadOnlyList<ViewPhotoGroupDto>?> GetViewPhotoGroupsAsync(bool duplicates, Guid? stackId, CancellationToken ct = default);
    Task<bool> ChangeViewPhotoGroupAsync(ViewPhotoGroupChange change, CancellationToken ct = default);
}

public sealed partial class EngineApiClient
{
    public Task<IReadOnlyList<ViewPhotoGroupDto>?> GetViewPhotoGroupsAsync(bool duplicates, Guid? stackId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<ViewPhotoGroupDto>>("GET /view/photo-groups", "/view/photo-groups",
            query: new Dictionary<string, string?> { ["duplicates"] = duplicates ? "true" : "false", ["stackId"] = stackId?.ToString("D") }, ct: ct);

    public Task<bool> ChangeViewPhotoGroupAsync(ViewPhotoGroupChange change, CancellationToken ct = default) =>
        PostAsync("POST /view/photo-groups", "/view/photo-groups", change, ct: ct);
}
