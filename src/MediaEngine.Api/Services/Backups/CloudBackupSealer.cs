using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace MediaEngine.Api.Services.Backups;

// DESIGN (Tuvima Cloud backup, CB-WP1; needs independent security review)
//
// Purpose: a backup archive is sealed on the owner's computer, with a key made from a passphrase, before it is sent to
// Tuvima Cloud. Tuvima stores unreadable bytes and cannot open them. This is the one named exception to backup D15
// (no passphrase anywhere); local backups and every other destination stay plain. The passphrase is never stored.
// CB-WP2 addition: DeriveKey makes the key material once (fresh salt, one slow derivation) so the weekly run can seal
// without the passphrase; Seal(plain, key) writes the same envelope with the key's salt and a fresh nonce each time, so
// Open with the passphrase works unchanged. The format is not changed. The key (CloudBackupKey) is as sensitive as the
// passphrase and is only kept in the locked keys store on this computer.
//
// Primitives (all built into .NET, no new library):
//   - Passphrase: Unicode-normalised (NFKC), UTF-8 encoded, never logged.
//   - Key stretching: PBKDF2-HMAC-SHA256, 1,000,000 iterations (OWASP guidance is 600,000 or more for SHA-256), fresh
//     random 32-byte salt per seal. Argon2 is not used: no AGPL-compatible, license-checked Argon2 library is in
//     Directory.Packages.props, and a new library needs a license check first (dependencies rule).
//   - One 32-byte PBKDF2 output (the master key) is split with HKDF-Expand-SHA256 into two independent keys: the
//     encryption key (AES-256-GCM) and a key-check key. PBKDF2 is asked for exactly one SHA-256 block so a guesser
//     cannot do less work than the owner.
//   - Encryption: AES-256-GCM, fresh random 96-bit nonce per seal, 128-bit tag. The whole 96-byte header is the
//     associated data, so changing any header byte makes the tag fail.
//   - Key check: HMAC-SHA256(check key, header[0..64]) stored in the header. It lets Open tell "wrong passphrase" apart
//     from "the file is damaged" without a second slow derivation. It reveals nothing a guesser could not already learn
//     from the GCM tag (it verifies a guess at the same cost), and it is compared in constant time.
//
// File layout (all integers big-endian):
//    0  8  magic "TUVSEAL1"
//    8  2  format version (1)
//   10  1  KDF id (1 = PBKDF2-SHA256)
//   11  1  reserved, must be 0
//   12  4  KDF iterations (accepted range 600,000 to 10,000,000, so a hostile file cannot make Open run for ever)
//   16 32  salt
//   48 12  nonce
//   60  4  plaintext length in bytes
//   64 32  key check (HMAC over bytes 0..64)
//   96  n  ciphertext (n = plaintext length)
//   96+n 16 GCM tag
// The total length must equal 96 + n + 16 exactly: truncated and padded files are refused.
//
// Outcomes: Open never throws for bad input. A wrong passphrase gives WrongPassphrase and nothing else (no plaintext, no
// partial data). If the header was altered, the key check also fails, so that reads as WrongPassphrase (a damaged header
// cannot be told from a wrong passphrase, and either way nothing opens). A correct passphrase with altered ciphertext or
// tag gives Damaged. Unknown magic, lengths, KDF id or reserved byte give Damaged; another format version gives
// UnsupportedVersion. Sizes are bounded before anything is allocated (MaxPlainBytes).
//
// Key hygiene: passphrase bytes, master key, derived keys and the transient plaintext copy made by Seal are zeroed after
// use (CryptographicOperations.ZeroMemory). Strings cannot be zeroed in .NET; the caller should not keep the passphrase.
//
// Not covered here: a weak passphrase can be guessed offline if the stored blob leaks (the strength hint,
// CloudBackupPassphraseStrength, exists for that), and the caller (CB-WP2) enforces Tuvima ID's size caps and rate limits.

/// <summary>Seals a backup archive with a passphrase for Tuvima Cloud, and opens it again.</summary>
internal interface ICloudBackupSealer
{
    /// <summary>Seals everything in <paramref name="plain"/>. Throws <see cref="ArgumentException"/> for a missing or too-short passphrase and <see cref="InvalidDataException"/> if the data is larger than <see cref="CloudBackupSealer.MaxPlainBytes"/>.</summary>
    byte[] Seal(Stream plain, string passphrase);

    /// <summary>
    /// Makes the key for a passphrase once (fresh salt, the slow derivation), so later backups can be sealed without the passphrase.
    /// Throws <see cref="ArgumentException"/> for a missing or too-short passphrase. The caller disposes the key.
    /// </summary>
    CloudBackupKey DeriveKey(string passphrase);

    /// <summary>
    /// Seals with a key made earlier by <see cref="DeriveKey"/>. The result is the same format as <see cref="Seal(Stream, string)"/> and opens with the
    /// passphrase the key was made from (the key's salt is the one in the header). Every call uses a fresh random nonce.
    /// </summary>
    byte[] Seal(Stream plain, CloudBackupKey key);

    /// <summary>Opens a sealed backup. Bad input and a wrong passphrase come back as a status, never as an exception.</summary>
    CloudBackupOpenResult Open(Stream sealedBackup, string passphrase);
}

internal enum CloudBackupOpenStatus
{
    Opened,
    /// <summary>The passphrase did not open it (or the header was changed, which cannot be told apart).</summary>
    WrongPassphrase,
    /// <summary>Not a sealed backup, truncated, padded, or the contents were changed.</summary>
    Damaged,
    /// <summary>A sealed backup, but of a format version this Library does not know.</summary>
    UnsupportedVersion,
    /// <summary>Larger than the size this Library will read.</summary>
    TooLarge,
}

/// <summary>What opening did. <see cref="Plain"/> is set only when <see cref="Status"/> is <see cref="CloudBackupOpenStatus.Opened"/>.</summary>
internal sealed record CloudBackupOpenResult(CloudBackupOpenStatus Status, byte[]? Plain)
{
    public bool IsOpened => Status == CloudBackupOpenStatus.Opened;

    public static CloudBackupOpenResult Fail(CloudBackupOpenStatus status) => new(status, null);
}

internal sealed class CloudBackupSealer : ICloudBackupSealer
{
    /// <summary>The largest backup this will seal or open. Tuvima ID's own cap (proposed 10 MB) is stricter and enforced by the caller.</summary>
    public const int MaxPlainBytes = 64 * 1024 * 1024;

    public const int MinPassphraseLength = 8;
    public const int CurrentVersion = 1;
    public const int SealIterations = 1_000_000;
    public const int MinIterations = 600_000;
    public const int MaxIterations = 10_000_000;

    private const int MagicLength = 8;
    private const int SaltLength = 32;
    private const int NonceLength = 12;
    private const int TagLength = 16;
    private const int KeyLength = 32;
    private const int AuthenticatedHeaderLength = 64;
    private const int HeaderLength = AuthenticatedHeaderLength + 32;
    private const byte KdfPbkdf2Sha256 = 1;
    private static readonly byte[] Magic = "TUVSEAL1"u8.ToArray();
    private static readonly byte[] EncryptionInfo = "tuvima.cloud-backup.v1 encryption"u8.ToArray();
    private static readonly byte[] CheckInfo = "tuvima.cloud-backup.v1 key-check"u8.ToArray();

    public byte[] Seal(Stream plain, string passphrase)
    {
        ArgumentNullException.ThrowIfNull(plain);
        using var key = DeriveKey(passphrase);
        return Seal(plain, key);
    }

    public CloudBackupKey DeriveKey(string passphrase)
    {
        if (!CloudBackupPassphraseStrength.MeetsMinimum(passphrase))
        {
            throw new ArgumentException($"The passphrase must be at least {MinPassphraseLength} characters.", nameof(passphrase));
        }

        var salt = RandomNumberGenerator.GetBytes(SaltLength);
        DeriveKeys(passphrase, salt, SealIterations, out var encryptionKey, out var checkKey);
        return new CloudBackupKey(salt, SealIterations, encryptionKey, checkKey);
    }

    public byte[] Seal(Stream plain, CloudBackupKey key)
    {
        ArgumentNullException.ThrowIfNull(plain);
        ArgumentNullException.ThrowIfNull(key);

        var data = ReadBounded(plain);
        var nonce = RandomNumberGenerator.GetBytes(NonceLength);
        try
        {
            var sealedBytes = new byte[HeaderLength + data.Length + TagLength];
            WriteHeader(sealedBytes, key.Iterations, key.Salt, nonce, data.Length);
            HMACSHA256.HashData(key.CheckKey, sealedBytes.AsSpan(0, AuthenticatedHeaderLength), sealedBytes.AsSpan(AuthenticatedHeaderLength, 32));

            using var aes = new AesGcm(key.EncryptionKey, TagLength);
            aes.Encrypt(
                nonce,
                data,
                sealedBytes.AsSpan(HeaderLength, data.Length),
                sealedBytes.AsSpan(HeaderLength + data.Length, TagLength),
                sealedBytes.AsSpan(0, HeaderLength));
            return sealedBytes;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    public CloudBackupOpenResult Open(Stream sealedBackup, string passphrase)
    {
        ArgumentNullException.ThrowIfNull(sealedBackup);

        var header = new byte[HeaderLength];
        if (!TryReadExactly(sealedBackup, header))
        {
            return CloudBackupOpenResult.Fail(CloudBackupOpenStatus.Damaged);
        }

        if (!header.AsSpan(0, MagicLength).SequenceEqual(Magic))
        {
            return CloudBackupOpenResult.Fail(CloudBackupOpenStatus.Damaged);
        }

        var version = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(8, 2));
        if (version != CurrentVersion)
        {
            return CloudBackupOpenResult.Fail(CloudBackupOpenStatus.UnsupportedVersion);
        }

        var iterations = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(12, 4));
        if (header[10] != KdfPbkdf2Sha256 || header[11] != 0 || iterations < MinIterations || iterations > MaxIterations)
        {
            return CloudBackupOpenResult.Fail(CloudBackupOpenStatus.Damaged);
        }

        var plainLength = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(60, 4));
        if (plainLength > MaxPlainBytes)
        {
            return CloudBackupOpenResult.Fail(CloudBackupOpenStatus.TooLarge);
        }

        // The length comes from the (still unverified) header, but it is bounded above, so this allocation is bounded too.
        if (sealedBackup.CanSeek && sealedBackup.Length - sealedBackup.Position != (long)plainLength + TagLength)
        {
            return CloudBackupOpenResult.Fail(CloudBackupOpenStatus.Damaged);
        }

        var body = new byte[(int)plainLength + TagLength];
        if (!TryReadExactly(sealedBackup, body) || sealedBackup.ReadByte() != -1)
        {
            return CloudBackupOpenResult.Fail(CloudBackupOpenStatus.Damaged);
        }

        if (string.IsNullOrEmpty(passphrase))
        {
            return CloudBackupOpenResult.Fail(CloudBackupOpenStatus.WrongPassphrase);
        }

        byte[]? encryptionKey = null;
        byte[]? checkKey = null;
        try
        {
            DeriveKeys(passphrase, header.AsSpan(16, SaltLength), (int)iterations, out encryptionKey, out checkKey);

            var expectedCheck = HMACSHA256.HashData(checkKey, header.AsSpan(0, AuthenticatedHeaderLength));
            if (!CryptographicOperations.FixedTimeEquals(expectedCheck, header.AsSpan(AuthenticatedHeaderLength, 32)))
            {
                return CloudBackupOpenResult.Fail(CloudBackupOpenStatus.WrongPassphrase);
            }

            var plain = new byte[plainLength];
            try
            {
                using var aes = new AesGcm(encryptionKey, TagLength);
                aes.Decrypt(
                    header.AsSpan(48, NonceLength),
                    body.AsSpan(0, (int)plainLength),
                    body.AsSpan((int)plainLength, TagLength),
                    plain,
                    header);
                return new CloudBackupOpenResult(CloudBackupOpenStatus.Opened, plain);
            }
            catch (CryptographicException)
            {
                // The passphrase was right (the key check passed) but the ciphertext or tag does not authenticate.
                CryptographicOperations.ZeroMemory(plain);
                return CloudBackupOpenResult.Fail(CloudBackupOpenStatus.Damaged);
            }
        }
        finally
        {
            Zero(encryptionKey);
            Zero(checkKey);
        }
    }

    private static void WriteHeader(byte[] target, int iterations, byte[] salt, byte[] nonce, int plainLength)
    {
        Magic.CopyTo(target, 0);
        BinaryPrimitives.WriteUInt16BigEndian(target.AsSpan(8, 2), CurrentVersion);
        target[10] = KdfPbkdf2Sha256;
        target[11] = 0;
        BinaryPrimitives.WriteUInt32BigEndian(target.AsSpan(12, 4), (uint)iterations);
        salt.CopyTo(target, 16);
        nonce.CopyTo(target, 48);
        BinaryPrimitives.WriteUInt32BigEndian(target.AsSpan(60, 4), (uint)plainLength);
    }

    private static string NormalizePassphrase(string passphrase)
    {
        try
        {
            return passphrase.Normalize(NormalizationForm.FormKC);
        }
        catch (ArgumentException)
        {
            // A lone surrogate cannot be normalised; use the text as typed so Open still fails cleanly instead of throwing.
            return passphrase;
        }
    }

    private static void DeriveKeys(string passphrase, ReadOnlySpan<byte> salt, int iterations, out byte[] encryptionKey, out byte[] checkKey)
    {
        var passphraseBytes = Encoding.UTF8.GetBytes(NormalizePassphrase(passphrase));
        var master = new byte[KeyLength];
        try
        {
            Rfc2898DeriveBytes.Pbkdf2(passphraseBytes, salt, master, iterations, HashAlgorithmName.SHA256);
            encryptionKey = HKDF.Expand(HashAlgorithmName.SHA256, master, KeyLength, EncryptionInfo);
            checkKey = HKDF.Expand(HashAlgorithmName.SHA256, master, KeyLength, CheckInfo);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passphraseBytes);
            CryptographicOperations.ZeroMemory(master);
        }
    }

    private static byte[] ReadBounded(Stream plain)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        try
        {
            int read;
            while ((read = plain.Read(chunk, 0, chunk.Length)) > 0)
            {
                if (buffer.Length + read > MaxPlainBytes)
                {
                    throw new InvalidDataException("The backup is larger than a sealed backup can be.");
                }

                buffer.Write(chunk, 0, read);
            }

            return buffer.ToArray();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(chunk);
            if (buffer.TryGetBuffer(out var segment) && segment.Array is not null)
            {
                CryptographicOperations.ZeroMemory(segment.Array);
            }
        }
    }

    private static bool TryReadExactly(Stream stream, byte[] target)
    {
        var offset = 0;
        while (offset < target.Length)
        {
            var read = stream.Read(target, offset, target.Length - offset);
            if (read <= 0)
            {
                return false;
            }

            offset += read;
        }

        return true;
    }

    private static void Zero(byte[]? key)
    {
        if (key is not null)
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }
}
