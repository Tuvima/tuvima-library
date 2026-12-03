using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using MediaEngine.Contracts.Backups;

namespace MediaEngine.Application.Backups;

/// <summary>What the sealed destination stored: the name it kept the copy under, what was held, and which older copies it no longer holds.</summary>
public sealed record SealedSendResult(string Name, long SizeBytes, string Sha256, IReadOnlyList<string> Removed);

/// <summary>Tuvima Cloud could not be used. The message is plain words and is shown to the person; nothing else about the backup is affected.</summary>
public sealed class CloudBackupException(string message, Exception? inner = null) : Exception(message, inner);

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

/// <summary>
/// The "Tuvima Cloud" backup logic (spec tuvima-cloud-backup, CB-WP2); the destination the schedule sees is a thin adapter over this. Off until the
/// owner turns it on and sets a passphrase. The archive is the same as any backup plus the server's private key when there is one; it is sealed on this
/// computer with the key made from the passphrase (<see cref="ICloudBackupSealer"/>) and only the sealed bytes leave. Tuvima ID keeps the last few and
/// enforces the size limits; the limits are checked here first so the person reads a plain message. Any Tuvima Cloud trouble is a
/// <see cref="CloudBackupException"/> with a plain message, and nothing else about the backup is affected.
/// </summary>
public sealed class TuvimaCloudBackupService(
    ICloudBackupSealer sealer,
    CloudBackupKeyStore keys,
    ITuvimaCloudBackupStore store,
    ITuvimaPlanFeatures plan,
    ICloudBackupServerKeySource serverKey,
    TuvimaCloudBackupConfigurationProvider configuration,
    TimeProvider clock)
{
    public const string DestinationId = BackupDestinationIds.TuvimaCloud;

    /// <summary>The ending of a sealed cloud backup's name. The older sealed copies of earlier versions used <c>.tvbk</c> and cannot be opened; this one is a different format.</summary>
    public const string Extension = ".tvcloud";

    /// <summary>The place inside the archive where the server's private key is kept (D5), when there is one.</summary>
    public const string ServerKeyEntryName = "cloud/tuvima-id-server-key.pkcs8";

    public const string NeedsPlanMessage = "Tuvima Cloud backup needs a Trove plan.";
    public const string NeedsPassphraseMessage = "Type your Tuvima Cloud passphrase again to keep backing up.";

    public bool IsConfigured => keys.GetState() == CloudBackupKeyState.Ready;

    public TimeSpan Every => TimeSpan.FromDays(configuration.Current.EveryDays);

    public TimeSpan RetryAfter => TimeSpan.FromHours(configuration.Current.RetryAfterHours);

    public async Task<(bool Success, string Message)> TestAsync(CancellationToken ct)
    {
        try
        {
            await RequirePlanAsync(ct).ConfigureAwait(false);
            await store.ListAsync(ct).ConfigureAwait(false);
            return (true, "Tuvima Cloud can be reached.");
        }
        catch (CloudBackupException ex)
        {
            return (false, ex.Message);
        }
        catch (TuvimaCloudException ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<SealedSendResult> SendSealedAsync(Stream plainArchive, CancellationToken ct)
    {
        try
        {
            await RequirePlanAsync(ct).ConfigureAwait(false);
            using var key = await keys.LoadAsync(ct).ConfigureAwait(false) ?? throw new CloudBackupException(NeedsPassphraseMessage);
            var sealedBytes = await SealAsync(plainArchive, key, ct).ConfigureAwait(false);
            var limits = configuration.Current;
            if (sealedBytes.Length > limits.MaxBackupBytes)
            {
                throw new CloudBackupException(
                    $"This backup is {Megabytes(sealedBytes.Length)}, which is more than Tuvima Cloud keeps for one backup ({Megabytes(limits.MaxBackupBytes)}). Nothing was sent.");
            }

            var before = await store.ListAsync(ct).ConfigureAwait(false);
            var name = NewName(before);
            var others = before.Where(item => item.Name != name).OrderByDescending(item => item.CreatedAt).ThenByDescending(item => item.Name, StringComparer.Ordinal).ToList();
            // The oldest is replaced once the account already holds the most it keeps, so its size does not count against the total.
            var replaced = others.Count >= limits.KeepLast ? others.Skip(limits.KeepLast - 1).ToList() : [];
            if (others.Except(replaced).Sum(item => item.SizeBytes) + sealedBytes.Length > limits.MaxAccountBytes)
            {
                throw new CloudBackupException($"Tuvima Cloud has no room for another backup ({Megabytes(limits.MaxAccountBytes)} in total). Nothing was sent.");
            }

            await store.PutAsync(name, clock.GetUtcNow(), sealedBytes, ct).ConfigureAwait(false);
            var sha256 = Convert.ToHexString(SHA256.HashData(sealedBytes));
            await CheckStoredCopyAsync(name, sealedBytes.Length, sha256, ct).ConfigureAwait(false);

            // Tuvima ID replaces the oldest itself; an older service that does not is tidied here, so the account never holds more than it keeps.
            var held = await store.ListAsync(ct).ConfigureAwait(false);
            foreach (var extra in held.OrderByDescending(item => item.CreatedAt).ThenByDescending(item => item.Name, StringComparer.Ordinal).Skip(limits.KeepLast).ToList())
            {
                await store.DeleteAsync(extra.Name, ct).ConfigureAwait(false);
            }

            var after = (await store.ListAsync(ct).ConfigureAwait(false)).Select(item => item.Name).ToHashSet(StringComparer.Ordinal);
            return new SealedSendResult(name, sealedBytes.Length, sha256, [.. before.Select(item => item.Name).Where(old => old != name && !after.Contains(old))]);
        }
        catch (TuvimaCloudException ex)
        {
            throw new CloudBackupException(ex.Message, ex);
        }
    }

    public async Task<IReadOnlyList<TuvimaCloudBackup>> ListAsync(CancellationToken ct)
    {
        try
        {
            return await store.ListAsync(ct).ConfigureAwait(false);
        }
        catch (TuvimaCloudException ex)
        {
            throw new CloudBackupException(ex.Message, ex);
        }
    }

    /// <summary>The sealed bytes, exactly as stored. Opening them needs the passphrase (restore, CB-WP3).</summary>
    public async Task<Stream> FetchAsync(string name, CancellationToken ct)
    {
        try
        {
            return new MemoryStream(await store.GetAsync(name, ct).ConfigureAwait(false), writable: false);
        }
        catch (TuvimaCloudException ex)
        {
            throw new CloudBackupException(ex.Message, ex);
        }
    }

    public async Task DeleteAsync(string name, CancellationToken ct)
    {
        try
        {
            await store.DeleteAsync(name, ct).ConfigureAwait(false);
        }
        catch (TuvimaCloudException ex)
        {
            throw new CloudBackupException(ex.Message, ex);
        }
    }

    public static string Megabytes(long bytes) =>
        (bytes / (1024d * 1024d)).ToString("0.#", CultureInfo.InvariantCulture) + " MB";

    /// <summary>A name from the moment of the backup (one per second at most), so two copies never share a name and overwrite each other.</summary>
    private string NewName(IReadOnlyList<TuvimaCloudBackup> held)
    {
        var stem = $"tuvima-backup-{clock.GetUtcNow():yyyyMMdd-HHmmss}";
        var name = stem + Extension;
        for (var suffix = 2; held.Any(item => item.Name == name); suffix++)
        {
            name = $"{stem}-{suffix}{Extension}";
        }

        return name;
    }

    private async Task RequirePlanAsync(CancellationToken ct)
    {
        if (!await plan.HasFeatureAsync(TuvimaPlanFeatureNames.CloudBackup, ct).ConfigureAwait(false))
        {
            throw new CloudBackupException(NeedsPlanMessage);
        }
    }

    /// <summary>Adds the server key (when there is one) to the archive and seals the whole thing. Nothing readable is kept afterwards.</summary>
    private async Task<byte[]> SealAsync(Stream plainArchive, CloudBackupKey key, CancellationToken ct)
    {
        var serverKeyBytes = await serverKey.GetPrivateKeyAsync(ct).ConfigureAwait(false);
        using var plain = new MemoryStream();
        try
        {
            await plainArchive.CopyToAsync(plain, ct).ConfigureAwait(false);
            if (serverKeyBytes is { Length: > 0 })
            {
                using var archive = new ZipArchive(plain, ZipArchiveMode.Update, leaveOpen: true);
                using var entry = archive.CreateEntry(ServerKeyEntryName, CompressionLevel.NoCompression).Open();
                entry.Write(serverKeyBytes);
            }

            plain.Position = 0;
            try
            {
                return sealer.Seal(plain, key);
            }
            catch (InvalidDataException ex)
            {
                throw new CloudBackupException("This backup is too large to seal. Nothing was sent.", ex);
            }
        }
        finally
        {
            if (serverKeyBytes is not null)
            {
                CryptographicOperations.ZeroMemory(serverKeyBytes);
            }

            if (plain.TryGetBuffer(out var segment) && segment.Array is not null)
            {
                CryptographicOperations.ZeroMemory(segment.Array);
            }
        }
    }

    private async Task CheckStoredCopyAsync(string name, long size, string sha256, CancellationToken ct)
    {
        var held = (await store.ListAsync(ct).ConfigureAwait(false)).FirstOrDefault(item => item.Name == name)
            ?? throw new CloudBackupException("The copy was sent but Tuvima Cloud does not list it.");
        if (held.SizeBytes != size)
        {
            throw new CloudBackupException("The copy arrived at a different size than it was sent.");
        }

        var stored = await store.GetAsync(name, ct).ConfigureAwait(false);
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(stored)), sha256, StringComparison.Ordinal))
        {
            throw new CloudBackupException("The copy arrived damaged. It does not match what was sent.");
        }
    }
}
