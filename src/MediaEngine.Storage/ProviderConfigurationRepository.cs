using Dapper;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage;

/// <summary>
/// SQLite implementation of <see cref="IProviderConfigurationRepository"/>.
///
/// Secret handling rules (enforced here, not in the caller):
/// • On read   : <see cref="GetDecryptedValueAsync"/> decrypts secret entries and returns the plaintext.
///               It never logs the value.
/// </summary>
public sealed class ProviderConfigurationRepository : IProviderConfigurationRepository
{
    private readonly IDatabaseConnection _db;
    private readonly ISecretStore _secrets;

    public ProviderConfigurationRepository(IDatabaseConnection db, ISecretStore secrets)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(secrets);
        _db = db;
        _secrets = secrets;
    }

    /// <inheritdoc/>
    public Task<string?> GetDecryptedValueAsync(
        string providerId, string key, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        using var conn = _db.CreateConnection();
        var row = conn.QueryFirstOrDefault<(string Value, int IsSecret)>("""
            SELECT value     AS Value,
                   is_secret AS IsSecret
            FROM   provider_config
            WHERE  provider_id = @providerId
              AND  key         = @key
            LIMIT  1;
            """, new { providerId, key });

        if (row == default)
        {
            return Task.FromResult<string?>(null);
        }

        // Decrypt if secret; return raw value otherwise.
        // SECURITY: result is never logged — callers must observe the same rule.
        var plaintext = row.IsSecret == 1
            ? _secrets.Decrypt(row.Value)
            : row.Value;

        return Task.FromResult<string?>(plaintext);
    }
}
