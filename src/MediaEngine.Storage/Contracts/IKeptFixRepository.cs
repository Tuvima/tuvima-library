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

    /// <summary>
    /// The one Series (the shelf Series placement files a work on) the target names, or null when there is none or more than one fits. Found by
    /// the Wikidata id, then the other ids; only Series of the same media family as <paramref name="workMediaType"/> count, so a book and an
    /// audiobook Series that share an id are not ambiguous.
    /// </summary>
    Task<Guid?> ResolveSeriesAsync(KeptFixTarget series, string? workMediaType, CancellationToken ct = default);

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

    /// <summary>
    /// Drops a show or album fix (<see cref="KeptFixKind.ParentMatch"/>) once it has been applied: it is kept once for each file it is pinned to, and
    /// every copy goes, so the next file of the show or album finds it done (spec D27). <see cref="ConsumeAsync"/> drops only this file's copy,
    /// which is what a fix given up on needs (each of its files is sent to Needs Review in turn).
    /// </summary>
    Task ConsumeParentFixAsync(string fingerprint, CancellationToken ct = default);

    /// <summary>
    /// Marks a fix as deferred: what it names is not in the Library yet, so it is tried again when the file's hydration has settled instead of
    /// being given up on. A fix already deferred keeps its first date.
    /// </summary>
    Task MarkDeferredAsync(string fingerprint, KeptFixKind kind, CancellationToken ct = default);

    /// <summary>Every deferred fix whose file is now in the Library, oldest first, to be tried again.</summary>
    Task<IReadOnlyList<DeferredKeptFix>> ListDeferredAsync(CancellationToken ct = default);

    /// <summary>
    /// Records that a deferred fix was tried now (so the retry visits the fix tried longest ago first and none is starved). When
    /// <paramref name="settled"/> is true the try was made after all identity work had finished, and counts towards giving up. Returns how many
    /// such tries have been made.
    /// </summary>
    Task<int> NoteTryAsync(string fingerprint, KeptFixKind kind, bool settled, CancellationToken ct = default);

    /// <summary>
    /// True when this file's identity work has finished: it has an identity job and none is still waiting or running. A file with no job yet is
    /// not settled (its job is about to be created), unless the fix was put off at <paramref name="deferredAt"/> long ago and no job ever came.
    /// </summary>
    Task<bool> IsFileIdentitySettledAsync(Guid assetId, DateTimeOffset deferredAt, CancellationToken ct = default);

    /// <summary>
    /// True when no identity job is waiting or running anywhere in the Library. What a fix names (a Series, a show, a title) can be built by
    /// the hydration of any file, so a fix is given up on only when all of them have finished.
    /// </summary>
    Task<bool> IsLibraryIdentitySettledAsync(CancellationToken ct = default);

    /// <summary>
    /// What a work holds now about its Wikidata match: the id, whether a person locked it, and the ids a person rejected. A restored fix is merged
    /// with this (rejected ids are added to, never replaced) and is not written at all when the work already holds exactly what it says (spec D31).
    /// Null when the work is gone.
    /// </summary>
    Task<KeptFixMatchState?> GetMatchStateAsync(Guid workId, CancellationToken ct = default);

    /// <summary>
    /// The original files under a show or album (an episode of a season, a track) that have been through identification before: they have at least
    /// one identity job. A show or album fix that changes the show's match is followed by one ordinary job for each of them (spec D32).
    /// </summary>
    Task<IReadOnlyList<KeptFixIdentifiedFile>> ListIdentifiedFilesUnderAsync(Guid parentWorkId, CancellationToken ct = default);

    /// <summary>Adds to the counters of the latest restore (no restore row means nothing to count against, and nothing is written).</summary>
    Task AddRestoreCountsAsync(int applied, int sentToReview, CancellationToken ct = default);

    /// <summary>What the restore summary needs about fixes (WP11).</summary>
    Task<KeptFixCounts> GetCountsAsync(CancellationToken ct = default);
}

/// <summary>A work's match as it stands (see <see cref="IKeptFixRepository.GetMatchStateAsync"/>).</summary>
/// <param name="Qid">The Wikidata id, or null when it has none.</param>
/// <param name="Locked">True when a person locked the match.</param>
/// <param name="RejectedQids">The Wikidata ids a person said are not this title, in the order they were rejected.</param>
public sealed record KeptFixMatchState(string? Qid, bool Locked, IReadOnlyList<string> RejectedQids);

/// <summary>A file that has been identified before, with the media type its identity job carries.</summary>
public sealed record KeptFixIdentifiedFile(Guid AssetId, string MediaType);

/// <summary>A fix waiting for its target to appear in the Library, with the file it belongs to.</summary>
/// <param name="Fix">The fix.</param>
/// <param name="AssetId">The file in the Library whose fingerprint the fix is pinned to.</param>
/// <param name="DeferredAt">When the fix was first put off.</param>
/// <param name="SettledTries">How many tries were made after the file's identity work settled.</param>
public sealed record DeferredKeptFix(KeptFix Fix, Guid AssetId, DateTimeOffset DeferredAt, int SettledTries);

/// <summary>How the fixes of the latest restore went (backup and restore spec D26).</summary>
/// <param name="Applied">Fixes put back at identification.</param>
/// <param name="SentToReview">Fixes not applied because their title no longer exists; the file went to Needs Review.</param>
/// <param name="Waiting">Files with a kept fix whose fingerprint no file in the Library has: the file changed (so it was guessed fresh) or has not returned.</param>
/// <param name="BeingApplied">Fixes whose file is already in the Library and that the Engine is still putting back in the background (spec D30, D32).</param>
/// <param name="KeptCurrent">Fixes left unapplied at the restore because the file already held a different locked choice of its own (spec D31).</param>
public sealed record KeptFixCounts(int Applied, int SentToReview, int Waiting, int BeingApplied = 0, int KeptCurrent = 0);
