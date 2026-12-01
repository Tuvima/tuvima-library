using MediaEngine.Domain;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>Stores the list-valued fields read from the file itself.</summary>
public sealed class LocalArrayFields
{
    private readonly ICanonicalValueArrayRepository _arrayRepo;

    public LocalArrayFields(
        ICanonicalValueArrayRepository arrayRepo)
    {
        _arrayRepo = arrayRepo;
    }

    /// <summary>
    /// Multi-valued technical keys that only the local processors emit. Scoring skips multi-valued keys when it
    /// writes <c>canonical_values</c>, and the provider workers decompose arrays later, so these are written to
    /// <c>canonical_value_arrays</c> right after the file is read; otherwise the details page would show nothing
    /// until a provider pass runs.
    /// </summary>
    private static readonly string[] LocalArrayKeys = [MetadataFieldConstants.SubtitleLanguages];

    internal async Task PersistLocalArrayFieldsAsync(
        Guid assetId,
        IEnumerable<MetadataClaim> claims,
        bool clearWhenEmpty,
        CancellationToken ct)
    {
        var materialized = claims as IReadOnlyCollection<MetadataClaim> ?? claims.ToList();
        foreach (var key in LocalArrayKeys)
        {
            var entries = materialized
                .Where(claim => claim.ClaimKey.Equals(key, StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(claim.ClaimValue))
                .Select(claim => claim.ClaimValue.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select((value, ordinal) => new CanonicalArrayEntry { Ordinal = ordinal, Value = value })
                .ToList();
            if (entries.Count == 0 && !clearWhenEmpty)
            {
                continue;
            }

            await _arrayRepo.SetValuesAsync(assetId, key, entries, ct).ConfigureAwait(false);
        }
    }
}
