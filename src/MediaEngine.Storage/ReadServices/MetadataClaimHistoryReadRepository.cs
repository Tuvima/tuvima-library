using Dapper;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage.ReadServices;

/// <summary>The lookups behind an item's claim history: whether it is in a Vault library, and the files of a Work.</summary>
public sealed class MetadataClaimHistoryReadRepository(IDatabaseConnection db)
{
    /// <summary>The ids of every file of a Work, through its editions.</summary>
    public Task<List<Guid>> GetAssetIdsOfWorkAsync(Guid workId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = db.CreateConnection();
        return Task.FromResult<List<Guid>>((conn.Query<Guid>(new CommandDefinition(
            """
            SELECT ma.id
            FROM media_assets ma
            INNER JOIN editions e ON ma.edition_id = e.id
            WHERE e.work_id = @WorkId;
            """,
            new { WorkId = workId },
            cancellationToken: ct))).ToList());
    }

    /// <summary>True when the id is, or sits under, something in a Vault library.</summary>
    public Task<bool> IsVaultEntityAsync(Guid entityId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = db.CreateConnection();
        return Task.FromResult<bool>(conn.ExecuteScalar<bool>(new CommandDefinition(
            $"SELECT NOT ({VaultSql.NotVaultAnyEntity("@EntityId")});",
            new { EntityId = GuidSql.ToBlob(entityId) },
            cancellationToken: ct)));
    }
}
