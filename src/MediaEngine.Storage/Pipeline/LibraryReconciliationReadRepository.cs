using System.Data;
using Dapper;

namespace MediaEngine.Storage.Pipeline;

/// <summary>
/// Read blueprint for the library reconciliation pass. Takes the caller's connection; what the pass does with a Vault file is decided by
/// <c>LibraryReconciliationService</c>, never here.
/// </summary>
public static class LibraryReconciliationReadRepository
{
    /// <summary>The ids of every file that sits in a Vault library.</summary>
    public static HashSet<Guid> QueryVaultAssetIds(IDbConnection connection)
    {
        return connection.Query<Guid>(
            """
            SELECT ma.id
            FROM media_assets ma
            JOIN vault_libraries vl ON vl.library_id = ma.library_id COLLATE NOCASE;
            """).ToHashSet();
    }
}
