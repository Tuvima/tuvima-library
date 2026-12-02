using System.Security.Cryptography;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.TuvimaId;

/// <summary>Whether this computer holds the server's private key and can open it.</summary>
public enum TuvimaIdKeyState
{
    /// <summary>No key has been made, or it was removed.</summary>
    Missing = 0,

    Present,

    /// <summary>A key file exists but this computer cannot open it (for example the install key it was locked with is gone).</summary>
    CannotBeRead,
}

/// <summary>
/// The server's ES256 key pair (contract 3.2). The private key is one entry in the encrypted keys store under the owner
/// <c>tuvima-id</c>, locked with the install's root key like every provider key, so it never sits in the data store and never travels in a normal
/// backup. Because it is an entry of that store, the sealed keys bundle (the "Include keys" backup with its 4-digit PIN) carries it with the
/// other keys, and nothing else does (spec A13). Nothing here logs a key.
/// </summary>
public interface ITuvimaIdServerKeys
{
    Task<TuvimaIdKeyState> GetStateAsync(CancellationToken ct = default);

    /// <summary>The private key, or null when missing or unreadable. The caller disposes it.</summary>
    Task<System.Security.Cryptography.ECDsa?> LoadAsync(CancellationToken ct = default);

    /// <summary>The key, making and saving a new one when none can be read. The caller disposes it.</summary>
    Task<System.Security.Cryptography.ECDsa> GetOrCreateAsync(CancellationToken ct = default);

    /// <summary>Replaces the key with <paramref name="key"/> (key rotation, after Tuvima ID accepted the new public half).</summary>
    Task SaveAsync(System.Security.Cryptography.ECDsa key, CancellationToken ct = default);

    Task DeleteAsync(CancellationToken ct = default);
}

public sealed class TuvimaIdServerKeys(IConfigSecretsStore secrets) : ITuvimaIdServerKeys
{
    /// <summary>The keys-store owner that holds the server key. It is a provider-kind owner, so the sealed keys bundle includes it.</summary>
    public const string OwnerName = "tuvima-id";

    public const string SecretName = "server_private_key";

    private static readonly SecretOwner Owner = SecretOwner.Provider(OwnerName);
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<TuvimaIdKeyState> GetStateAsync(CancellationToken ct = default)
    {
        var (key, state) = await TryReadAsync(ct).ConfigureAwait(false);
        key?.Dispose();
        return state;
    }

    public async Task<ECDsa?> LoadAsync(CancellationToken ct = default) => (await TryReadAsync(ct).ConfigureAwait(false)).Key;

    public async Task<ECDsa> GetOrCreateAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var (existing, _) = await TryReadAsync(ct).ConfigureAwait(false);
            if (existing is not null)
            {
                return existing;
            }

            var created = TuvimaIdJose.NewKey();
            try
            {
                await WriteAsync(created, ct).ConfigureAwait(false);
            }
            catch
            {
                created.Dispose();
                throw;
            }

            return created;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(ECDsa key, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await WriteAsync(key, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await secrets.RemoveAllAsync(Owner, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task WriteAsync(ECDsa key, CancellationToken ct)
    {
        var pkcs8 = key.ExportPkcs8PrivateKey();
        try
        {
            // Replace, not merge: a file this computer cannot open is overwritten by the new key instead of failing.
            await secrets.ReplaceAsync(Owner, new Dictionary<string, string> { [SecretName] = Convert.ToBase64String(pkcs8) }, ct).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pkcs8);
        }
    }

    private async Task<(ECDsa? Key, TuvimaIdKeyState State)> TryReadAsync(CancellationToken ct)
    {
        string? text;
        try
        {
            text = await secrets.GetAsync(Owner, SecretName, ct).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // The key file cannot be opened on this computer: reported as "cannot be read", never as a crash and never with its content.
            return (null, TuvimaIdKeyState.CannotBeRead);
        }

        if (string.IsNullOrEmpty(text))
        {
            return (null, secrets.GetState(Owner) == SecretFileState.CannotBeRead ? TuvimaIdKeyState.CannotBeRead : TuvimaIdKeyState.Missing);
        }

        var key = TuvimaIdJose.NewKey();
        try
        {
            var bytes = Convert.FromBase64String(text);
            try
            {
                key.ImportPkcs8PrivateKey(bytes, out _);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }

            if (!TuvimaIdJose.IsP256(key))
            {
                throw new CryptographicException("The saved server key is not a P-256 key.");
            }

            return (key, TuvimaIdKeyState.Present);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            // A saved value that is not a usable key counts as unreadable; nothing about it is logged.
            key.Dispose();
            return (null, TuvimaIdKeyState.CannotBeRead);
        }
    }
}
