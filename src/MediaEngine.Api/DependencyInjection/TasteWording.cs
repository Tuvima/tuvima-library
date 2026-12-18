using MediaEngine.Application.Enrichment;
using MediaEngine.Application.Taste;
using MediaEngine.Contracts.Taste;

namespace MediaEngine.Api.DependencyInjection;

internal sealed class TasteWording(ConnectedTasks tasks) : ITasteWording
{
    public Task<bool> TasteAsync(TastePersonDto person, string? approval, CancellationToken ct) =>
        tasks.TasteAsync(person, approval, ct);
}
