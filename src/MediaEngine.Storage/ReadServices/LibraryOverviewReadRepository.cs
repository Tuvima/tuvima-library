using System.Data;
using Dapper;

namespace MediaEngine.Storage.ReadServices;

/// <summary>The counts behind the Library overview: Works first seen since a moment, and identity jobs per state. A Vault library never counts.</summary>
public static class LibraryOverviewReadRepository
{
    /// <summary>How many Works were first claimed on or after <paramref name="sinceIso"/> (an ISO 8601 text).</summary>
    public static int CountWorksAddedSince(IDbConnection conn, string sinceIso, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return conn.ExecuteScalar<int>(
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
                cancellationToken: ct));
    }

    /// <summary>The number of identity jobs in each state, outside Vault libraries.</summary>
    public static IReadOnlyList<(string State, int Count)> CountIdentityJobsByState(IDbConnection conn, CancellationToken ct)
    {
        var rows = conn.Query<(string State, int Count)>(new CommandDefinition(
            $"""
            SELECT state AS State, COUNT(*) AS Count
            FROM identity_jobs
            WHERE {VaultSql.NotVaultEntity("entity_id")}
            GROUP BY state
            """,
            cancellationToken: ct));
        return rows.ToList();
    }
}
