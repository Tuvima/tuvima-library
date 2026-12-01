using System.Data;
using Dapper;
using MediaEngine.Domain;

namespace MediaEngine.Storage.Details;

public sealed class WorkAssetRow
{
    public Guid WorkId { get; init; }
    public Guid AssetId { get; init; }
}

public sealed class WorkEditionSubtitleRow
{
    public Guid WorkId { get; init; }
    public string? Subtitle { get; init; }
}

public sealed class WorkOverridesRow
{
    public Guid WorkId { get; init; }
    public string? Json { get; init; }
}

public sealed class EntityPairRow
{
    public Guid EntityId { get; init; }
    public string Key { get; init; } = string.Empty;
    public string Value { get; init; } = string.Empty;
}

/// <summary>Read blueprints for the detail pages.</summary>
public static class DetailEpisodeBatchReadRepository
{
    /// <summary>The usable files of a batch of Works, in the order the single-Work reader sees them.</summary>
    public static Task<IEnumerable<WorkAssetRow>> QueryWorkAssetsAsync(IDbConnection conn, byte[][] workBlobs, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<WorkAssetRow>>(conn.Query<WorkAssetRow>(new CommandDefinition(
                """
                SELECT e.work_id AS WorkId, ma.id AS AssetId
                FROM media_assets ma
                INNER JOIN editions e ON e.id = ma.edition_id
                WHERE e.work_id IN @workIds
                  AND ma.status = 'Normal'
                ORDER BY e.work_id, ma.id;
                """,
                new { workIds = workBlobs },
                cancellationToken: ct)));
    }

    /// <summary>The subtitle each Edition of a batch of Works carries, first Edition first.</summary>
    public static Task<IEnumerable<WorkEditionSubtitleRow>> QueryEditionSubtitlesAsync(IDbConnection conn, byte[][] workBlobs, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<WorkEditionSubtitleRow>>(conn.Query<WorkEditionSubtitleRow>(new CommandDefinition(
                """
                SELECT e.work_id AS WorkId, NULLIF(CAST(cv.value AS TEXT), '') AS Subtitle
                FROM editions e
                INNER JOIN canonical_values cv ON cv.entity_id = e.id
                WHERE e.work_id IN @workIds AND cv.key = @subtitle
                ORDER BY e.work_id, e.id;
                """,
                new { workIds = workBlobs, subtitle = MetadataFieldConstants.Subtitle },
                cancellationToken: ct)));
    }

    /// <summary>The single-valued canonical values of a batch of records, narrowed to the given keys.</summary>
    public static Task<IEnumerable<EntityPairRow>> QueryScalarPairsForKeysAsync(IDbConnection conn, byte[][] entityBlobs, string[] keys, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<EntityPairRow>>(conn.Query<EntityPairRow>(new CommandDefinition(
                    "SELECT entity_id AS EntityId, key AS Key, value AS Value FROM canonical_values WHERE entity_id IN @entityIds AND lower(key) IN @keys ORDER BY entity_id, key;",
                    new { entityIds = entityBlobs, keys },
                    cancellationToken: ct)));
    }

    /// <summary>The multi-valued canonical values of a batch of records, narrowed to the given keys.</summary>
    public static Task<IEnumerable<EntityPairRow>> QueryArrayPairsForKeysAsync(IDbConnection conn, byte[][] entityBlobs, string[] keys, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<EntityPairRow>>(conn.Query<EntityPairRow>(new CommandDefinition(
                    "SELECT entity_id AS EntityId, key AS Key, value AS Value FROM canonical_value_arrays WHERE entity_id IN @entityIds AND lower(key) IN @keys ORDER BY entity_id, key, ordinal;",
                    new { entityIds = entityBlobs, keys },
                    cancellationToken: ct)));
    }

    /// <summary>Every single-valued canonical value of a batch of records.</summary>
    public static Task<IEnumerable<EntityPairRow>> QueryScalarPairsAsync(IDbConnection conn, byte[][] entityBlobs, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<EntityPairRow>>(conn.Query<EntityPairRow>(new CommandDefinition(
                "SELECT entity_id AS EntityId, key AS Key, value AS Value FROM canonical_values WHERE entity_id IN @entityIds ORDER BY entity_id, key;",
                new { entityIds = entityBlobs },
                cancellationToken: ct)));
    }

    /// <summary>Every multi-valued canonical value of a batch of records.</summary>
    public static Task<IEnumerable<EntityPairRow>> QueryArrayPairsAsync(IDbConnection conn, byte[][] entityBlobs, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<EntityPairRow>>(conn.Query<EntityPairRow>(new CommandDefinition(
                "SELECT entity_id AS EntityId, key AS Key, value AS Value FROM canonical_value_arrays WHERE entity_id IN @entityIds ORDER BY entity_id, key, ordinal;",
                new { entityIds = entityBlobs },
                cancellationToken: ct)));
    }

    /// <summary>The claims that carry a length or genre for a batch of records, best claim first.</summary>
    public static Task<IEnumerable<EntityPairRow>> QueryTechnicalClaimPairsAsync(IDbConnection conn, byte[][] entityBlobs, string[] claimKeys, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<EntityPairRow>>(conn.Query<EntityPairRow>(new CommandDefinition(
                """
                SELECT entity_id AS EntityId, claim_key AS Key, claim_value AS Value
                FROM metadata_claims
                WHERE entity_id IN @entityIds
                  AND claim_key IN @claimKeys
                  AND NULLIF(CAST(claim_value AS TEXT), '') IS NOT NULL
                ORDER BY entity_id, confidence DESC, claimed_at DESC, rowid;
                """,
                new { entityIds = entityBlobs, claimKeys },
                cancellationToken: ct)));
    }

    /// <summary>The chosen still picture of each episode Work in the batch.</summary>
    public static Task<IEnumerable<SequenceRow>> QueryEpisodeStillRowsAsync(IDbConnection conn, byte[][] ownedIds, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<SequenceRow>>(conn.Query<SequenceRow>(new CommandDefinition("""
                -- readiness: detail page of one item opened by id
                SELECT w.id AS WorkId, art.id AS EpisodeStillAssetId,
                       art.width_px AS EpisodeStillWidthPx, art.height_px AS EpisodeStillHeightPx
                FROM works w LEFT JOIN entity_assets art ON art.id = (
                    SELECT ea.id FROM entity_assets ea
                    WHERE ea.asset_type = 'EpisodeStill'
                      AND (ea.entity_id = w.id OR ea.entity_id IN (SELECT e.id FROM editions e WHERE e.work_id = w.id)
                           OR ea.entity_id IN (SELECT ma.id FROM media_assets ma JOIN editions e ON e.id = ma.edition_id WHERE e.work_id = w.id))
                      AND (ea.local_image_path_s IS NOT NULL OR ea.local_image_path IS NOT NULL)
                    ORDER BY ea.is_preferred DESC, ea.is_user_override DESC, ea.updated_at DESC LIMIT 1)
                WHERE w.id IN @ownedIds
                """, new { ownedIds }, cancellationToken: ct)));
    }

    /// <summary>The stored display overrides of a batch of Works.</summary>
    public static Task<IEnumerable<WorkOverridesRow>> QueryWorkOverridesAsync(IDbConnection conn, byte[][] workIds, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<WorkOverridesRow>>(conn.Query<WorkOverridesRow>(new CommandDefinition(
                "-- readiness: detail page of one item opened by id\nSELECT id AS WorkId, display_overrides_json AS Json FROM works WHERE id IN @workIds;",
                new { workIds },
                cancellationToken: ct)));
    }
}
