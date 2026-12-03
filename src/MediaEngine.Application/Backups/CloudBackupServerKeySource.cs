namespace MediaEngine.Application.Backups;

/// <summary>
/// The server's Tuvima ID private key, to travel inside the sealed cloud backup and nowhere else (spec tuvima-cloud-backup D5; a local backup carries it
/// only behind "Include keys" and the PIN). The Engine wires in the real source, an adapter over the Tuvima ID server key store that only reads and
/// never makes a key; <see cref="NoServerKeyYet"/> is the answer where there is none.
/// </summary>
public interface ICloudBackupServerKeySource
{
    /// <summary>The server's private key (PKCS#8 bytes), or null when there is none. The caller zeroes it after use.</summary>
    Task<byte[]?> GetPrivateKeyAsync(CancellationToken ct);
}

/// <summary>No server key to carry: the sealed backup then holds the archive alone.</summary>
public sealed class NoServerKeyYet : ICloudBackupServerKeySource
{
    public Task<byte[]?> GetPrivateKeyAsync(CancellationToken ct) => Task.FromResult<byte[]?>(null);
}
