using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MediaEngine.Contracts.Review;
using MediaEngine.Domain;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Jobs;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Intelligence.Contracts;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using static MediaEngine.Providers.Workers.Retail.RetailAttemptRules;
using static MediaEngine.Providers.Workers.Retail.RetailCandidateRules;

namespace MediaEngine.Providers.Workers.Retail;

/// <summary>
/// The one exception to "no retail match, no Wikidata": an audiobook Apple could not match takes the Wikidata ID of an owned, confirmed book with the same title and author.
/// </summary>
public sealed class OwnedBookFallbackLinker
{
    private readonly IIdentityJobRepository _jobRepo;
    private readonly IWorkRepository _workRepo;
    private readonly TimelineRecorder _timeline;
    private readonly ILogger<RetailMatchWorker> _logger;

    public OwnedBookFallbackLinker(
        IIdentityJobRepository jobRepo,
        IWorkRepository workRepo,
        TimelineRecorder timeline,
        ILogger<RetailMatchWorker> logger)
    {
        _jobRepo = jobRepo;
        _workRepo = workRepo;
        _timeline = timeline;
        _logger = logger;
    }

    /// <summary>
    /// The one exception to "no retail match, no Wikidata": an audiobook Apple could not match takes the
    /// Wikidata ID of an owned, confirmed book with the same title and author. Nothing is looked up outside
    /// the machine. When a book is found the job is handed to the Wikidata stage with that ID already chosen
    /// (carried on the job's own resolved QID, which a user rematch or a resumed job overwrites) and no Needs
    /// Review item is raised; otherwise the caller carries on with the normal no-match handling. The Wikidata
    /// stage records the <c>wikidata_qid</c> and <see cref="QidResolutionMethods.OwnedBookNoRetail"/> claims.
    /// </summary>
    /// <returns><c>true</c> when the job was handed over; <c>false</c> when the normal no-match path must run.</returns>
    internal async Task<bool> TryLinkAudiobookToOwnedBookAsync(
        IdentityJob job,
        IReadOnlyDictionary<string, string> hints,
        WorkLineage? lineage,
        CancellationToken ct)
    {
        // A leading number ("5.5 - ...") is a position hint, not part of the title the book is found by.
        var title = LeadingNumberTitleCleaner.Strip(hints.GetValueOrDefault(MetadataFieldConstants.Title), out _);
        // The author only: a narrator is not the author, so it never stands in for one.
        var author = hints.GetValueOrDefault(MetadataFieldConstants.Author);
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(author))
        {
            return false;
        }

        if (PlaceholderTitleDetector.IsPlaceholder(title) && !PlaceholderTitleDetector.HasBridgeId(hints))
        {
            return false;
        }

        ConfirmedSiblingWorkQid? book;
        try
        {
            book = await _workRepo.FindConfirmedSiblingQidAsync(
                    MediaType.Audiobooks,
                    [MediaType.Books],
                    title,
                    author,
                    excludeWorkId: lineage?.TargetForSelfScope,
                    requireSettledIdentity: true,
                    ct: ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "Owned-book lookup failed for audiobook entity {EntityId} ('{Title}'); continuing as no retail match",
                job.EntityId, title);
            return false;
        }

        if (book is null || string.IsNullOrWhiteSpace(book.WikidataQid))
        {
            return false;
        }

        // The hand-off lives on this job alone: the job row carries the chosen ID, and the Wikidata stage
        // honours it only for a job with no retail candidate. A new or resumed job (a user rematch) starts
        // without it, so a correction made later is never overridden by this link.
        await _jobRepo.SetResolvedQidAsync(job.Id, book.WikidataQid, ct).ConfigureAwait(false);
        await _jobRepo.UpdateStateAsync(job.Id, IdentityJobState.RetailMatched, ct: ct).ConfigureAwait(false);
        await _timeline.RecordOwnedBookMatchedAsync(job.EntityId, book.Title, book.WikidataQid, ct)
            .ConfigureAwait(false);

        _logger.LogInformation(
            "Audiobook entity {EntityId} ('{Title}') has no retail match; linked to owned book Work {BookWorkId} with Wikidata QID {Qid}",
            job.EntityId, title, book.WorkId, book.WikidataQid);

        return true;
    }
}
