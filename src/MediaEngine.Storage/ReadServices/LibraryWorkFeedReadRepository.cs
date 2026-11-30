using Dapper;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage.ReadServices;

/// <summary>One Work of the library work feed with the file that stands for it.</summary>
public sealed class LibraryWorkFeedRow
{
    public Guid WorkId { get; init; }
    public Guid? CollectionId { get; init; }
    public string MediaType { get; init; } = string.Empty;
    public string? WorkKind { get; init; }
    public int? Ordinal { get; init; }
    public Guid RootWorkId { get; init; }
    public Guid AssetId { get; init; }
    public string? FirstClaimedAt { get; init; }
}

/// <summary>One scalar canonical value of an item.</summary>
public sealed class LibraryCanonicalValueRow
{
    public Guid EntityId { get; init; }
    public string Key { get; init; } = string.Empty;
    public string Value { get; init; } = string.Empty;
}

/// <summary>One entry of a multi-valued canonical field of an item.</summary>
public sealed class LibraryCanonicalArrayRow
{
    public Guid EntityId { get; init; }
    public string Value { get; init; } = string.Empty;
    public int Ordinal { get; init; }
}

/// <summary>Reads the library work feed: one page of Works, newest first, and the canonical values the feed shows beside them.</summary>
public sealed class LibraryWorkFeedReadRepository(IDatabaseConnection db)
{
    private const int MaxParametersPerQuery = 400;

    /// <summary>One page of Works (the caller asks for one row past the page to know whether another page exists).</summary>
    public Task<List<LibraryWorkFeedRow>> ReadWorkRowsAsync(
        int limit,
        int offset,
        IReadOnlySet<Guid>? allowedWorkIds,
        CancellationToken ct)
    {
        using var conn = db.CreateConnection();

        var visibleWorkPredicate = WorkReadinessSql.ReadyWorkPredicate("w");
        var visibleAssetPredicate = HomeVisibilitySql.VisibleAssetPathPredicate("ad.file_path_root");
        return Task.FromResult<List<LibraryWorkFeedRow>>((conn.Query<LibraryWorkFeedRow>(new CommandDefinition(
            $"""
            WITH asset_dates AS (
                SELECT
                    ma.id AS asset_id,
                    e.work_id AS work_id,
                    MIN(mc.claimed_at) AS created_at,
                    COALESCE(ma.file_path_root, '') AS file_path_root
                FROM media_assets ma
                INNER JOIN editions e ON e.id = ma.edition_id
                LEFT JOIN metadata_claims mc ON mc.entity_id = ma.id
                GROUP BY ma.id, e.work_id, ma.file_path_root
            ),
            ranked_assets AS (
                SELECT
                    w.id AS work_id,
                    w.collection_id AS collection_id,
                    w.media_type AS media_type,
                    w.work_kind AS work_kind,
                    w.ordinal AS ordinal,
                    COALESCE(gp.id, p.id, w.id) AS root_work_id,
                    ad.asset_id AS asset_id,
                    MIN(ad.created_at) OVER (PARTITION BY w.id) AS first_claimed_at,
                    ROW_NUMBER() OVER (
                        PARTITION BY w.id
                        ORDER BY
                            CASE WHEN ad.created_at IS NULL THEN 1 ELSE 0 END,
                            ad.created_at ASC,
                            ad.asset_id
                    ) AS asset_rank
                FROM works w
                INNER JOIN asset_dates ad ON ad.work_id = w.id
                LEFT JOIN works p ON p.id = w.parent_work_id
                LEFT JOIN works gp ON gp.id = p.parent_work_id
                WHERE w.work_kind != 'parent'
                  AND {visibleWorkPredicate}
                  AND {visibleAssetPredicate}
                  AND {VaultSql.NotVaultAsset("ad.asset_id")}
                  AND (@RestrictWorks = 0 OR w.id IN (SELECT unhex(value) FROM json_each(@AllowedWorkIds)))
            )
            SELECT
                work_id AS WorkId,
                collection_id AS CollectionId,
                media_type AS MediaType,
                work_kind AS WorkKind,
                ordinal AS Ordinal,
                root_work_id AS RootWorkId,
                asset_id AS AssetId,
                first_claimed_at AS FirstClaimedAt
            FROM ranked_assets
            WHERE asset_rank = 1
            ORDER BY
                CASE WHEN first_claimed_at IS NULL THEN 1 ELSE 0 END,
                first_claimed_at DESC,
                work_id
            LIMIT @LimitPlusOne OFFSET @Offset;
            """,
            new
            {
                LimitPlusOne = limit + 1,
                Offset = offset,
                RestrictWorks = allowedWorkIds is null ? 0 : 1,
                AllowedWorkIds = GuidSql.ToJsonHexArray(allowedWorkIds ?? new HashSet<Guid>()),
            },
            cancellationToken: ct))).ToList());
    }

    /// <summary>The scalar canonical values of the given items.</summary>
    public Task<List<LibraryCanonicalValueRow>> LoadCanonicalValueRowsAsync(
        IEnumerable<Guid> entityIds,
        CancellationToken ct)
    {
        using var conn = db.CreateConnection();
        var rows = new List<LibraryCanonicalValueRow>();
        foreach (var batch in entityIds
            .Where(id => id != Guid.Empty)
            .Distinct()
            .Chunk(MaxParametersPerQuery))
        {
            ct.ThrowIfCancellationRequested();
            rows.AddRange(conn.Query<LibraryCanonicalValueRow>(new CommandDefinition(
                """
                SELECT entity_id AS EntityId, key AS [Key], value AS Value
                FROM canonical_values
                WHERE entity_id IN @ids;
                """,
                new { ids = batch.Select(GuidSql.ToBlob).ToArray() },
                cancellationToken: ct)));
        }

        return Task.FromResult<List<LibraryCanonicalValueRow>>(rows);
    }

    /// <summary>The entries of one multi-valued canonical field of the given items.</summary>
    public Task<List<LibraryCanonicalArrayRow>> LoadCanonicalArrayRowsAsync(
        IEnumerable<Guid> entityIds,
        string key,
        CancellationToken ct)
    {
        using var conn = db.CreateConnection();
        var rows = new List<LibraryCanonicalArrayRow>();
        foreach (var batch in entityIds
            .Where(id => id != Guid.Empty)
            .Distinct()
            .Chunk(MaxParametersPerQuery))
        {
            ct.ThrowIfCancellationRequested();
            rows.AddRange(conn.Query<LibraryCanonicalArrayRow>(new CommandDefinition(
                """
                SELECT entity_id AS EntityId, value AS Value, ordinal AS Ordinal
                FROM canonical_value_arrays
                WHERE entity_id IN @ids
                  AND key = @key
                ORDER BY entity_id, ordinal;
                """,
                new { ids = batch.Select(GuidSql.ToBlob).ToArray(), key },
                cancellationToken: ct)));
        }

        return Task.FromResult<List<LibraryCanonicalArrayRow>>(rows);
    }
}
