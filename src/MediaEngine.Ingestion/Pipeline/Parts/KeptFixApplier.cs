using System.Text.Json;
using MediaEngine.Domain;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Storage.Backup;
using MediaEngine.Storage.Contracts;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>What the kept fixes decided for one file that is about to be identified.</summary>
/// <param name="SkipRetailStage">A locked match was put in place, so the retail match is not asked (nothing is guessed and then corrected).</param>
/// <param name="Applied">Fixes put back.</param>
/// <param name="SentToReview">Fixes not put back because their title is no longer in the Library; the file went to Needs Review instead.</param>
public sealed record KeptFixOutcome(bool SkipRetailStage, int Applied, int SentToReview)
{
    /// <summary>A file with no kept fix: identified exactly as before.</summary>
    public static KeptFixOutcome None { get; } = new(false, 0, 0);
}

/// <summary>
/// Puts back the structural fixes a restored backup brought in (backup and restore spec D22, D23), at the one moment that comes before any
/// guess: when a new file's identity job is created, before the retail match and the Wikidata bridge run. The file's fingerprint
/// (<c>media_assets.content_hash</c>) finds its fixes; a changed file has a different fingerprint, finds none, and is guessed fresh like any other.
///
/// A fix is applied through the same stored state the editor writes, so the pipeline already honours it: a locked match is a person's link (the
/// bridge keeps it and looks nothing up), rejected ids are never aligned to again, a locked placement is never moved by the Library, and coverage
/// is stored as set by hand. When the title a fix names is no longer in the Library the fix is not applied and the file goes to Needs Review.
/// Every fix that was dealt with is consumed (removed from <c>kept_fixes</c>): from then on the catalogue itself holds it, so a later rescan of the
/// same file cannot put it back a second time, and a backup taken meanwhile reads it from the catalogue.
/// </summary>
public sealed class KeptFixApplier
{
    private const string PlainLineSeries = "The Series you had put this file in is no longer in your Library, so it needs another look.";
    private const string PlainLineEpisodes = "An episode you had set for this file is no longer in your Library, so it needs another look.";
    private const string PlainLineMove = "The title you had moved this file to is no longer in your Library, so it needs another look.";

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

        // The moved edition goes first: the match, placement and coverage a person kept were made on the title the file sat under after the move.
        var ordered = found.OrderBy(fix => fix.Kind == KeptFixKind.EditionMove ? 0 : 1).ThenBy(fix => fix.Kind).ToList();
        var applied = 0;
        var lines = new List<string>();
        var skipRetail = false;
        foreach (var fix in ordered)
        {
            try
            {
                var result = await ApplyOneAsync(assetId, fingerprint, fix, ct).ConfigureAwait(false);
                switch (result.Status)
                {
                    case Status.Applied:
                        applied++;
                        skipRetail |= result.SkipRetail;
                        _logger.LogInformation(
                            "Kept fix applied before identification: {Kind} for file {AssetId12} (a restored backup's fix).",
                            fix.Kind, assetId.ToString("N")[..12]);
                        await _fixes.ConsumeAsync(fingerprint, fix.Kind, ct).ConfigureAwait(false);
                        break;
                    case Status.TargetGone:
                        lines.Add(result.Line!);
                        _logger.LogInformation(
                            "Kept fix not applied: the title of the {Kind} fix for file {AssetId12} is no longer in the Library; sent to Needs Review.",
                            fix.Kind, assetId.ToString("N")[..12]);
                        await _fixes.ConsumeAsync(fingerprint, fix.Kind, ct).ConfigureAwait(false);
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

        try
        {
            if (lines.Count > 0)
            {
                await SendToReviewAsync(assetId, lines, ct).ConfigureAwait(false);
            }

            if (applied > 0 || lines.Count > 0)
            {
                await _fixes.AddRestoreCountsAsync(applied, lines.Count, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The fixes themselves are already in place; a failed Needs Review item or summary count must not stop the file's identification.
            _logger.LogWarning(ex, "Kept fixes for file {AssetId12} were applied but their Needs Review item or count could not be saved.", assetId.ToString("N")[..12]);
        }

        return new KeptFixOutcome(skipRetail, applied, lines.Count);
    }

    private enum Status
    {
        Applied,
        TargetGone,
        NotApplied,
    }

    private readonly record struct Result(Status Status, bool SkipRetail = false, string? Line = null)
    {
        public static Result Done(bool skipRetail = false) => new(Status.Applied, skipRetail);

        public static Result Gone(string line) => new(Status.TargetGone, false, line);

        public static Result Nothing => new(Status.NotApplied);
    }

    private async Task<Result> ApplyOneAsync(Guid assetId, string fingerprint, KeptFix fix, CancellationToken ct)
    {
        if (fix.Kind == KeptFixKind.EditionMove)
        {
            if (fix.Target is null || await _fixes.ResolveWorkAsync(fix.Target, ct).ConfigureAwait(false) is not { } destination)
            {
                return Result.Gone(PlainLineMove);
            }

            return await _fixes.MoveEditionAsync(assetId, destination, fingerprint, ct).ConfigureAwait(false)
                ? Result.Done()
                : Result.Gone(PlainLineMove);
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
                        series = await _fixes.ResolveSeriesAsync(fix.Target, ct).ConfigureAwait(false);
                        if (series is null)
                        {
                            return Result.Gone(PlainLineSeries);
                        }
                    }

                    // A person who chose "not in a Series" kept a placement with no Series: SetChoice with none locks that choice.
                    var choice = await _placement.SetChoiceAsync(lineage.WorkId, series, ct).ConfigureAwait(false);
                    return choice == SeriesPlacementChoiceResult.Applied ? Result.Done() : Result.Gone(PlainLineSeries);
                }

            case KeptFixKind.EpisodeCoverage:
                {
                    var rows = new List<MediaAssetCoverage>(fix.Covers.Count);
                    foreach (var cover in fix.Covers)
                    {
                        if (await _fixes.ResolveWorkAsync(cover.Episode, ct).ConfigureAwait(false) is not { } episode)
                        {
                            return Result.Gone(PlainLineEpisodes);
                        }

                        rows.Add(new MediaAssetCoverage(assetId, episode, cover.Position, cover.StartSeconds, cover.EndSeconds, MediaAssetCoverage.SourceManual));
                    }

                    await _coverage.ReplaceForAssetAsync(assetId, rows, ct).ConfigureAwait(false);
                    return Result.Done();
                }

            default:
                return Result.Nothing;
        }
    }

    /// <summary>
    /// A locked match is written as a person's link (user source, locked); rejected ids are written to the work's rejected list, which the bridge
    /// and the editor's search already honour. A match that was only rejected, not locked, puts back only the rejected ids and leaves the
    /// guess to the pipeline. The retail stage is skipped only when the Wikidata bridge will read the link: for a show or an album it reads the
    /// parent's work, not this file's own.
    /// </summary>
    private async Task<Result> ApplyMatchAsync(WorkLineage lineage, KeptFix fix, CancellationToken ct)
    {
        var rejectedJson = fix.RejectedQids.Count > 0 ? JsonSerializer.Serialize(fix.RejectedQids) : null;
        var qid = fix.Target is not null && fix.Target.Ids.TryGetValue(KeptFixTarget.WikidataIdType, out var found) ? found : null;

        if (!fix.Locked)
        {
            await _collections.UpdateWorkWikidataMatchStateAsync(
                lineage.WorkId, WorkWikidataStatus.Pending, rejectedQidsJson: rejectedJson, ct: ct).ConfigureAwait(false);
            return Result.Done();
        }

        if (qid is null)
        {
            // The person locked "no Wikidata item": the bridge treats a user-rejected, user-sourced, empty link as removed and looks nothing up.
            await _collections.UpdateWorkWikidataMatchStateAsync(
                lineage.WorkId, WorkWikidataStatus.UserRejected, WorkWikidataMatchSource.User, true, "", rejectedJson, ct).ConfigureAwait(false);
            return Result.Done();
        }

        await _collections.UpdateWorkWikidataMatchStateAsync(
            lineage.WorkId, WorkWikidataStatus.UserConfirmed, WorkWikidataMatchSource.User, true, qid, rejectedJson, ct).ConfigureAwait(false);
        var bridgeReadsThisWork = !ClaimScopeCatalog.IsParentScoped(BridgeIdKeys.WikidataQid, lineage.MediaType);
        return Result.Done(skipRetail: bridgeReadsThisWork);
    }

    private async Task SendToReviewAsync(Guid assetId, IReadOnlyList<string> lines, CancellationToken ct)
    {
        await _reviews.InsertAsync(new ReviewQueueEntry
        {
            Id = Guid.NewGuid(),
            EntityId = assetId,
            EntityType = "MediaAsset",
            Trigger = ReviewTrigger.WikidataBridgeFailed,
            Detail = string.Join(" ", lines.Distinct(StringComparer.Ordinal)),
        }, ct).ConfigureAwait(false);
    }
}
