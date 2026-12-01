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
/// Runs one retail job under the stage timeout and schedules a retry or a dead letter when it fails or runs out of time.
/// </summary>
public sealed class RetailJobRunner
{
    private readonly IIdentityJobRepository _jobRepo;
    private readonly RetailExecutionSettings _settings;
    private readonly RetailJobProcessor _processor;
    private readonly ILogger<RetailMatchWorker> _logger;

    public RetailJobRunner(
        IIdentityJobRepository jobRepo,
        RetailExecutionSettings settings,
        RetailJobProcessor processor,
        ILogger<RetailMatchWorker> logger)
    {
        _jobRepo = jobRepo;
        _settings = settings;
        _processor = processor;
        _logger = logger;
    }

    internal async Task ProcessJobWithRetryAsync(IdentityJob job, CancellationToken ct)
    {
        using var timeoutCts = StageTimeoutClock.Start(ct, TimeSpan.FromSeconds(
            Math.Max(1, _settings.GetExecutionSnapshot().Hydration.Stage1TimeoutSeconds)));
        try
        {
            await _processor.ProcessJobAsync(job, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            var timeout = new TimeoutException(
                $"Retail identification exceeded the configured {_settings.GetExecutionSnapshot().Hydration.Stage1TimeoutSeconds}-second timeout.");
            _logger.LogWarning(timeout, "RetailMatchWorker timed out for job {JobId} (entity {EntityId})", job.Id, job.EntityId);
            await IdentityJobRetryPolicy.ScheduleRetryOrDeadLetterAsync(
                _jobRepo,
                job,
                IdentityJobState.Queued,
                timeout,
                _settings.GetExecutionSnapshot().Hydration,
                ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "RetailMatchWorker failed for job {JobId} (entity {EntityId})",
                job.Id, job.EntityId);
            await IdentityJobRetryPolicy.ScheduleRetryOrDeadLetterAsync(
                _jobRepo,
                job,
                IdentityJobState.Queued,
                ex,
                _settings.GetExecutionSnapshot().Hydration,
                ct).ConfigureAwait(false);
        }
    }
}
