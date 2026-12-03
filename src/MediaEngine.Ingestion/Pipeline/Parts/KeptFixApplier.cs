using System.Text.Json;
using MediaEngine.Domain;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Storage.Backup;
using MediaEngine.Storage.Contracts;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>What the kept fixes decided for one file.</summary>
/// <param name="Applied">Fixes put back.</param>
/// <param name="Deferred">Fixes put off: the Series, episode or title they name is not in the Library yet, and is tried again once the file's hydration has settled.</param>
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
/// Decisions (coordinator, PR 1585 review):
/// 1. A Series, episode or title a fix names that is not in the Library yet is NOT gone. On a restore into an empty Library those works are
///    built by the file's own Wikidata hydration, after identification. Such a fix is deferred (left in <c>kept_fixes</c>, marked) and
///    <see cref="RetryDeferredAsync"/> tries it again until the file's identity work has settled; only a target that is still absent after
///    that, over a few tries, goes to Needs Review. A match is applied at once, because it names nothing that has to exist first.
/// 2. A fix that cannot be put back is reported with its own Needs Review reason (<see cref="ReviewTrigger.KeptFixTargetGone"/>), which no
///    automatic clean-up closes.
/// 3. The Needs Review item is saved first and the fix is consumed only after that: a failure leaves the fix to be tried again, never lost.
/// 4. The retail stage is never skipped. A locked match only fixes the Wikidata link; the retail match still supplies cover art and display text,
///    which Quick Hydration reads from the retail provider's claims, so skipping it would leave the title without them.
/// Every fix that was dealt with is consumed (removed from <c>kept_fixes</c>): from then on the catalogue itself holds it, so a later rescan of
/// the same file cannot put it back a second time, and a backup taken meanwhile reads it from the catalogue.
/// </summary>
public sealed class KeptFixApplier
{
    /// <summary>How many times a deferred fix is tried after the file's identity work has settled before it is given up on (Needs Review).</summary>
    public const int MaxSettledTries = 3;

    private const string PlainLineSeries = "The Series you had put this file in is not in your Library, so it needs another look.";
    private const string PlainLineSeriesRefused = "The Series you had put this file in could not take it, so it needs another look.";
    private const string PlainLineEpisodes = "An episode you had set for this file is not in your Library, so it needs another look.";
    private const string PlainLineMove = "The title you had moved this file to is not in your Library, so it needs another look.";
    private const string PlainLineMoveShared = "This file shares its edition with other files, so it could not be moved to the title you had chosen.";

    private readonly IKeptFixRepository _fixes;
    private readonly ICollectionRepository _collections;
    private readonly ISeriesPlacementRepository _placement;
    private readonly IMediaAssetCoverageRepository _coverage;
    private readonly IWorkRepository _works;
    private readonly IReviewQueueRepository _reviews;
    private readonly ILogger<IngestionEngine> _logger;

    public KeptFixApplier(
        IKeptFixRepository fixes,
        ICollectionRepository collections,
        ISeriesPlacementRepository placement,
        IMediaAssetCoverageRepository coverage,
        IWorkRepository works,
        IReviewQueueRepository reviews,
        ILogger<IngestionEngine> logger)
    {
        _fixes = fixes;
        _collections = collections;
        _placement = placement;
        _coverage = coverage;
        _works = works;
        _reviews = reviews;
        _logger = logger;
    }

    /// <summary>
    /// Applies every kept fix for the file with this fingerprint. Never throws for a fix that cannot be applied: it is logged and the file is
    /// identified as usual, so a broken fix cannot stop a file from being identified.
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

        var applied = new List<KeptFix>();
        var cannot = new List<(KeptFix Fix, string Line)>();
        var deferred = 0;
        foreach (var fix in InApplyOrder(found))
        {
            try
            {
                var result = await TryApplyAsync(assetId, fingerprint, fix, ct).ConfigureAwait(false);
                switch (result.Status)
                {
                    case Status.Applied:
                        applied.Add(fix);
                        break;
                    case Status.TargetAbsent:
                        // Not gone: the Library builds Series, shows and episodes during this file's hydration, which has not run yet.
                        await _fixes.MarkDeferredAsync(fingerprint, fix.Kind, ct).ConfigureAwait(false);
                        deferred++;
                        _logger.LogInformation(
                            "Kept {Kind} fix for file {AssetId12} put off: what it names is not in the Library yet, so it is tried again after hydration.",
                            fix.Kind, assetId.ToString("N")[..12]);
                        break;
                    case Status.CannotApply:
                        cannot.Add((fix, result.Line!));
                        break;
                    default:
                        // The file's own work could not be read: keep the fix and identify as usual.
                        _logger.LogWarning("Kept fix {Kind} for file {AssetId12} was not applied: its work could not be found.", fix.Kind, assetId.ToString("N")[..12]);
                        break;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One broken fix must not stop the file's identification; the fix stays kept and the reason is logged.
                _logger.LogWarning(ex, "Kept fix {Kind} for file {AssetId12} could not be applied; it is identified without it.", fix.Kind, assetId.ToString("N")[..12]);
            }
        }

        var sentToReview = await FinishAsync(assetId, fingerprint, applied, cannot, ct).ConfigureAwait(false);
        return new KeptFixOutcome(applied.Count, deferred, sentToReview);
    }

    /// <summary>
    /// Tries again the deferred fixes of one file (all of <paramref name="deferred"/> belong to the same file). A fix whose target has appeared is
    /// applied. One whose target is still absent waits while the file's identity work is still running; once that has settled it is tried a few
    /// more times (<see cref="MaxSettledTries"/>) and then given up on: the file goes to Needs Review with one plain line.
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
        var settled = await _fixes.IsIdentitySettledAsync(assetId, ct).ConfigureAwait(false);
        foreach (var pending in deferred.OrderBy(d => d.Fix.Kind == KeptFixKind.EditionMove ? 0 : 1).ThenBy(d => d.Fix.Kind))
        {
            var fix = pending.Fix;
            try
            {
                var result = await TryApplyAsync(assetId, fingerprint, fix, ct).ConfigureAwait(false);
                switch (result.Status)
                {
                    case Status.Applied:
                        applied.Add(fix);
                        break;
                    case Status.CannotApply:
                        cannot.Add((fix, result.Line!));
                        break;
                    case Status.TargetAbsent when !settled:
                        waiting++; // hydration may still build it
                        break;
                    case Status.TargetAbsent:
                        var tries = await _fixes.NoteSettledTryAsync(fingerprint, fix.Kind, ct).ConfigureAwait(false);
                        if (tries >= MaxSettledTries)
                        {
                            cannot.Add((fix, result.Line!));
                        }
                        else
                        {
                            waiting++;
                        }

                        break;
                    default:
                        waiting++;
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
        return new KeptFixOutcome(applied.Count, waiting, sentToReview);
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
                        "Kept {Kind} fix not applied: what it names is not in the Library; file {AssetId12} sent to Needs Review.",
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
        NotApplied,
    }

    private readonly record struct Result(Status Status, string? Line = null)
    {
        public static Result Done => new(Status.Applied);

        public static Result Absent(string line) => new(Status.TargetAbsent, line);

        public static Result Cannot(string line) => new(Status.CannotApply, line);

        public static Result Nothing => new(Status.NotApplied);
    }

    private async Task<Result> TryApplyAsync(Guid assetId, string fingerprint, KeptFix fix, CancellationToken ct)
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
            return Result.Nothing;
        }

        switch (fix.Kind)
        {
            case KeptFixKind.Match:
                return await ApplyMatchAsync(lineage, fix, ct).ConfigureAwait(false);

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
                return Result.Nothing;
        }
    }

    /// <summary>
    /// A locked match is written as a person's link (user source, locked); rejected ids are written to the work's rejected list, which the bridge
    /// and the editor's search already honour. A match that was only rejected, not locked, puts back only the rejected ids and leaves the
    /// guess to the pipeline. Nothing here asks the retail stage to be skipped (decision 4 on the type).
    /// </summary>
    private async Task<Result> ApplyMatchAsync(WorkLineage lineage, KeptFix fix, CancellationToken ct)
    {
        var rejectedJson = fix.RejectedQids.Count > 0 ? JsonSerializer.Serialize(fix.RejectedQids) : null;
        var qid = fix.Target is not null && fix.Target.Ids.TryGetValue(KeptFixTarget.WikidataIdType, out var found) ? found : null;

        if (!fix.Locked)
        {
            await _collections.UpdateWorkWikidataMatchStateAsync(
                lineage.WorkId, WorkWikidataStatus.Pending, rejectedQidsJson: rejectedJson, ct: ct).ConfigureAwait(false);
            return Result.Done;
        }

        if (qid is null)
        {
            // The person locked "no Wikidata item": the bridge treats a user-rejected, user-sourced, empty link as removed and looks nothing up.
            await _collections.UpdateWorkWikidataMatchStateAsync(
                lineage.WorkId, WorkWikidataStatus.UserRejected, WorkWikidataMatchSource.User, true, "", rejectedJson, ct).ConfigureAwait(false);
            return Result.Done;
        }

        await _collections.UpdateWorkWikidataMatchStateAsync(
            lineage.WorkId, WorkWikidataStatus.UserConfirmed, WorkWikidataMatchSource.User, true, qid, rejectedJson, ct).ConfigureAwait(false);
        return Result.Done;
    }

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
