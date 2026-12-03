using System.Buffers.Binary;
using System.Security.Cryptography;

namespace MediaEngine.Api.Services.Backups;

/// <summary>
/// The key a passphrase makes (CB-WP2): the salt and iteration count that go in the sealed header, and the two keys derived from the passphrase
/// (see <see cref="CloudBackupSealer"/>). It lets the Library seal the weekly backup without keeping the passphrase. It is locked in the keys store on
/// this computer and never leaves it. Anyone holding it can open this chain of backups, so it is treated like the passphrase itself, and
/// disposing it zeroes the keys.
/// </summary>
internal sealed class CloudBackupKey : IDisposable
{
    private const int SaltLength = 32;
    private const int KeyLength = 32;
    private const int ExportedLength = SaltLength + 4 + KeyLength + KeyLength;

    private bool _disposed;

    internal CloudBackupKey(byte[] salt, int iterations, byte[] encryptionKey, byte[] checkKey)
    {
        Salt = salt;
        Iterations = iterations;
        EncryptionKey = encryptionKey;
        CheckKey = checkKey;
    }

    internal byte[] Salt { get; }

    internal int Iterations { get; }

    internal byte[] EncryptionKey { get; }

    internal byte[] CheckKey { get; }

    /// <summary>The key as text for the keys store. Never log it.</summary>
    public string Export()
    {
        var bytes = new byte[ExportedLength];
        try
        {
            Salt.CopyTo(bytes, 0);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(SaltLength, 4), (uint)Iterations);
            EncryptionKey.CopyTo(bytes, SaltLength + 4);
            CheckKey.CopyTo(bytes, SaltLength + 4 + KeyLength);
            return Convert.ToBase64String(bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    /// <summary>Reads a key written by <see cref="Export"/>, or null when the text is not one this version made.</summary>
    public static CloudBackupKey? TryImport(string? exported)
    {
        if (string.IsNullOrWhiteSpace(exported))
        {
            return null;
        }

        var bytes = new byte[ExportedLength];
        try
        {
            if (!Convert.TryFromBase64String(exported, bytes, out var written) || written != ExportedLength)
            {
                return null;
            }

            var iterations = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(SaltLength, 4));
            if (iterations < CloudBackupSealer.MinIterations || iterations > CloudBackupSealer.MaxIterations)
            {
                return null;
            }

            return new CloudBackupKey(
                bytes.AsSpan(0, SaltLength).ToArray(),
                (int)iterations,
                bytes.AsSpan(SaltLength + 4, KeyLength).ToArray(),
                bytes.AsSpan(SaltLength + 4 + KeyLength, KeyLength).ToArray());
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CryptographicOperations.ZeroMemory(EncryptionKey);
        CryptographicOperations.ZeroMemory(CheckKey);
    }
}
