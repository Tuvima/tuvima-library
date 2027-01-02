using MediaEngine.Contracts.Reading;

namespace MediaEngine.Web.Services.Integration;

public sealed partial class DashboardIdentityClient
{
    public Task<NotebookView?> GetNotebookAsync(CancellationToken ct = default) =>
        GetAsync<NotebookView>("/api/v1/notebook", ct);

    public Task<NotebookMatch?> GetEquivalentAsync(NotebookItem item, Guid target, CancellationToken ct = default) =>
        GetAsync<NotebookMatch>($"/api/v1/notebook/{item.AssetId:D}/{item.Id:D}/equivalent/{target:D}", ct);

    public Task<DashboardAccessMutationResult<NotebookResult>> AddNotebookAsync(
        Guid asset, NotebookBatch batch, CancellationToken ct = default) =>
        SendMutationAsync<NotebookBatch, NotebookResult>(HttpMethod.Post, $"/api/v1/notebook/{asset:D}", batch, ct);

    public Task<DashboardAccessMutationResult<NotebookResult>> EditNotebookAsync(
        NotebookItem item, NotebookDetails details, CancellationToken ct = default) =>
        SendMutationAsync<NotebookChange, NotebookResult>(HttpMethod.Put, $"/api/v1/notebook/{item.AssetId:D}/{item.Id:D}",
            new(item.Origin, item.Revision, details), ct);

    public Task<DashboardAccessMutationResult<NotebookResult>> DecideNotebookAsync(
        Guid asset, Guid item, NotebookDecision decision, CancellationToken ct = default) =>
        SendMutationAsync<NotebookDecision, NotebookResult>(HttpMethod.Post,
            $"/api/v1/notebook/{asset:D}/{item:D}/decision", decision, ct);

    public Task<DashboardAccessMutationResult<NotebookDownload>> ExportNotebookAsync(
        NotebookExport export, CancellationToken ct = default) =>
        SendMutationAsync<NotebookExport, NotebookDownload>(HttpMethod.Post, "/api/v1/notebook/export", export, ct);
}
