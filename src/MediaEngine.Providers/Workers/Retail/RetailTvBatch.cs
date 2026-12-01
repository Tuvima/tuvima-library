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
/// Groups queued TV jobs by show and season and works each group under one stage timeout, falling back to one search per episode when a group fails.
/// </summary>
public sealed class RetailTvBatch
{
    private readonly IEnrichmentConcurrencyLimiter _concurrency;
    private readonly IIdentityJobRepository _jobRepo;
    private readonly RetailExecutionSettings _settings;
    private readonly RetailFileHints _fileHints;
    private readonly RetailJobProcessor _processor;
    private readonly ILogger<RetailMatchWorker> _logger;

    public RetailTvBatch(
        IEnrichmentConcurrencyLimiter concurrencyLimiter,
        IIdentityJobRepository jobRepo,
        RetailExecutionSettings settings,
        RetailFileHints fileHints,
        RetailJobProcessor processor,
        ILogger<RetailMatchWorker> logger)
    {
        _concurrency = concurrencyLimiter;
        _jobRepo = jobRepo;
        _settings = settings;
        _fileHints = fileHints;
        _processor = processor;
        _logger = logger;
    }

    internal async Task ProcessTvBatchAsync(IReadOnlyList<IdentityJob> jobs, CancellationToken ct)
    {
        // Load hints for every job.
        var jobHints = await _fileHints.BuildFileHintsBatchAsync(jobs.Select(job => job.EntityId).ToList(), ct)
            .ConfigureAwait(false);

        // Group by show_name+season_number key.
        var groups = jobs
            .GroupBy(j => BuildShowSeasonKey(jobHints[j.EntityId]))
            .ToList();

        _logger.LogInformation(
            "TV: grouping {EpisodeCount} episode(s) into {GroupCount} show/season group(s) for retail match",
            jobs.Count, groups.Count);

        var groupTasks = groups
            .Select(group => _concurrency.RunAsync(
                EnrichmentWorkKind.RetailProvider,
                token => ProcessTvGroupWithFallbackAsync(group.Key, group.ToList(), jobHints, token),
                ct))
            .ToList();
        await Task.WhenAll(groupTasks).ConfigureAwait(false);
    }

    private async Task ProcessTvGroupWithFallbackAsync(
        string groupKey,
        IReadOnlyList<IdentityJob> groupJobs,
        IReadOnlyDictionary<Guid, Dictionary<string, string>> jobHints,
        CancellationToken ct)
    {
        using var timeoutCts = StageTimeoutClock.Start(ct, TimeSpan.FromSeconds(
            Math.Max(1, _settings.GetExecutionSnapshot().Hydration.Stage1TimeoutSeconds)));
        try
        {
            // TV retail identity is TVDB-only. The legacy grouped TMDB path
            // remains for historical data helpers but must not be invoked for
            // new identification jobs, even when TVDB is not configured.
            foreach (var job in groupJobs)
            {
                await _processor.ProcessJobAsync(job, timeoutCts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            var timeout = new TimeoutException(
                $"TV season identification exceeded the configured {_settings.GetExecutionSnapshot().Hydration.Stage1TimeoutSeconds}-second timeout.");
            foreach (var job in groupJobs)
            {
                // A later episode or optional operation must not undo a decision
                // already committed for an earlier member of this group.
                var current = await _jobRepo.GetByIdAsync(job.Id, ct).ConfigureAwait(false);
                if (current is not null && current.State != IdentityJobState.RetailSearching.ToString())
                {
                    continue;
                }
                await IdentityJobRetryPolicy.ScheduleRetryOrDeadLetterAsync(
                    _jobRepo,
                    job,
                    IdentityJobState.Queued,
                    timeout,
                    _settings.GetExecutionSnapshot().Hydration,
                    ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex,
                "TV: show/season group '{Key}' failed; falling back to per-episode search for {Count} job(s)",
                groupKey, groupJobs.Count);

            foreach (var job in groupJobs)
            {
                try { await _processor.ProcessJobAsync(job, ct).ConfigureAwait(false); }
                catch (Exception innerEx) when (innerEx is not OperationCanceledException)
                {
                    _logger.LogError(innerEx,
                        "RetailMatchWorker per-episode fallback failed for {EntityId}", job.EntityId);
                    await _jobRepo.UpdateStateAsync(job.Id, IdentityJobState.Failed, innerEx.Message, ct)
                        .ConfigureAwait(false);
                }
            }
        }
    }
}
