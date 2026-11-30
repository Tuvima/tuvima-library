using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.ReadServices;

namespace MediaEngine.Api.Services.ReadServices;

public sealed class EditorSuggestionReadService
{
    private readonly EditorSuggestionReadRepository _reads;

    public EditorSuggestionReadService(IDatabaseConnection db) => _reads = new EditorSuggestionReadRepository(db);

    public IReadOnlyList<string> GetValues(string field, Guid? profileId, int limit, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var take = Math.Clamp(limit, 1, 500);

        IEnumerable<string> values = field.Trim().ToLowerInvariant() switch
        {
            "genre" => _reads.ReadGenres(ct),
            "tag" or "tags" or "custom_tags" => _reads.ReadTags(ct),
            _ => [],
        };

        return values
            .SelectMany(SplitValues)
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
            .Take(take)
            .ToList();
    }

    private static IEnumerable<string> SplitValues(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split([',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
