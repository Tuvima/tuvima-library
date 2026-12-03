namespace MediaEngine.Application.Backups;

/// <summary>
/// The server's Tuvima ID private key as a restored Tuvima Cloud backup brings it back (spec tuvima-cloud-backup D5, CB-WP4). The Engine wires in an
/// adapter over the Tuvima ID server key store and key rotation; the backup area never reaches into the sign-in area itself.
/// </summary>
public interface ICloudRestoredServerKey
{
    /// <summary>
    /// Saves <paramref name="privateKeyPkcs8"/> as this computer's server key and queues its rotation. Called once, at start-up, right after a restore was
    /// imported, so it blocks. Throws <see cref="IOException"/> or <see cref="System.Security.Cryptography.CryptographicException"/> when the key cannot be kept; the
    /// restore itself is unaffected and the server then has to be linked again, as after any restore without keys. The caller zeroes the bytes afterwards.
    /// </summary>
    void InstallRestoredKey(byte[] privateKeyPkcs8);

    /// <summary>
    /// Replaces the restored key with a new one that Tuvima ID accepts, so the old computer's key stops working. Does nothing when no restored key is
    /// waiting. Returns how long to wait before asking again when Tuvima ID could not be reached, or null when there is nothing more to do now.
    /// </summary>
    Task<TimeSpan?> RotatePendingAsync(CancellationToken ct);
}
