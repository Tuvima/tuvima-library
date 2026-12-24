using MediaEngine.Domain;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;

namespace MediaEngine.Ingestion.Services;

/// <summary>
/// Resolves each writable field from its declared owner in the asset lineage.
/// Asset values remain a compatibility fallback for libraries populated before
/// work and edition scoped canonical values were available.
/// </summary>
public static class EffectiveWritebackMetadataComposer
{
    public static IReadOnlyDictionary<string, string> Compose(
        WorkLineage lineage,
        IReadOnlyDictionary<Guid, IReadOnlyList<CanonicalValue>> valuesByEntity,
        IReadOnlySet<string> allowedFields,
        IReadOnlySet<string> excludedFields)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        valuesByEntity.TryGetValue(lineage.AssetId, out var assetValues);
        var assetByKey = (assetValues ?? [])
            .Where(value => !string.IsNullOrWhiteSpace(value.Key))
            .GroupBy(value => value.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Value, StringComparer.OrdinalIgnoreCase);

        foreach (var key in allowedFields)
        {
            if (excludedFields.Contains(key))
            {
                continue;
            }

            if (lineage.MediaType == MediaType.Music
                && key.Equals(BridgeIdKeys.MusicBrainzReleaseId, StringComparison.OrdinalIgnoreCase))
            {
                if (AlignedReleaseId(lineage, valuesByEntity) is { } release)
                {
                    result[BridgeIdKeys.MusicBrainzReleaseId] = release.ToString("D");
                }
                continue;
            }

            var ownerId = ClaimScopeCatalog.GetScope(key, lineage.MediaType) switch
            {
                ClaimScope.Parent => lineage.TargetForParentScope,
                ClaimScope.Edition => lineage.EditionId,
                ClaimScope.Asset => lineage.AssetId,
                _ => lineage.TargetForSelfScope,
            };

            string? value = null;
            if (valuesByEntity.TryGetValue(ownerId, out var ownerValues))
            {
                value = ownerValues.FirstOrDefault(candidate =>
                    string.Equals(candidate.Key, key, StringComparison.OrdinalIgnoreCase))?.Value;
            }

            if (string.IsNullOrWhiteSpace(value) && assetByKey.TryGetValue(key, out var legacyValue))
            {
                value = legacyValue;
            }

            if (!string.IsNullOrWhiteSpace(value))
            {
                result[key] = value;
            }
        }

        return result;
    }

    // The catalog groups releases on an album parent. That grouping alone
    // cannot identify the pressing of a particular file. Require specific
    // evidence and skip this field if any part of the lineage disagrees.
    private static Guid? AlignedReleaseId(
        WorkLineage lineage,
        IReadOnlyDictionary<Guid, IReadOnlyList<CanonicalValue>> valuesByEntity)
    {
        Guid? releaseId = null;
        var hasLocalEvidence = false;
        foreach (var entityId in new[] { lineage.AssetId, lineage.EditionId, lineage.WorkId, lineage.TargetForParentScope }.Distinct())
        {
            if (entityId == Guid.Empty || !valuesByEntity.TryGetValue(entityId, out var claims))
            {
                continue;
            }
            foreach (var claim in claims)
            {
                if (!string.Equals(claim.Key, BridgeIdKeys.MusicBrainzReleaseId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (claim.IsConflicted || claim.NeedsReview
                    || !Guid.TryParseExact(claim.Value, "D", out var id) || id == Guid.Empty
                    || (releaseId.HasValue && id != releaseId.Value))
                {
                    return null;
                }
                releaseId = id;
                hasLocalEvidence |= entityId == lineage.AssetId || entityId == lineage.EditionId;
            }
        }
        return hasLocalEvidence ? releaseId : null;
    }
}
