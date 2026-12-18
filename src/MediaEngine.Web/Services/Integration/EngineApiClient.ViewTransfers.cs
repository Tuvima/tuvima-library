using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using MediaEngine.Contracts.LocalAssets;

namespace MediaEngine.Web.Services.Integration;

public partial interface IEngineApiClient
{
    Task<ViewTransferDto> OpenViewTransferAsync(ViewTransferRequest file, CancellationToken ct);
    Task<ViewTransferDto> AppendViewTransferAsync(Guid id, long offset, ReadOnlyMemory<byte> bytes, CancellationToken ct);
    Task<ViewTransferDto> CompleteViewTransferAsync(Guid id, CancellationToken ct);
    Task<bool> CancelViewTransferAsync(Guid id, CancellationToken ct);
}

public sealed partial class EngineApiClient
{
    // The idempotent open also returns the durable offset or receipt after an interruption.
    public Task<ViewTransferDto> OpenViewTransferAsync(ViewTransferRequest file, CancellationToken ct) =>
        SendTransferAsync(new(HttpMethod.Post, "/view/transfers") { Content = JsonContent.Create(file) }, ct);

    public Task<ViewTransferDto> AppendViewTransferAsync(Guid id, long offset, ReadOnlyMemory<byte> bytes, CancellationToken ct)
    {
        var content = new ReadOnlyMemoryContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var path = FormattableString.Invariant($"/view/transfers/{id:D}?offset={offset}");
        return SendTransferAsync(new(HttpMethod.Put, path) { Content = content }, ct);
    }

    public Task<ViewTransferDto> CompleteViewTransferAsync(Guid id, CancellationToken ct) =>
        SendTransferAsync(new(HttpMethod.Post, $"/view/transfers/{id:D}/complete"), ct);

    public Task<bool> CancelViewTransferAsync(Guid id, CancellationToken ct) =>
        DeleteAsync("DELETE /view/transfers/{id}", $"/view/transfers/{id:D}", ct: ct);

    private async Task<ViewTransferDto> SendTransferAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using (request)
        using (var response = await _http.SendAsync(request, ct).ConfigureAwait(false))
        {
            // Preserve the status for bounded retries without exposing paths or server error bodies.
            response.EnsureSuccessStatusCode();
            try
            {
                return await response.Content.ReadFromJsonAsync<ViewTransferDto>(ct).ConfigureAwait(false)
                    ?? throw new IOException("Missing transfer response.");
            }
            catch (JsonException ex)
            {
                throw new IOException("Invalid transfer response.", ex);
            }
        }
    }
}
