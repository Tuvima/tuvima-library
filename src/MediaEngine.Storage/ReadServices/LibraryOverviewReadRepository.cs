using Dapper;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage.ReadServices;

/// <summary>The counts behind the Library overview: Works first seen since a moment, and identity jobs per state. A Vault library never counts.</summary>
public sealed class LibraryOverviewReadRepository(IDatabaseConnection db)
{
    /// <summary>How many Works were first claimed on or after <paramref name="sinceIso"/> (an ISO 8601 text).</summary>
    public Task<int> CountWorksAddedSinceAsync(string sinceIso, CancellationToken ct)
    {
        using var conn = db.CreateConnection();
        return Task.FromResult<int>(conn.ExecuteScalar<int>(
            new CommandDefinition(
                $"""
                SELECT COUNT(*)
                FROM (
                    SELECT e.work_id,
                           MIN(mc.claimed_at) AS first_claimed_at
                    FROM editions e
                    INNER JOIN media_assets ma ON ma.edition_id = e.id
                    INNER JOIN metadata_claims mc ON mc.entity_id = ma.id
                    WHERE {VaultSql.NotVaultAsset("ma.id")}
                    GROUP BY e.work_id
                ) added
                WHERE julianday(added.first_claimed_at) >= julianday(@since);
                """,
                new { since = sinceIso },
                cancellationToken: ct)));
    }

    /// <summary>The number of identity jobs in each state, outside Vault libraries.</summary>
    public Task<IReadOnlyList<(string State, int Count)>> CountIdentityJobsByStateAsync(CancellationToken ct)
    {
        using var conn = db.CreateConnection();
        var rows = conn.Query<(string State, int Count)>(new CommandDefinition(
            $"""
            SELECT state AS State, COUNT(*) AS Count
            FROM identity_jobs
            WHERE {VaultSql.NotVaultEntity("entity_id")}
            GROUP BY state
            """,
            cancellationToken: ct));
        return Task.FromResult<IReadOnlyList<(string State, int Count)>>(rows.ToList());
    }
}
