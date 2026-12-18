using MediaEngine.Application.Taste;
using MediaEngine.Contracts.Taste;

namespace MediaEngine.Api.Tests;

internal sealed class OfflineTasteWording : ITasteWording
{
    public Task<bool> TasteAsync(TastePersonDto person, string? approval, CancellationToken ct) => Task.FromResult(false);
}
