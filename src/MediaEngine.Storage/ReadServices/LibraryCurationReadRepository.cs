using Dapper;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage.ReadServices;

public sealed class LibraryCurationSelectedRow
{
    public Guid RequestedEntityId { get; init; }
    public Guid WorkId { get; init; }
    public string MediaType { get; init; } = string.Empty;
    public string WorkKind { get; init; } = string.Empty;
    public Guid? ParentWorkId { get; init; }
}

public sealed class LibraryCurationIdRow
{
    public Guid Id { get; init; }
}

public sealed class LibraryCurationAncestorRow
{
    public Guid WorkId { get; init; }
    public Guid AncestorId { get; init; }
    public int Depth { get; init; }
}

public sealed class LibraryCurationOwnerRow
{
    public Guid WorkId { get; init; }
    public Guid OwnerId { get; init; }
    public int Rank { get; init; }
}

public sealed class LibraryCurationOverrideRow
{
    public Guid WorkId { get; init; }
    public string Key { get; init; } = string.Empty;
    public string Value { get; init; } = string.Empty;
}

public sealed class LibraryCurationValueRow
{
    public Guid OwnerId { get; init; }
    public string Key { get; init; } = string.Empty;
    public string Value { get; init; } = string.Empty;
    public int Ordinal { get; init; }
}

/// <summary>
/// The reads behind a batch edit of library items. They own the GUID-BLOB query shape and batch the selected items so callers do not
/// perform one lookup per item.
/// </summary>
public sealed class LibraryCurationReadRepository(IDatabaseConnection db)
{
    private const int MaxParametersPerQuery = 400;

    // A show sits at most three levels above an episode (show, season, episode); one more level of slack.
    private const int MaxAncestorDepth = 4;

    // SQL literal for an empty JSON object (a raw interpolated string cannot spell the braces itself).
    private const string EmptyJsonObject = "'{}'";

    /// <summary>The selected id is a work or a media asset; either way the batch edits the work's presentation overrides.</summary>
    public Task<List<LibraryCurationSelectedRow>> FindSelectedWorksAsync(Guid[] ids, CancellationToken ct)
    {
        using var conn = db.CreateConnection();
        return Task.FromResult<List<LibraryCurationSelectedRow>>(QueryByIds<LibraryCurationSelectedRow>(conn, ids, values =>
            $"""
            WITH requested(input_id) AS (VALUES {values})
            SELECT r.input_id AS RequestedEntityId, w.id AS WorkId,
                   w.media_type AS MediaType, w.work_kind AS WorkKind, w.parent_work_id AS ParentWorkId
            FROM requested r
            JOIN works w ON w.id = r.input_id
            WHERE {VaultSql.NotVaultEntity("w.id")}
            UNION
            SELECT r.input_id, w.id, w.media_type, w.work_kind, w.parent_work_id
            FROM requested r
            JOIN media_assets ma ON ma.id = r.input_id
            JOIN editions e ON e.id = ma.edition_id
            JOIN works w ON w.id = e.work_id
            WHERE {VaultSql.NotVaultEntity("w.id")};
            """, ct));
    }

    /// <summary>The chain above each work, nearest first, for values a work shows from its show, season or album.</summary>
    public Task<List<LibraryCurationAncestorRow>> FindAncestorsAsync(Guid[] workIds, CancellationToken ct)
    {
        using var conn = db.CreateConnection();
        return Task.FromResult<List<LibraryCurationAncestorRow>>(QueryByIds<LibraryCurationAncestorRow>(conn, workIds, values =>
            $"""
            WITH RECURSIVE requested(input_id) AS (VALUES {values}),
            chain(WorkId, AncestorId, Depth) AS (
                SELECT w.id, w.parent_work_id, 1
                FROM requested r JOIN works w ON w.id = r.input_id
                WHERE w.parent_work_id IS NOT NULL
                UNION ALL
                SELECT c.WorkId, p.parent_work_id, c.Depth + 1
                FROM chain c JOIN works p ON p.id = c.AncestorId
                WHERE p.parent_work_id IS NOT NULL AND c.Depth < {MaxAncestorDepth}
            )
            SELECT WorkId, AncestorId, Depth FROM chain;
            """, ct));
    }

    /// <summary>Every record that can carry a value for a work: the work, its editions and their files.</summary>
    public Task<List<LibraryCurationOwnerRow>> FindOwnersAsync(Guid[] workIds, CancellationToken ct)
    {
        using var conn = db.CreateConnection();
        return Task.FromResult<List<LibraryCurationOwnerRow>>(QueryByIds<LibraryCurationOwnerRow>(conn, workIds, values =>
            $"""
            WITH requested(input_id) AS (VALUES {values})
            SELECT r.input_id AS WorkId, r.input_id AS OwnerId, 0 AS Rank
            FROM requested r
            UNION ALL
            SELECT e.work_id, e.id, 1
            FROM requested r JOIN editions e ON e.work_id = r.input_id
            UNION ALL
            SELECT e.work_id, ma.id, 2
            FROM requested r
            JOIN editions e ON e.work_id = r.input_id
            JOIN media_assets ma ON ma.edition_id = e.id;
            """, ct));
    }

    /// <summary>Stored presentation overrides. SQLite reads the JSON, so a malformed document simply has no entries.</summary>
    public Task<List<LibraryCurationOverrideRow>> ReadOverridesAsync(Guid[] workIds, CancellationToken ct)
    {
        using var conn = db.CreateConnection();
        return Task.FromResult<List<LibraryCurationOverrideRow>>(QueryByIds<LibraryCurationOverrideRow>(conn, workIds, values =>
            $"""
            WITH requested(input_id) AS (VALUES {values})
            SELECT w.id AS WorkId, j.key AS Key, CAST(j.value AS TEXT) AS Value
            FROM requested r
            JOIN works w ON w.id = r.input_id
            JOIN json_each(CASE WHEN json_valid(w.display_overrides_json) THEN w.display_overrides_json ELSE {EmptyJsonObject} END) j
            WHERE j.type = 'text';
            """, ct));
    }

    /// <summary>The multi-valued provider data on those records for the wanted fields.</summary>
    public Task<List<LibraryCurationValueRow>> ReadArrayValuesAsync(Guid[] ownerIds, string[] wantedKeys, CancellationToken ct)
    {
        using var conn = db.CreateConnection();
        return Task.FromResult<List<LibraryCurationValueRow>>(QueryByIds<LibraryCurationValueRow>(conn, ownerIds, values =>
            $"""
            WITH requested(input_id) AS (VALUES {values})
            SELECT a.entity_id AS OwnerId, a.key AS Key, a.value AS Value, a.ordinal AS Ordinal
            FROM requested r
            JOIN canonical_value_arrays a ON a.entity_id = r.input_id
            WHERE a.key IN ({KeyList(wantedKeys)}) AND NULLIF(TRIM(a.value), '') IS NOT NULL;
            """, ct));
    }

    /// <summary>The single-valued provider data on those records for the wanted fields.</summary>
    public Task<List<LibraryCurationValueRow>> ReadScalarValuesAsync(Guid[] ownerIds, string[] wantedKeys, CancellationToken ct)
    {
        using var conn = db.CreateConnection();
        return Task.FromResult<List<LibraryCurationValueRow>>(QueryByIds<LibraryCurationValueRow>(conn, ownerIds, values =>
            $"""
            WITH requested(input_id) AS (VALUES {values})
            SELECT c.entity_id AS OwnerId, c.key AS Key, c.value AS Value, 0 AS Ordinal
            FROM requested r
            JOIN canonical_values c ON c.entity_id = r.input_id
            WHERE c.key IN ({KeyList(wantedKeys)}) AND NULLIF(TRIM(c.value), '') IS NOT NULL;
            """, ct));
    }

    /// <summary>The given ids that are an Edition, a collection or a person rather than a title.</summary>
    public Task<List<LibraryCurationIdRow>> FindNonTitleIdsAsync(Guid[] ids, CancellationToken ct)
    {
        using var conn = db.CreateConnection();
        return Task.FromResult<List<LibraryCurationIdRow>>(QueryByIds<LibraryCurationIdRow>(conn, ids, values =>
            $"""
            WITH requested(input_id) AS (VALUES {values})
            SELECT r.input_id AS Id FROM requested r JOIN editions e ON e.id = r.input_id
            UNION
            SELECT r.input_id FROM requested r JOIN collections c ON c.id = r.input_id
            UNION
            SELECT r.input_id FROM requested r JOIN persons p ON p.id = r.input_id;
            """, ct));
    }

    private static string KeyList(IEnumerable<string> keys) =>
        string.Join(", ", keys.Select(key => $"'{key.Replace("'", "''", StringComparison.Ordinal)}'"));

    private static List<T> QueryByIds<T>(
        System.Data.IDbConnection conn,
        IReadOnlyCollection<Guid> ids,
        Func<string, string> sql,
        CancellationToken ct)
    {
        var rows = new List<T>();
        foreach (var batch in ids.Chunk(MaxParametersPerQuery))
        {
            ct.ThrowIfCancellationRequested();
            var parameters = new DynamicParameters();
            var values = new string[batch.Length];
            for (var i = 0; i < batch.Length; i++)
            {
                var name = $"id{i}";
                values[i] = $"(@{name})";
                parameters.Add(name, GuidSql.ToBlob(batch[i]));
            }

            rows.AddRange(conn.Query<T>(new CommandDefinition(
                sql(string.Join(", ", values)),
                parameters,
                cancellationToken: ct)));
        }

        return rows;
    }
}
