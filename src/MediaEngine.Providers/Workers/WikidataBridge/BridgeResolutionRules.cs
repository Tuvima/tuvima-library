using MediaEngine.Domain;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Services;
using MediaEngine.Providers.Helpers;

namespace MediaEngine.Providers.Workers.WikidataBridge;

/// <summary>The rules that pick which bridge IDs and canonical values count for a job, and how a resolution is named (pure functions, no stored state).</summary>
internal static class BridgeResolutionRules
{
    internal static IReadOnlyList<BridgeIdEntry> CollectScopedBridgeIdsForResolution(
        Guid jobEntityId,
        MediaType mediaType,
        WorkLineage? lineage,
        IReadOnlyDictionary<Guid, IReadOnlyList<BridgeIdEntry>> allBridgeIds)
    {
        var entries = new List<BridgeIdEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddEntries(Guid entityId, Func<string, bool> include)
        {
            if (!allBridgeIds.TryGetValue(entityId, out var entityEntries))
            {
                return;
            }

            foreach (var entry in entityEntries)
            {
                if (IsWikidataEvidence(entry.ProviderId)
                    || string.IsNullOrWhiteSpace(entry.IdType)
                    || string.IsNullOrWhiteSpace(entry.IdValue)
                    || !include(entry.IdType))
                {
                    continue;
                }

                if (seen.Add($"{entry.IdType}\u001f{entry.IdValue}"))
                {
                    entries.Add(entry);
                }
            }
        }

        // Include legacy/current asset-scoped rows unfiltered so in-flight
        // batches can still resolve after a worker restart.
        AddEntries(jobEntityId, _ => true);

        if (lineage is null)
        {
            return entries;
        }

        var selfId = lineage.TargetForSelfScope;
        var parentId = lineage.TargetForParentScope;

        if (selfId == parentId)
        {
            AddEntries(selfId, _ => true);
            return entries;
        }

        AddEntries(selfId, key => !ClaimScopeCatalog.IsParentScoped(key, mediaType));
        AddEntries(parentId, key => ClaimScopeCatalog.IsParentScoped(key, mediaType));
        return entries;
    }

    internal static IReadOnlyList<BridgeIdEntry> MergeCanonicalBridgeIdsForResolution(
        Guid jobEntityId,
        MediaType mediaType,
        WorkLineage? lineage,
        IReadOnlyList<BridgeIdEntry> bridgeIds,
        IReadOnlyList<CanonicalValue> canonicals)
    {
        var entries = bridgeIds.ToList();
        // Local processors store one generic ISBN. Give it its property-specific name
        // before the configured scope discards keys that aren't valid search targets.
        var localEdition = mediaType is MediaType.Books or MediaType.Audiobooks
            ? IsbnValidation.EditionNumbers(LocalIsbn(canonicals, jobEntityId)) : null;
        if (localEdition.HasValue)
        {
            foreach (var file in canonicals.Where(c => c.Key == BridgeIdKeys.Isbn && c.EntityId == jobEntityId
                && c.WinningProviderId != WellKnownProviders.Wikidata && !c.IsConflicted))
            {
                var id = BookEvidence.TypedIsbn(file.Value);
                if (id is null)
                {
                    continue;
                }

                entries.RemoveAll(e => e.IdType is BridgeIdKeys.Isbn10 or BridgeIdKeys.Isbn13
                    && IsbnValidation.EditionNumbers(e.IdValue) != localEdition);
                if (entries.Any(e => e.IdType == id.Value.Type))
                {
                    continue;
                }

                entries.Add(new BridgeIdEntry
                {
                    EntityId = jobEntityId,
                    IdType = id.Value.Type,
                    IdValue = id.Value.Number,
                    ProviderId = file.WinningProviderId?.ToString(),
                    CreatedAt = file.LastScoredAt,
                });
            }
        }
        var seen = new HashSet<string>(
            entries.Select(entry => $"{entry.IdType}\u001f{entry.IdValue}"),
            StringComparer.OrdinalIgnoreCase);

        foreach (var canonical in canonicals)
        {
            if (localEdition.HasValue && canonical.Key is BridgeIdKeys.Isbn10 or BridgeIdKeys.Isbn13
                && IsbnValidation.EditionNumbers(canonical.Value) != localEdition)
            {
                continue;
            }

            if (canonical.WinningProviderId == WellKnownProviders.Wikidata
                || string.IsNullOrWhiteSpace(canonical.Key)
                || string.IsNullOrWhiteSpace(canonical.Value)
                || !BridgeIdHelper.IsBridgeId(canonical.Key)
                || !BridgeIdIsInResolutionScope(canonical.EntityId, canonical.Key, jobEntityId, mediaType, lineage))
            {
                continue;
            }

            if (!seen.Add($"{canonical.Key}\u001f{canonical.Value}"))
            {
                continue;
            }

            entries.Add(new BridgeIdEntry
            {
                Id = Guid.NewGuid(),
                EntityId = canonical.EntityId,
                IdType = canonical.Key,
                IdValue = canonical.Value,
                ProviderId = canonical.WinningProviderId?.ToString(),
                CreatedAt = canonical.LastScoredAt,
            });
        }

        return entries;
    }

    internal static string? LocalIsbn(IReadOnlyList<CanonicalValue> canonicals, Guid entityId) =>
        canonicals.FirstOrDefault(c => c.EntityId == entityId && c.Key == BridgeIdKeys.Isbn
            && c.WinningProviderId != WellKnownProviders.Wikidata && !c.IsConflicted)?.Value;

    // A previous reconciliation output cannot independently corroborate a new one.
    private static bool IsWikidataEvidence(string? provider) =>
        Guid.TryParse(provider, out var id) && id == WellKnownProviders.Wikidata
        || string.Equals(provider, "wikidata", StringComparison.OrdinalIgnoreCase);

    internal static string ResolveBridgeResolutionScope(MediaType mediaType) =>
        mediaType == MediaType.Music ? "MusicAlbum" : mediaType.ToString();

    internal static string ResolveQidResolutionMethod(MediaType mediaType, string matchedBy) =>
        mediaType switch
        {
            MediaType.TV => "tv_show_rollup",
            MediaType.Music => "music_album_rollup",
            _ when string.Equals(matchedBy, "bridge_id", StringComparison.OrdinalIgnoreCase) => "bridge",
            _ when string.Equals(matchedBy, "music_album", StringComparison.OrdinalIgnoreCase) => "album",
            _ => matchedBy,
        };

    internal static IReadOnlyList<string> ResolvePreferredBridgeIds(
        IReadOnlyDictionary<string, List<string>> preferredBridgeIds,
        MediaType mediaType)
    {
        if (preferredBridgeIds.TryGetValue(mediaType.ToString(), out var direct))
        {
            return direct;
        }

        if (mediaType == MediaType.TV
            && preferredBridgeIds.TryGetValue("TV Shows", out var tvShows))
        {
            return tvShows;
        }

        return [];
    }

    private static bool BridgeIdIsInResolutionScope(
        Guid entityId,
        string key,
        Guid jobEntityId,
        MediaType mediaType,
        WorkLineage? lineage)
    {
        if (entityId == jobEntityId || lineage is null)
        {
            return true;
        }

        var selfId = lineage.TargetForSelfScope;
        var parentId = lineage.TargetForParentScope;

        if (selfId == parentId)
        {
            return entityId == selfId;
        }

        if (entityId == selfId)
        {
            return !ClaimScopeCatalog.IsParentScoped(key, mediaType);
        }

        if (entityId == parentId)
        {
            return ClaimScopeCatalog.IsParentScoped(key, mediaType);
        }

        return false;
    }

    internal static IReadOnlyList<CanonicalValue> CollectScopedCanonicalsForResolution(
        Guid jobEntityId,
        WorkLineage? lineage,
        IReadOnlyDictionary<Guid, IReadOnlyList<CanonicalValue>> allCanonicals)
    {
        var values = new List<CanonicalValue>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddValues(Guid entityId)
        {
            if (!allCanonicals.TryGetValue(entityId, out var entityValues))
            {
                return;
            }

            foreach (var value in entityValues)
            {
                if (value.WinningProviderId == WellKnownProviders.Wikidata || string.IsNullOrWhiteSpace(value.Key))
                {
                    continue;
                }

                if (seen.Add($"{value.Key}\u001f{value.Value}"))
                {
                    values.Add(value);
                }
            }
        }

        AddValues(jobEntityId);

        if (lineage is not null)
        {
            AddValues(lineage.TargetForSelfScope);
            AddValues(lineage.TargetForParentScope);
        }

        return values;
    }

    internal static bool IsBridgeIdCompatibleWithMediaType(string key, MediaType mediaType)
    {
        if (string.Equals(key, BridgeIdKeys.ComicVineId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, BridgeIdKeys.ComicVineVolumeId, StringComparison.OrdinalIgnoreCase))
        {
            return mediaType == MediaType.Comics;
        }

        if (string.Equals(key, BridgeIdKeys.TmdbEpisodeId, StringComparison.OrdinalIgnoreCase))
        {
            return mediaType == MediaType.TV;
        }

        return true;
    }

    internal static Guid ResolveBridgeIdEntityId(WorkLineage? lineage, Guid assetId, string key)
    {
        if (lineage is null)
        {
            return assetId;
        }

        return ClaimScopeCatalog.IsParentScoped(key, lineage.MediaType)
            ? lineage.TargetForParentScope
            : lineage.TargetForSelfScope;
    }
}

