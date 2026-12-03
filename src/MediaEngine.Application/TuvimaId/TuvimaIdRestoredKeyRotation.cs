using System.Security.Cryptography;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.TuvimaId;

/// <summary>What <see cref="TuvimaIdRestoredKeyRotation.RotatePendingAsync"/> did.</summary>
public enum RestoredKeyRotationResult
{
    /// <summary>No restored key was waiting to be replaced.</summary>
    NothingPending = 0,

    /// <summary>Tuvima ID accepted a new key: the key from the backup, and so the old computer's, no longer works.</summary>
    Rotated,

    /// <summary>Tuvima ID could not be reached, or refused for the clock. The restored key stays in place and the rotation is tried again.</summary>
    WillRetry,

    /// <summary>Tuvima ID is not switched on here (its sign-in is "coming soon"). Nothing can use the key meanwhile; it is tried again at the next start.</summary>
    WaitingForTuvimaId,

    /// <summary>The key cannot be rotated: this server is not linked (a restored key nothing uses is removed), Tuvima ID let go of it or refused the new key. Linking again makes a fresh key.</summary>
    GaveUp,
}

/// <summary>
/// After a restore from Tuvima Cloud brought this server's Tuvima ID key back, this replaces it at once (spec tuvima-cloud-backup D5, CB-WP4), so the
/// computer the backup came from can no longer sign in as this server: the restored key is saved, a marker is left in the configuration folder, and the
/// rotation (<see cref="ITuvimaIdLinkService.RotateKeyAsync"/>: a new key, accepted by Tuvima ID under the old one's signature, made current only on its
/// 204) is tried until Tuvima ID answers. The marker survives a restart, so the rotation is never forgotten; the backup leaves it out (its name starts
/// with <c>.restore-</c>).
/// </summary>
public sealed class TuvimaIdRestoredKeyRotation(
    ITuvimaIdServerKeys keys,
    ITuvimaIdLinkService link,
    Func<string?> configDirectory,
    ILogger<TuvimaIdRestoredKeyRotation> logger)
{
    public const string MarkerFileName = ".restore-key-rotation.json";

    /// <summary>
    /// Keeps <paramref name="privateKeyPkcs8"/> as this server's key and leaves the marker. Throws <see cref="CryptographicException"/> for bytes that are
    /// not a P-256 private key, and <see cref="IOException"/> when the key or the marker cannot be written.
    /// </summary>
    public async Task InstallAsync(byte[] privateKeyPkcs8, CancellationToken ct = default)
    {
        using var key = TuvimaIdJose.NewKey();
        key.ImportPkcs8PrivateKey(privateKeyPkcs8, out _);
        if (!TuvimaIdJose.IsP256(key))
        {
            throw new CryptographicException("The restored server key is not a P-256 key.");
        }

        // The marker first: a stop between the two writes then leaves a marker with no new key (harmless: the rotation finds nothing to replace and ends),
        // never a restored key nothing remembers to replace.
        var path = MarkerPath() ?? throw new IOException("There is no configuration folder to keep the rotation marker in.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        await File.WriteAllTextAsync(temporary, "{\"rotate_after_restore\":true}", ct).ConfigureAwait(false);
        File.Move(temporary, path, overwrite: true);
        try
        {
            await keys.SaveAsync(key, ct).ConfigureAwait(false);
        }
        catch
        {
            // The key was not kept, so there is nothing to replace.
            ClearMarker();
            throw;
        }
    }

    public bool IsPending => MarkerPath() is { } path && File.Exists(path);

    /// <summary>Tries the rotation once when a restored key is waiting.</summary>
    public async Task<RestoredKeyRotationResult> RotatePendingAsync(CancellationToken ct = default)
    {
        if (!IsPending)
        {
            return RestoredKeyRotationResult.NothingPending;
        }

        var outcome = await link.RotateKeyAsync(ct).ConfigureAwait(false);
        switch (outcome)
        {
            case TuvimaIdKeyRotationOutcome.Rotated:
                ClearMarker();
                logger.LogInformation("The server's Tuvima ID key from the backup was replaced by a new one; the old key no longer works.");
                return RestoredKeyRotationResult.Rotated;

            case TuvimaIdKeyRotationOutcome.Unreachable:
            case TuvimaIdKeyRotationOutcome.ClockOff:
                logger.LogWarning("The server's restored Tuvima ID key could not be replaced yet ({Outcome}); trying again later.", outcome);
                return RestoredKeyRotationResult.WillRetry;

            case TuvimaIdKeyRotationOutcome.ComingSoon:
                return RestoredKeyRotationResult.WaitingForTuvimaId;

            case TuvimaIdKeyRotationOutcome.NotLinked:
                // Nothing here is linked, so nothing uses the restored key; it goes, so linking later makes a fresh one instead of reusing the old computer's.
                await keys.DeleteAsync(ct).ConfigureAwait(false);
                ClearMarker();
                logger.LogWarning("The restored backup's Tuvima ID key was removed because this server is not linked to Tuvima ID.");
                return RestoredKeyRotationResult.GaveUp;

            case TuvimaIdKeyRotationOutcome.Rejected:
                // Tuvima ID did not take the new key, so the restored key is still the server's key and the old computer's copy of it still works.
                // It goes, as when the server is not linked: the server then reads "needs to be linked again" in Settings (the Tuvima ID card's own state
                // for a linked server without a key), and linking makes a fresh key the old computer never held.
                await keys.DeleteAsync(ct).ConfigureAwait(false);
                ClearMarker();
                logger.LogError("Tuvima ID refused to replace the server's restored key ({Outcome}), so the restored key was removed; link this server to Tuvima ID again from Settings.", outcome);
                return RestoredKeyRotationResult.GaveUp;

            default:
                // Tuvima ID no longer holds this server's link (or the key was already unusable): there is no key here for the old computer to share.
                ClearMarker();
                logger.LogWarning("The server's restored Tuvima ID key was not replaced because the server is no longer linked there ({Outcome}); link this server to Tuvima ID again from Settings.", outcome);
                return RestoredKeyRotationResult.GaveUp;
        }
    }

    private string? MarkerPath() => configDirectory() is { Length: > 0 } directory ? Path.Combine(directory, MarkerFileName) : null;

    private void ClearMarker()
    {
        if (MarkerPath() is { } path && File.Exists(path))
        {
            File.Delete(path);
        }
    }
}
