using System.Data;
using Dapper;

namespace MediaEngine.Storage.Security;

/// <summary>Query blueprint for the passkeys stored for sign-in: every method takes the caller's connection.</summary>
public static class AccountPasskeyStoreRepository
{
    /// <summary>Saves a passkey, or updates its name and data (and the time it was last used) when it is already stored.</summary>
    public static void UpsertPasskey(
        IDbConnection connection, byte[] credentialId, Guid accountId, string name, string json, string createdAt,
        string lastUsedAt, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        connection.Execute("""
            INSERT INTO account_passkeys(credential_id,account_id,name,data_json,created_at,last_used_at)
            VALUES(@credentialId,@accountId,@name,@json,@createdAt,NULL)
            ON CONFLICT(credential_id) DO UPDATE SET name=excluded.name,data_json=excluded.data_json,last_used_at=@lastUsedAt;
            """, new { credentialId, accountId, name, json, createdAt, lastUsedAt });
    }

    /// <summary>The stored data of every passkey of an account, oldest first.</summary>
    public static List<string> QueryPasskeyJson(IDbConnection connection, Guid accountId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<string>(
            "SELECT data_json FROM account_passkeys WHERE account_id=@accountId ORDER BY created_at;", new { accountId }).ToList();
    }

    /// <summary>The account a passkey belongs to; null when no account has it.</summary>
    public static Guid? QueryAccountOfPasskey(IDbConnection connection, byte[] credentialId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.QueryFirstOrDefault<Guid?>(
            "SELECT account_id FROM account_passkeys WHERE credential_id=@credentialId LIMIT 1;", new { credentialId });
    }

    /// <summary>The stored data of one passkey of an account; null when the account has no such passkey.</summary>
    public static string? QueryPasskeyJson(IDbConnection connection, Guid accountId, byte[] credentialId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.QueryFirstOrDefault<string>(
            "SELECT data_json FROM account_passkeys WHERE account_id=@accountId AND credential_id=@credentialId LIMIT 1;",
            new { accountId, credentialId });
    }

    /// <summary>Removes one passkey of an account.</summary>
    public static void DeletePasskey(IDbConnection connection, Guid accountId, byte[] credentialId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        connection.Execute(
            "DELETE FROM account_passkeys WHERE account_id=@accountId AND credential_id=@credentialId;",
            new { accountId, credentialId });
    }
}
