using MediaEngine.Domain.Contracts;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.Backups;

/// <summary>Whether this computer holds the key made from the owner's passphrase and can open it.</summary>
public enum CloudBackupKeyState
{
    /// <summary>No passphrase has been set (or it was removed).</summary>
    NotSet = 0,

    Ready,

    /// <summary>A key is saved but this computer cannot open it (the install key it was locked with is gone). The owner types the passphrase again.</summary>
    CannotBeRead,
}

/// <summary>
/// Keeps the key made from the owner's passphrase (CB-WP2 decision). The weekly automatic backup has to seal without the owner present, so the Library
/// keeps the derived key, never the passphrase: the passphrase is used once to make it and is not stored anywhere. The key is one entry in the encrypted
/// keys store under its own owner, locked with this install's root key like every provider key, so it sits in neither the data store nor the config as
/// readable text, survives a data store wipe, and does not travel to another computer (a restored Library must be given the passphrase again). It is also
/// left out of the sealed "Include keys" bundle, because that bundle is locked by a 4-digit PIN and would make the key far weaker than the passphrase.
/// </summary>
public sealed class CloudBackupKeyService(IConfigSecretsStore secrets, ILogger<CloudBackupKeyService>? logger = null)
{
    /// <summary>The keys-store owner that holds the key. <see cref="SealedKeysBundle"/> leaves it out.</summary>
    public const string OwnerName = "tuvima-cloud-backup";

    public const string SecretName = "data_key";

    private static readonly SecretOwner Owner = SecretOwner.Provider(OwnerName);

    public CloudBackupKeyState GetState() => secrets.GetState(Owner) switch
    {
        SecretFileState.None => CloudBackupKeyState.NotSet,
        SecretFileState.Readable => CloudBackupKeyState.Ready,
        _ => CloudBackupKeyState.CannotBeRead,
    };

    /// <summary>The key, or null when none is set or this computer cannot open it. The caller disposes it.</summary>
    public async Task<CloudBackupKey?> LoadAsync(CancellationToken ct)
    {
        try
        {
            return CloudBackupKey.TryImport(await secrets.GetAsync(Owner, SecretName, ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            // A key file this computer cannot open (SecretsUnreadableException is an IOException) reads as "not available here": the owner types the passphrase again.
            logger?.LogWarning(ex, "The cloud backup key cannot be opened on this computer; the passphrase has to be typed again");
            return null;
        }
    }

    public async Task SaveAsync(CloudBackupKey key, CancellationToken ct) =>
        await secrets.ReplaceAsync(Owner, new Dictionary<string, string> { [SecretName] = key.Export() }, ct).ConfigureAwait(false);

    public Task RemoveAsync(CancellationToken ct) => secrets.RemoveAllAsync(Owner, ct);
}
