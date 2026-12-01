using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Services;
using static MediaEngine.Ingestion.Pipeline.IngestionConstants;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>Turns a processor result into the claims and metadata the pipeline stores.</summary>
internal static class IngestionClaims
{
    internal static IReadOnlyList<MetadataClaim> BuildClaims(
        Guid entityId,
        Processors.Models.ProcessorResult result)
    {
        // One file read, one timestamp, so tied claims keep the file's own order (first author first).
        var claimedAt = DateTimeOffset.UtcNow;
        return result.Claims
            .Select(c => new MetadataClaim
            {
                Id = Guid.NewGuid(),
                EntityId = entityId,
                ProviderId = LocalProcessorProviderId,
                ClaimKey = c.Key,
                ClaimValue = TextEncodingRepair.RepairMojibake(c.Value),
                Confidence = c.Confidence,
                ClaimedAt = claimedAt,
            })
            .ToList();
    }

    internal static IReadOnlyDictionary<string, string> BuildMetadataDict(
        Intelligence.Models.ScoringResult scored)
    {
        return scored.FieldScores
            .Where(f => !string.IsNullOrEmpty(f.WinningValue))
            .ToDictionary(
                f => f.Key,
                f => TextEncodingRepair.RepairMojibake(f.WinningValue!),
                StringComparer.OrdinalIgnoreCase);
    }
}
