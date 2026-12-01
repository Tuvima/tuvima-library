using System.Data;
using Dapper;

namespace MediaEngine.Storage.Details;

public sealed record OwnedFormatRow(Guid EditionId, string? FormatLabel, Guid AssetId, string FilePathRoot, string? AssetCoverUrl, string? EditionCoverUrl, string? Runtime, string? PageCount, string? Narrator, double? ProgressPct);

public sealed class ContributorTargetRow
{
    public Guid WorkId { get; init; }
    public Guid? RootWorkId { get; init; }
    public Guid? AssetId { get; init; }
}

public sealed class ContributorClaimRow
{
    public long RowNumber { get; init; }
    public string ClaimKey { get; init; } = string.Empty;
    public string ClaimValue { get; init; } = string.Empty;
}

/// <summary>Read blueprints for the detail pages.</summary>
public static class DetailContributorReadRepository
{
    /// <summary>The Editions and files of a Work with their cover, length and the owner's progress.</summary>
    public static Task<IEnumerable<OwnedFormatRow>> QueryOwnedFormatsAsync(
        IDbConnection conn,
        Guid workId,
        Guid defaultOwnerUserId,
        IReadOnlyList<Guid>? authorizedAssetIds,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<OwnedFormatRow>>(conn.Query<OwnedFormatRow>(new CommandDefinition(
            """
            SELECT e.id AS EditionId,
                   e.format_label AS FormatLabel,
                   ma.id AS AssetId,
                   ma.file_path_root AS FilePathRoot,
                   (SELECT value FROM canonical_values WHERE entity_id = ma.id AND key IN ('cover_url', 'cover') ORDER BY CASE key WHEN 'cover_url' THEN 0 ELSE 1 END LIMIT 1) AS AssetCoverUrl,
                   (SELECT value FROM canonical_values WHERE entity_id = e.id AND key IN ('cover_url', 'cover') ORDER BY CASE key WHEN 'cover_url' THEN 0 ELSE 1 END LIMIT 1) AS EditionCoverUrl,
                   (SELECT value FROM canonical_values WHERE entity_id = ma.id AND key = 'runtime' LIMIT 1) AS Runtime,
                   (SELECT value FROM canonical_values WHERE entity_id = ma.id AND key = 'page_count' LIMIT 1) AS PageCount,
                   (SELECT value FROM canonical_value_arrays WHERE entity_id = ma.id AND key = 'narrator' ORDER BY ordinal LIMIT 1) AS Narrator,
                   us.progress_pct AS ProgressPct
            FROM editions e
            INNER JOIN media_assets ma ON ma.edition_id = e.id
            LEFT JOIN user_states us ON us.asset_id = ma.id
                                    AND us.user_id = @defaultOwnerUserId
            WHERE e.work_id = @workId
              AND ma.status = 'Normal'
              AND (@filterAssets=0 OR ma.id IN (SELECT unhex(value) FROM json_each(@authorizedAssetIds)))
            ORDER BY COALESCE(e.format_label, ''), ma.file_path_root;
            """,
            new
            {
                workId,
                defaultOwnerUserId,
                filterAssets = authorizedAssetIds is null ? 0 : 1,
                authorizedAssetIds = GuidSql.ToJsonHexArray(authorizedAssetIds ?? []),
            },
            cancellationToken: ct)));
    }

    /// <summary>A Work with the top Work above it and its first file, the records that carry its credits.</summary>
    public static Task<ContributorTargetRow?> FindContributorTargetAsync(IDbConnection conn, Guid workId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<ContributorTargetRow?>(conn.QueryFirstOrDefault<ContributorTargetRow>(new CommandDefinition(
            """
            -- readiness: detail page of one item opened by id
            SELECT w.id AS WorkId,
                   COALESCE(gp.id, p.id, w.id) AS RootWorkId,
                   MIN(ma.id) AS AssetId
            FROM works w
            LEFT JOIN works p ON p.id = w.parent_work_id
            LEFT JOIN works gp ON gp.id = p.parent_work_id
            LEFT JOIN editions e ON e.work_id = w.id
            LEFT JOIN media_assets ma ON ma.edition_id = e.id
            WHERE w.id = @workId
            GROUP BY w.id, gp.id, p.id;
            """,
            new { workId },
            cancellationToken: ct)));
    }

    /// <summary>The claims that name the contributors of one field of an item, in the order they were made.</summary>
    public static Task<IEnumerable<ContributorClaimRow>> QueryContributorClaimsAsync(IDbConnection conn, Guid entityId, string canonicalArrayKey, string qidKey, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<ContributorClaimRow>>(conn.Query<ContributorClaimRow>(new CommandDefinition(
            """
            SELECT mc.rowid       AS RowNumber,
                   mc.claim_key   AS ClaimKey,
                   mc.claim_value AS ClaimValue
            FROM metadata_claims mc
            WHERE mc.entity_id = @entityId
              AND mc.claim_key IN @claimKeys
              AND NULLIF(mc.claim_value, '') IS NOT NULL
            ORDER BY mc.rowid;
            """,
            new { entityId, claimKeys = new[] { canonicalArrayKey, qidKey } },
            cancellationToken: ct)));
    }

    /// <summary>The people (among the given ids) whose details are still being gathered: no enrichment yet and work still queued or running for a file they are credited on.</summary>
    public static IEnumerable<Guid> QueryPeopleStillUpdating(IDbConnection conn, byte[][] ids, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return conn.Query<Guid>(new CommandDefinition("""
            SELECT DISTINCT p.id FROM persons p
            WHERE p.id IN @ids AND p.enriched_at IS NULL AND EXISTS (
                SELECT 1 FROM person_media_links link
                WHERE link.person_id = p.id AND (
                    EXISTS (SELECT 1 FROM media_operations operation
                        WHERE operation.entity_id = link.media_asset_id
                          AND operation.operation_type = 'enrichment.people'
                          AND operation.status IN ('pending','queued','leased','running','retry_waiting','failed_retryable'))
                    OR EXISTS (SELECT 1 FROM identity_jobs job
                        WHERE job.entity_id = link.media_asset_id
                          AND job.state IN ('Queued','RetailSearching','RetailMatched','BridgeSearching','Hydrating','UniverseEnriching'))))
            """, new { ids }, cancellationToken: ct));
    }
}
