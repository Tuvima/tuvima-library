namespace MediaEngine.Domain.Contracts;

/// <summary>
/// Reads provider configuration entries. Secrets are encrypted at rest and only ever decrypted for outbound provider calls.
/// </summary>
public interface IProviderConfigurationRepository
{
    /// <summary>
    /// Returns the decrypted plaintext value for a specific provider config key.
    /// For internal use only (outbound API calls). MUST NOT be sent to the UI.
    /// Returns <see langword="null"/> if the entry does not exist.
    /// </summary>
    Task<string?> GetDecryptedValueAsync(
        string providerId, string key, CancellationToken ct = default);
}
