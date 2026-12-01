using Dapper;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage.ReadServices;

/// <summary>The Work row of a Work detail.</summary>
public sealed class WorkDetailRow
{
    public Guid Id { get; init; }
    public Guid? CollectionId { get; init; }
    public Guid? ParentWorkId { get; init; }
    public string MediaType { get; init; } = string.Empty;
    public string WorkKind { get; init; } = string.Empty;
    public int? Ordinal { get; init; }
    public bool IsCatalogOnly { get; init; }
    public string? WikidataQid { get; init; }
}

/// <summary>An Edition of a Work.</summary>
public sealed class WorkDetailEditionRow
{
    public Guid Id { get; init; }
    public Guid WorkId { get; init; }
    public string? FormatLabel { get; init; }
    public string? WikidataQid { get; init; }
}

/// <summary>A normal, present file of an Edition.</summary>
public sealed class WorkDetailAssetRow
{
    public Guid Id { get; init; }
    public Guid EditionId { get; init; }
    public string FilePathRoot { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
}

/// <summary>A canonical value of an item with the provider that won it.</summary>
public sealed class WorkDetailCanonicalValueRow
{
    public Guid EntityId { get; init; }
    public string Key { get; init; } = string.Empty;
    public string Value { get; init; } = string.Empty;
    public Guid? WinningProviderId { get; init; }
    public DateTimeOffset LastScoredAt { get; init; }
}

/// <summary>Everything the Work detail reads: the Work, its Editions and files, and the canonical values of the Work and of the Editions and files.</summary>
public sealed record WorkDetailRows(
    WorkDetailRow Work,
    IReadOnlyList<WorkDetailCanonicalValueRow> WorkValues,
    IReadOnlyList<WorkDetailEditionRow> Editions,
    IReadOnlyList<WorkDetailAssetRow> Assets,
    IReadOnlyList<WorkDetailCanonicalValueRow> EditionAndAssetValues);

/// <summary>Reads one Work with its Editions, files and canonical values. A Work with any file in a Vault library answers like an unknown id.</summary>
public sealed class WorkDetailReadRepository(IDatabaseConnection db)
{
    public Task<WorkDetailRows?> ReadAsync(Guid workId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = db.CreateConnection();
        workId = WorkRedirects.Resolve(connection, workId);

        // A work with any file in a Vault library does not exist here (Videos spec D17): it answers like an unknown id.
        var row = connection.QuerySingleOrDefault<WorkDetailRow>(new CommandDefinition($"""
            -- readiness: lookup of one work by id
            SELECT id AS Id,
                   collection_id AS CollectionId,
                   parent_work_id AS ParentWorkId,
                   media_type AS MediaType,
                   work_kind AS WorkKind,
                   ordinal AS Ordinal,
                   is_catalog_only AS IsCatalogOnly,
                   wikidata_qid AS WikidataQid
            FROM works
            WHERE id = @workId
              AND {VaultSql.NotVaultEntity("works.id")}
            LIMIT 1;
            """, new { workId }, cancellationToken: ct));

        if (row is null)
        {
            return Task.FromResult<WorkDetailRows?>(null);
        }

        var workValues = LoadCanonicalValueRows(connection, [workId], ct);

        var editionRows = (connection.Query<WorkDetailEditionRow>(new CommandDefinition("""
            SELECT id AS Id,
                   work_id AS WorkId,
                   format_label AS FormatLabel,
                   wikidata_qid AS WikidataQid
            FROM editions
            WHERE work_id = @workId
            ORDER BY COALESCE(format_label, ''), id;
            """, new { workId }, cancellationToken: ct))).ToList();

        List<WorkDetailAssetRow> assetRows = editionRows.Count == 0
            ? []
            : (connection.Query<WorkDetailAssetRow>(new CommandDefinition($"""
                SELECT id AS Id,
                       edition_id AS EditionId,
                       file_path_root AS FilePathRoot,
                       status AS Status
                FROM media_assets
                WHERE edition_id IN @editionIds
                  AND status = 'Normal'
                  AND is_orphaned = 0
                  AND {VaultSql.NotVaultAsset("media_assets.id")}
                ORDER BY file_path_root;
                """, new { editionIds = editionRows.Select(edition => GuidSql.ToBlob(edition.Id)).ToArray() }, cancellationToken: ct))).ToList();

        var canonicalEntityIds = editionRows.Select(edition => edition.Id)
            .Concat(assetRows.Select(asset => asset.Id))
            .Distinct()
            .ToArray();
        var entityValues = LoadCanonicalValueRows(connection, canonicalEntityIds, ct);

        return Task.FromResult<WorkDetailRows?>(new WorkDetailRows(row, workValues, editionRows, assetRows, entityValues));
    }

    private static List<WorkDetailCanonicalValueRow> LoadCanonicalValueRows(
        System.Data.IDbConnection connection,
        IReadOnlyCollection<Guid> entityIds,
        CancellationToken ct)
    {
        if (entityIds.Count == 0)
        {
            return [];
        }

        var rows = connection.Query<WorkDetailCanonicalValueRow>(new CommandDefinition("""
            SELECT entity_id AS EntityId,
                   key AS Key,
                   value AS Value,
                   winning_provider_id AS WinningProviderId,
                   last_scored_at AS LastScoredAt
            FROM canonical_values
            WHERE entity_id IN @entityIds
            ORDER BY key;
            """, new { entityIds = entityIds.Select(GuidSql.ToBlob).ToArray() }, cancellationToken: ct));

        return rows.ToList();
    }
}
