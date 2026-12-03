using MediaEngine.Storage.Backup;

namespace MediaEngine.Storage.Contracts;

/// <summary>
/// The kept fixes a restored backup brought in and that are waiting for their file (backup and restore spec D21, D22). A fix is
/// pinned to the exact file by its fingerprint (the SHA-256 in <c>media_assets.content_hash</c>) and names its target by canonical
/// id, never by a catalogue row id. Identification looks a file up here before it guesses (WP8).
/// </summary>
public interface IKeptFixRepository
{
    /// <summary>
    /// Every fix kept for the file with this fingerprint: at most one of each <see cref="KeptFixKind"/>, in kind order. Empty when
    /// there is none, or when <paramref name="fingerprint"/> is not a SHA-256 fingerprint (a changed file matches no fix).
    /// </summary>
    Task<IReadOnlyList<KeptFix>> FindByFingerprintAsync(string fingerprint, CancellationToken ct = default);
}
