using System.Globalization;
using Dapper;
using MediaEngine.Storage.Contracts;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage.Backup;

/// <summary>
/// Stores the kept fixes a restore brought in (<c>kept_fixes</c>) and finds them by file fingerprint. The restore writes them in the
/// same transaction as everything else it puts back (<see cref="Store"/>).
/// </summary>
public sealed class KeptFixRepository(IDatabaseConnection db) : IKeptFixRepository
{
    /// <inheritdoc/>
    public Task<IReadOnlyList<KeptFix>> FindByFingerprintAsync(string fingerprint, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);
        ct.ThrowIfCancellationRequested();

        var key = fingerprint.Trim().ToLowerInvariant();
        if (!KeptFixJson.IsFingerprint(key))
        {
            return Task.FromResult<IReadOnlyList<KeptFix>>([]);
        }

        using var connection = db.CreateConnection();
        var rows = connection.Query<string>(new CommandDefinition(
            "SELECT fix_json FROM kept_fixes WHERE fingerprint = @key;",
            new { key },
            cancellationToken: ct));
        IReadOnlyList<KeptFix> fixes = [.. rows.Select(KeptFixJson.FromJson).OrderBy(fix => fix.Kind)];
        return Task.FromResult(fixes);
    }

    /// <summary>
    /// Puts <paramref name="fixes"/> into <c>kept_fixes</c> inside the caller's write transaction. A fix for a file and kind that is
    /// already kept replaces it: the backup being restored is what the person wants back. Returns how many were written.
    /// </summary>
    internal static int Store(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<KeptFix> fixes, DateTimeOffset now)
    {
        var keptAt = now.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
        foreach (var fix in fixes)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText =
                "INSERT OR REPLACE INTO kept_fixes (fingerprint, kind, fix_json, kept_at) VALUES ($fingerprint, $kind, $json, $keptAt)";
            command.Parameters.AddWithValue("$fingerprint", fix.Fingerprint);
            command.Parameters.AddWithValue("$kind", KeptFixJson.KindName(fix.Kind));
            command.Parameters.AddWithValue("$json", KeptFixJson.ToJson(fix));
            command.Parameters.AddWithValue("$keptAt", keptAt);
            command.ExecuteNonQuery();
        }

        return fixes.Count;
    }
}
