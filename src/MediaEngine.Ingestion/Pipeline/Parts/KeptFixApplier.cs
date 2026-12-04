using System.Text.Json;
using MediaEngine.Domain;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Storage.Backup;
using MediaEngine.Storage.Contracts;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>What the kept fixes decided for one file.</summary>
/// <param name="Applied">Fixes put back.</param>
/// <param name="Deferred">Fixes put off: what they name is not in the Library yet (or they must wait for the file's move), and they are tried again later.</param>
/// <param name="SentToReview">Fixes that could not be put back; the file went to Needs Review instead.</param>
public sealed record KeptFixOutcome(int Applied, int Deferred, int SentToReview)
{
    /// <summary>A file with no kept fix: identified exactly as before.</summary>
    public static KeptFixOutcome None { get; } = new(0, 0, 0);
}

/// <summary>
/// Puts back the structural fixes a restored backup brought in (backup and restore spec D22, D23), at the one moment that comes before any
/// guess: when a new file's identity job is created, before the retail match and the Wikidata bridge run. The file's fingerprint
/// (<c>media_assets.content_hash</c>) finds its fixes; a changed file has a different fingerprint, finds none, and is guessed fresh like any other.
///
/// A fix is applied through the same stored state the editor writes, so the pipeline already honours it: a locked match is a person's link (the
/// bridge keeps it and looks nothing up), rejected ids are never aligned to again, a locked placement is never moved by the Library, and coverage
/// is stored as set by hand.
///
/// Decisions (coordinator, PR 1585 reviews):
/// 1. A Series, episode or title a fix names that is not in the Library yet is NOT gone. On a restore into an empty Library those works are
///    built by Wikidata hydration, after identification, and by the hydration of ANY file (a show's episodes come from the first file of that
///    show). Such a fix is deferred (left in <c>kept_fixes</c>, marked) and <see cref="RetryDeferredAsync"/> tries it again. It is given up on
///    (Needs Review) only when no identity job is waiting or running anywhere in the Library and a few tries since then still found the target
///    absent. A match is applied at once, because it names nothing that has to exist first.
/// 2. A fix that cannot be put back is reported with its own Needs Review reason (<see cref="ReviewTrigger.KeptFixTargetGone"/>), which no
///    automatic clean-up closes.
/// 3. The Needs Review item is saved first and the fix is consumed only after that: a failure leaves the fix to be tried again, never lost.
/// 4. The retail stage is never skipped. A locked match only fixes the Wikidata link; the retail match still supplies cover art and display text,
///    which Quick Hydration reads from the retail provider's claims, so skipping it would leave the title without them.
/// 5. A moved edition is applied only after the file's own identity work has settled (moving an edition under a running pipeline would race its
///    workers), so it is always deferred at identification. The file's match and Series placement were made for the title it was moved to, so
///    they wait for the move and are applied after it; if the move is given up on, so are they.
/// 6. A fix that errors or cannot be read back is put off like an absent target (so it is retried, counted, given up on by the same rule, and
///    kept in the next backup): a failure never silently drops a fix.
/// 7. A show or album fix (D27, D29) is pinned to a few of the files under the show or album. Whichever of them is identified first applies it to the
///    show or album its file belongs to, before the guess, and drops every copy of the fix, so a second episode arriving at the same moment finds it
///    done (the work is serialised by one gate and the fix is looked up again inside it). If the file has no show or album above it, there is nothing
///    to put the lock on: that is treated like an absent target (put off, tried again after hydration, then Needs Review with one plain line).
/// 8. A fix applied from the retry service to a file that was already identified (a restore onto a Library that already holds the file, D30) queues
///    one ordinary Quick identity job for the file, with no priority (D32), so a changed match is hydrated again through the normal queue.
/// Every fix that was dealt with is consumed (removed from <c>kept_fixes</c>): from then on the catalogue itself holds it, so a later rescan of
/// the same file cannot put it back a second time, and a backup taken meanwhile reads it from the catalogue.
/// </summary>
public sealed class KeptFixApplier
{
    /// <summary>How many times a deferred fix is tried after all identity work has settled before it is given up on (Needs Review).</summary>
    public const int MaxSettledTries = 3;

    private const string PlainLineSeries = "The Series you had put this file in is not in your Library, so it needs another look.";
    private const string PlainLineSeriesRefused = "The Series you had put this file in could not take it, so it needs another look.";
    private const string PlainLineEpisodes = "An episode you had set for this file is not in your Library, so it needs another look.";
    private const string PlainLineMove = "The title you had moved this file to is not in your Library, so it needs another look.";
    private const string PlainLineMoveShared = "This file shares its edition with other files, so it could not be moved to the title you had chosen.";
    private const string PlainLineParent = "The show or album you had fixed is not in your Library, so it needs another look.";
    private const string PlainLineGeneric = "A change you had made to this file could not be put back, so it needs another look.";

    private readonly IKeptFixRepository _fixes;
    private readonly ICollectionRepository _collections;
    private readonly ISeriesPlacementRepository _placement;
    private readonly IMediaAssetCoverageRepository _coverage;
    private readonly IWorkRepository _works;
    private readonly IReviewQueueRepository _reviews;
    private readonly ILogger<IngestionEngine> _logger;
    private readonly IIdentityJobRepository _identityJobs;

    // One show or album fix at a time: the first file to arrive applies it and drops every copy, and the next finds it done.
    private readonly SemaphoreSlim _parentGate = new(1, 1);

    public KeptFixApplier(
        IKeptFixRepository fixes,
        ICollectionRepository collections,
        ISeriesPlacementRepository placement,
        IMediaAssetCoverageRepository coverage,
        IWorkRepository works,
        IReviewQueueRepository reviews,
        ILogger<IngestionEngine> logger,
        IIdentityJobRepository identityJobs)
    {
        _fixes = fixes;
        _collections = collections;
        _placement = placement;
        _coverage = coverage;
        _works = works;
        _reviews = reviews;
        _logger = logger;
        _identityJobs = identityJobs;
    }

    /// <summary>
    /// Applies every kept fix for the file with this fingerprint that can be applied now. Never throws for a fix that cannot be applied: it is
    /// logged and the file is identified as usual, so a broken fix cannot stop a file from being identified.
    /// </summary>
    public async Task<KeptFixOutcome> ApplyAsync(Guid assetId, string fingerprint, CancellationToken ct)
    {
        IReadOnlyList<KeptFix> found;
        try
        {
            found = await _fixes.FindByFingerprintAsync(fingerprint, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Could not look up kept fixes for file {AssetId}; it is identified without them.", assetId);
            return KeptFixOutcome.None;
        }

        if (found.Count == 0)
        {
            return KeptFixOutcome.None;
        }

        var hasMove = found.Any(fix => fix.Kind == KeptFixKind.EditionMove);
        var applied = new List<KeptFix>();
        var cannot = new List<(KeptFix Fix, string Line)>();
        var deferred = 0;
        foreach (var fix in InApplyOrder(found))
        {
            try
            {
                if (fix.Kind == KeptFixKind.EditionMove || (hasMove && IsDependentOnMove(fix)))
                {
                    // The move waits for the file's identity work to settle; the match and placement made for the moved-to title wait for the move.
                    await _fixes.MarkDeferredAsync(fingerprint, fix.Kind, ct).ConfigureAwait(false);
                    deferred++;
                    continue;
                }

                var result = await TryApplyAsync(assetId, fingerprint, fix, ct).ConfigureAwait(false);
                switch (result.Status)
                {
                    case Status.Applied:
                        applied.Add(fix);
                        break;
                    case Status.CannotApply:
                        cannot.Add((fix, result.Line!));
                        break;
                    case Status.AlreadyDone:
                        break; // another file of the same show or album applied it a moment ago
                    default:
                        // Not gone: the Library builds Series, shows and episodes during hydration, which has not run yet; or the fix failed
                        // this time. Either way it is kept, marked and tried again by the retry service.
                        await _fixes.MarkDeferredAsync(fingerprint, fix.Kind, ct).ConfigureAwait(false);
                        deferred++;
                        _logger.LogInformation(
                            "Kept {Kind} fix for file {AssetId12} put off; it is tried again after hydration.",
                            fix.Kind, assetId.ToString("N")[..12]);
                        break;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Even recording the put-off failed: the fix is still in kept_fixes and the file is identified as usual.
                _logger.LogWarning(ex, "Kept fix {Kind} for file {AssetId12} could not be handled; it stays kept.", fix.Kind, assetId.ToString("N")[..12]);
            }
        }

        var sentToReview = await FinishAsync(assetId, fingerprint, applied, cannot, ct).ConfigureAwait(false);
        if (applied.Any(fix => fix.Kind == KeptFixKind.ParentMatch))
        {
            await RequeueSiblingsAsync(assetId, ct).ConfigureAwait(false);
        }

        return new KeptFixOutcome(applied.Count, deferred, sentToReview);
    }

    /// <summary>
    /// Tries again the deferred fixes of one file (all of <paramref name="deferred"/> belong to the same file). A fix whose target has appeared
    /// is applied. One that cannot be applied yet waits; it is given up on (the file goes to Needs Review with one plain line) only when the
    /// file's identity work and every other identity job in the Library have finished and <see cref="MaxSettledTries"/> tries since then still
    /// failed. The moved edition is applied only once the file's own identity work has settled, and the match and placement made for the moved-to
    /// title only after it.
    /// </summary>
    public async Task<KeptFixOutcome> RetryDeferredAsync(IReadOnlyList<DeferredKeptFix> deferred, CancellationToken ct)
    {
        if (deferred.Count == 0)
        {
            return KeptFixOutcome.None;
        }

        var assetId = deferred[0].AssetId;
        var fingerprint = deferred[0].Fix.Fingerprint;
        var applied = new List<KeptFix>();
        var cannot = new List<(KeptFix Fix, string Line)>();
        var waiting = 0;

        // Whether a move is kept for this file, even when this pass does not list it (a page of fixes may end between the two).
        var hasMove = (await _fixes.FindByFingerprintAsync(fingerprint, ct).ConfigureAwait(false)).Any(fix => fix.Kind == KeptFixKind.EditionMove);
        var fileSettled = await _fixes.IsFileIdentitySettledAsync(assetId, deferred.Min(d => d.DeferredAt), ct).ConfigureAwait(false);
        var settled = fileSettled && await _fixes.IsLibraryIdentitySettledAsync(ct).ConfigureAwait(false);
        var moveDone = !hasMove;
        string? moveGivenUpLine = null;

        foreach (var pending in deferred.OrderBy(d => d.Fix.Kind == KeptFixKind.EditionMove ? 0 : 1).ThenBy(d => d.Fix.Kind))
        {
            var fix = pending.Fix;
            try
            {
                if (fix.Kind == KeptFixKind.EditionMove && !fileSettled)
                {
                    waiting++;
                    await _fixes.NoteTryAsync(fingerprint, fix.Kind, false, ct).ConfigureAwait(false);
                    continue;
                }

                if (!moveDone && IsDependentOnMove(fix))
                {
                    if (moveGivenUpLine is not null)
                    {
                        cannot.Add((fix, moveGivenUpLine)); // the title it was made for is out of reach, so applying it to this one would be wrong
                    }
                    else
                    {
                        waiting++;
                        await _fixes.NoteTryAsync(fingerprint, fix.Kind, false, ct).ConfigureAwait(false);
                    }

                    continue;
                }

                var result = await TryApplyAsync(assetId, fingerprint, fix, ct).ConfigureAwait(false);
                switch (result.Status)
                {
                    case Status.Applied:
                        applied.Add(fix);
                        moveDone |= fix.Kind == KeptFixKind.EditionMove;
                        break;
                    case Status.CannotApply:
                        cannot.Add((fix, result.Line!));
                        if (fix.Kind == KeptFixKind.EditionMove)
                        {
                            moveGivenUpLine = result.Line;
                        }

                        break;
                    case Status.AlreadyDone:
                        break;
                    default:
                        var tries = await _fixes.NoteTryAsync(fingerprint, fix.Kind, settled, ct).ConfigureAwait(false);
                        if (settled && tries >= MaxSettledTries)
                        {
                            cannot.Add((fix, result.Line!));
                            if (fix.Kind == KeptFixKind.EditionMove)
                            {
                                moveGivenUpLine = result.Line;
                            }
                        }
                        else
                        {
                            waiting++;
                        }

                        break;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                waiting++;
                _logger.LogWarning(ex, "Deferred kept fix {Kind} for file {AssetId12} could not be tried; it stays kept.", fix.Kind, assetId.ToString("N")[..12]);
            }
        }

        var sentToReview = await FinishAsync(assetId, fingerprint, applied, cannot, ct).ConfigureAwait(false);
        if (fileSettled && applied.Any(fix => fix.Kind is KeptFixKind.Match or KeptFixKind.ParentMatch))
        {
            await RequeueIdentityAsync(assetId, ct).ConfigureAwait(false);
        }

        if (applied.Any(fix => fix.Kind == KeptFixKind.ParentMatch))
        {
            await RequeueSiblingsAsync(assetId, ct).ConfigureAwait(false);
        }

        return new KeptFixOutcome(applied.Count, waiting, sentToReview);
    }

    /// <summary>The match and Series placement a person kept after moving the edition were made for the title it was moved to.</summary>
    private static bool IsDependentOnMove(KeptFix fix) => fix.Kind is KeptFixKind.Match or KeptFixKind.SeriesPlacement or KeptFixKind.ParentMatch;

    /// <summary>
    /// A match put back on a file that was identified before (a restore onto a Library that already held it) changes what its next identification
    /// finds, so the file goes through the normal identity queue once more: one ordinary Quick job, no priority (D32). A job already waiting or
    /// running for the file is kept by the queue itself, so this never doubles work.
    /// </summary>
    private async Task RequeueIdentityAsync(Guid assetId, CancellationToken ct)
    {
        try
        {
            var lineage = await _works.GetLineageByAssetAsync(assetId, ct).ConfigureAwait(false);
            if (lineage is null)
            {
                return;
            }

            await _identityJobs.CreateAsync(new IdentityJob
            {
                EntityId = assetId,
                EntityType = EntityType.MediaAsset.ToString(),
                MediaType = lineage.MediaType.ToString(),
                Pass = "Quick",
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The fix itself is in place; the file is simply not identified again until the next rescan or edit.
            _logger.LogWarning(ex, "Could not queue file {AssetId12} to be identified again after its kept fix was put back.", assetId.ToString("N")[..12]);
        }
    }

    /// <summary>
    /// A show or album whose match was put back may already have other episodes or tracks that were identified under the old match. Each of them
    /// goes through the normal identity queue once more (D32): one ordinary Quick job each, no priority, and the queue keeps a file's job that is
    /// already waiting or running, so nothing is doubled. Files not identified yet need nothing: they find the lock when they arrive.
    /// </summary>
    private async Task RequeueSiblingsAsync(Guid assetId, CancellationToken ct)
    {
        try
        {
            var lineage = await _works.GetLineageByAssetAsync(assetId, ct).ConfigureAwait(false);
            if (lineage is null || lineage.RootParentWorkId == lineage.WorkId)
            {
                return;
            }

            foreach (var file in await _fixes.ListIdentifiedFilesUnderAsync(lineage.RootParentWorkId, ct).ConfigureAwait(false))
            {
                if (file.AssetId == assetId)
                {
                    continue; // the file itself is identified by the pipeline that called, or requeued above
                }

                await _identityJobs.CreateAsync(new IdentityJob
                {
                    EntityId = file.AssetId,
                    EntityType = EntityType.MediaAsset.ToString(),
                    MediaType = file.MediaType,
                    Pass = "Quick",
                }, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The lock itself is in place; the other files are identified again on their next rescan or edit.
            _logger.LogWarning(ex, "Could not queue the other files of the show or album of file {AssetId12} to be identified again.", assetId.ToString("N")[..12]);
        }
    }

    /// <summary>
    /// The moved edition goes first: the match, placement and coverage a person kept were made on the title the file sat under after the move.
    /// </summary>
    private static IEnumerable<KeptFix> InApplyOrder(IEnumerable<KeptFix> fixes) =>
        fixes.OrderBy(fix => fix.Kind == KeptFixKind.EditionMove ? 0 : 1).ThenBy(fix => fix.Kind);

    /// <summary>
    /// Records what happened: the Needs Review item for fixes that could not be put back is saved FIRST, and only then are those fixes (and the
    /// applied ones) consumed, so a failed save loses nothing. Returns how many fixes went to Needs Review.
    /// </summary>
    private async Task<int> FinishAsync(
        Guid assetId, string fingerprint, List<KeptFix> applied, List<(KeptFix Fix, string Line)> cannot, CancellationToken ct)
    {
        var sentToReview = 0;
        try
        {
            if (cannot.Count > 0)
            {
                try
                {
                    // One item per file and reason (the store keeps one pending item for an item and reason), so an identification and the
                    // retry service reaching this together cannot list the file twice.
                    await SendToReviewAsync(assetId, cannot.Select(c => c.Line).ToList(), ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Nothing is consumed: the fix is put off so the next try (after hydration, or the next scan) reports it again.
                    _logger.LogWarning(ex, "The Needs Review item for kept fixes of file {AssetId12} could not be saved; the fixes stay kept.", assetId.ToString("N")[..12]);
                    foreach (var (fix, _) in cannot)
                    {
                        await _fixes.MarkDeferredAsync(fingerprint, fix.Kind, ct).ConfigureAwait(false);
                    }

                    cannot.Clear();
                }

                foreach (var (fix, _) in cannot)
                {
                    await _fixes.ConsumeAsync(fingerprint, fix.Kind, ct).ConfigureAwait(false);
                    sentToReview++;
                    _logger.LogInformation(
                        "Kept {Kind} fix not applied; file {AssetId12} sent to Needs Review.",
                        fix.Kind, assetId.ToString("N")[..12]);
                }
            }

            foreach (var fix in applied)
            {
                await _fixes.ConsumeAsync(fingerprint, fix.Kind, ct).ConfigureAwait(false);
                _logger.LogInformation(
                    "Kept fix applied: {Kind} for file {AssetId12} (a restored backup's fix).", fix.Kind, assetId.ToString("N")[..12]);
            }

            if (applied.Count > 0 || sentToReview > 0)
            {
                await _fixes.AddRestoreCountsAsync(applied.Count, sentToReview, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The fixes themselves are already in place; a failed consume or summary count must not stop the file's identification.
            _logger.LogWarning(ex, "Kept fixes for file {AssetId12} were handled but could not all be recorded as done.", assetId.ToString("N")[..12]);
        }

        return sentToReview;
    }

    private enum Status
    {
        Applied,

        /// <summary>What the fix names is not in the Library (yet).</summary>
        TargetAbsent,

        /// <summary>The target is there but the fix cannot be put back (for example the file shares its edition); no waiting helps.</summary>
        CannotApply,

        /// <summary>The fix errored or could not be read back this time; it is put off like an absent target.</summary>
        Failed,

        /// <summary>A show or album fix that another file of the same show or album applied first; there is nothing left to do.</summary>
        AlreadyDone,
    }

    private readonly record struct Result(Status Status, string? Line = null)
    {
        public static Result Done => new(Status.Applied);

        public static Result Absent(string line) => new(Status.TargetAbsent, line);

        public static Result Cannot(string line) => new(Status.CannotApply, line);

        public static Result Failed => new(Status.Failed, PlainLineGeneric);

        public static Result AlreadyDone => new(Status.AlreadyDone);
    }

    /// <summary>Applies one fix. An error is logged and returned as <see cref="Status.Failed"/>, never thrown, so it can be put off and retried.</summary>
    private async Task<Result> TryApplyAsync(Guid assetId, string fingerprint, KeptFix fix, CancellationToken ct)
    {
        try
        {
            return fix.Kind == KeptFixKind.ParentMatch
                ? await ApplyParentOnceAsync(assetId, fingerprint, fix, ct).ConfigureAwait(false)
                : await ApplyCoreAsync(assetId, fingerprint, fix, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Kept fix {Kind} for file {AssetId12} could not be applied this time.", fix.Kind, assetId.ToString("N")[..12]);
            return Result.Failed;
        }
    }

    /// <summary>
    /// Applies a show or album fix once however many of its files arrive together: inside the gate the fix is looked up again, because the
    /// file that was first has already dropped every copy of it.
    /// </summary>
    private async Task<Result> ApplyParentOnceAsync(Guid assetId, string fingerprint, KeptFix fix, CancellationToken ct)
    {
        await _parentGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var stillKept = (await _fixes.FindByFingerprintAsync(fingerprint, ct).ConfigureAwait(false)).Any(kept => kept.Kind == KeptFixKind.ParentMatch);
            if (!stillKept)
            {
                return Result.AlreadyDone;
            }

            var result = await ApplyCoreAsync(assetId, fingerprint, fix, ct).ConfigureAwait(false);
            if (result.Status == Status.Applied)
            {
                await _fixes.ConsumeParentFixAsync(fingerprint, ct).ConfigureAwait(false);
            }

            return result;
        }
        finally
        {
            _parentGate.Release();
        }
    }

    private async Task<Result> ApplyCoreAsync(Guid assetId, string fingerprint, KeptFix fix, CancellationToken ct)
    {
        if (fix.Kind == KeptFixKind.EditionMove)
        {
            if (fix.Target is null || await _fixes.ResolveWorkAsync(fix.Target, ct).ConfigureAwait(false) is not { } destination)
            {
                return Result.Absent(PlainLineMove);
            }

            return await _fixes.MoveEditionAsync(assetId, destination, fingerprint, ct).ConfigureAwait(false)
                ? Result.Done
                : Result.Cannot(PlainLineMoveShared);
        }

        // The file's own title now (after a move): what the match, placement and coverage fixes are written to.
        var lineage = await _works.GetLineageByAssetAsync(assetId, ct).ConfigureAwait(false);
        if (lineage is null)
        {
            _logger.LogWarning("Kept fix {Kind} for file {AssetId12} was not applied: its work could not be found.", fix.Kind, assetId.ToString("N")[..12]);
            return Result.Failed;
        }

        switch (fix.Kind)
        {
            case KeptFixKind.Match:
                return await ApplyMatchAsync(lineage.WorkId, fix, ct).ConfigureAwait(false);

            case KeptFixKind.ParentMatch:
                // The file's show or album is the top of its parents. A file with none above it (a standalone title, or a show Library has not built
                // yet) has nothing to put the lock on.
                return lineage.RootParentWorkId == lineage.WorkId
                    ? Result.Absent(PlainLineParent)
                    : await ApplyMatchAsync(lineage.RootParentWorkId, fix, ct).ConfigureAwait(false);

            case KeptFixKind.SeriesPlacement:
                {
                    Guid? series = null;
                    if (fix.Target is not null)
                    {
                        series = await _fixes.ResolveSeriesAsync(fix.Target, lineage.MediaType.ToString(), ct).ConfigureAwait(false);
                        if (series is null)
                        {
                            return Result.Absent(PlainLineSeries);
                        }
                    }

                    // A person who chose "not in a Series" kept a placement with no Series: SetChoice with none locks that choice.
                    var choice = await _placement.SetChoiceAsync(lineage.WorkId, series, ct).ConfigureAwait(false);
                    return choice == SeriesPlacementChoiceResult.Applied ? Result.Done : Result.Cannot(PlainLineSeriesRefused);
                }

            case KeptFixKind.EpisodeCoverage:
                {
                    var rows = new List<MediaAssetCoverage>(fix.Covers.Count);
                    foreach (var cover in fix.Covers)
                    {
                        if (await _fixes.ResolveWorkAsync(cover.Episode, ct).ConfigureAwait(false) is not { } episode)
                        {
                            return Result.Absent(PlainLineEpisodes);
                        }

                        rows.Add(new MediaAssetCoverage(assetId, episode, cover.Position, cover.StartSeconds, cover.EndSeconds, MediaAssetCoverage.SourceManual));
                    }

                    await _coverage.ReplaceForAssetAsync(assetId, rows, ct).ConfigureAwait(false);
                    return Result.Done;
                }

            default:
                return Result.Failed;
        }
    }

    /// <summary>
    /// A locked match is written as a person's link (user source, locked); rejected ids are written to the work's rejected list, which the bridge
    /// and the editor's search already honour. A match that was only rejected, not locked, puts back only the rejected ids and leaves the
    /// guess to the pipeline. Nothing here asks the retail stage to be skipped (decision 4 on the type).
    /// </summary>
    private async Task<Result> ApplyMatchAsync(Guid workId, KeptFix fix, CancellationToken ct)
    {
        var qid = fix.Target is not null && fix.Target.Ids.TryGetValue(KeptFixTarget.WikidataIdType, out var found) ? found : null;

        // What the work holds now: ids a person rejected since the backup are never lost (the fix's ids are added to them, D31), and a work that
        // already holds exactly what the fix says is left alone.
        var current = await _fixes.GetMatchStateAsync(workId, ct).ConfigureAwait(false);
        var rejected = (current?.RejectedQids ?? []).Concat(fix.RejectedQids).Distinct(StringComparer.Ordinal).Take(KeptFixRejectedLimit).ToList();
        var rejectedUnchanged = current is not null && rejected.SequenceEqual(current.RejectedQids, StringComparer.Ordinal);
        if (current is not null && rejectedUnchanged
            && (fix.Locked ? current.Locked && string.Equals(current.Qid, NullIfBlank(qid), StringComparison.Ordinal) : fix.RejectedQids.Count > 0))
        {
            return Result.Done;
        }

        var rejectedJson = rejected.Count > 0 ? JsonSerializer.Serialize(rejected) : null;

        if (!fix.Locked)
        {
            await _collections.UpdateWorkWikidataMatchStateAsync(
                workId, WorkWikidataStatus.Pending, rejectedQidsJson: rejectedJson, ct: ct).ConfigureAwait(false);
            return Result.Done;
        }

        if (qid is null)
        {
            // The person locked "no Wikidata item": the bridge treats a user-rejected, user-sourced, empty link as removed and looks nothing up.
            await _collections.UpdateWorkWikidataMatchStateAsync(
                workId, WorkWikidataStatus.UserRejected, WorkWikidataMatchSource.User, true, "", rejectedJson, ct).ConfigureAwait(false);
            return Result.Done;
        }

        await _collections.UpdateWorkWikidataMatchStateAsync(
            workId, WorkWikidataStatus.UserConfirmed, WorkWikidataMatchSource.User, true, qid, rejectedJson, ct).ConfigureAwait(false);
        return Result.Done;
    }

    /// <summary>The most rejected ids a work keeps (the same cap a backup holds for one file).</summary>
    private const int KeptFixRejectedLimit = 200;

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private async Task SendToReviewAsync(Guid assetId, IReadOnlyList<string> lines, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        await _reviews.InsertAsync(new ReviewQueueEntry
        {
            Id = Guid.NewGuid(),
            EntityId = assetId,
            EntityType = "MediaAsset",
            Trigger = ReviewTrigger.KeptFixTargetGone,
            Detail = string.Join(" ", lines.Distinct(StringComparer.Ordinal)),

            // Without these the item is not listed: Needs Review shows only items that are ready for a person to look at.
            ReviewReadyAt = now,
            AutomationCompletedAt = now,
        }, ct).ConfigureAwait(false);
    }
}
