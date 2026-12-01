using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Capabilities;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Ingestion;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Detection;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Services;
using MediaEngine.Intelligence.Contracts;
using MediaEngine.Intelligence.Models;
using MediaEngine.Processors;
using MediaEngine.Processors.Contracts;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using static MediaEngine.Ingestion.Pipeline.IngestionConstants;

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
