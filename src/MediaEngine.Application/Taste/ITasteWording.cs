using MediaEngine.Contracts.Taste;

namespace MediaEngine.Application.Taste;

public interface ITasteWording
{
    Task<bool> TasteAsync(TastePersonDto person, string? approval, CancellationToken ct);
}
