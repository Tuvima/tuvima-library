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

    /// <summary>
    /// The one work in the Library that <paramref name="target"/> names, or null when there is none or more than one fits (a fix is never
    /// pinned to a guess). Looked up by Wikidata id first, then the other ids; an episode or track also by its parent's ids and numbers.
    /// </summary>
    Task<Guid?> ResolveWorkAsync(KeptFixTarget target, CancellationToken ct = default);

    /// <summary>The one Series (the shelf Series placement files a work on) with the Wikidata id of <paramref name="series"/>; null when there is none.</summary>
    Task<Guid?> ResolveSeriesAsync(KeptFixTarget series, CancellationToken ct = default);

    /// <summary>
    /// Puts the edition of the file <paramref name="assetId"/> under <paramref name="targetWorkId"/>, as the editor's move does, and leaves a
    /// receipt so the move is kept in the next backup too. False when the edition holds other files (they move together or not at all).
    /// </summary>
    Task<bool> MoveEditionAsync(Guid assetId, Guid targetWorkId, string fingerprint, CancellationToken ct = default);

    /// <summary>
    /// Drops a fix once it has been dealt with (applied, or sent to Needs Review): from then on the catalogue itself holds it, so a later
    /// rescan of the same file never applies it a second time.
    /// </summary>
    Task ConsumeAsync(string fingerprint, KeptFixKind kind, CancellationToken ct = default);

    /// <summary>Adds to the counters of the latest restore (no restore row means nothing to count against, and nothing is written).</summary>
    Task AddRestoreCountsAsync(int applied, int sentToReview, CancellationToken ct = default);

    /// <summary>What the restore summary needs about fixes (WP11).</summary>
    Task<KeptFixCounts> GetCountsAsync(CancellationToken ct = default);
}

/// <summary>How the fixes of the latest restore went (backup and restore spec D26).</summary>
/// <param name="Applied">Fixes put back at identification.</param>
/// <param name="SentToReview">Fixes not applied because their title no longer exists; the file went to Needs Review.</param>
/// <param name="Waiting">Files with a kept fix whose fingerprint no file in the Library has: the file changed (so it was guessed fresh) or has not returned.</param>
public sealed record KeptFixCounts(int Applied, int SentToReview, int Waiting);
