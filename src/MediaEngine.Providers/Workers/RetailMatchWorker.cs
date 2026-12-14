using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MediaEngine.Domain;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Intelligence.Contracts;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Services;
using MediaEngine.Providers.Workers.Retail;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Providers.Workers;

/// <summary>
/// Stage 1: Retail Identification.
/// Leases <see cref="IdentityJobState.Queued"/> jobs, runs retail providers
/// per the configured strategy, scores candidates, and persists evidence.
///
/// Music and TV jobs are processed at album/show level rather than per-track/episode:
/// one API call fetches the full album (Apple) or season episode list (TMDB), then
/// each sibling job in the batch receives its per-item claims without additional calls.
///
/// This is a plain service — the Api layer wraps it in a <c>BackgroundService</c>
/// for polling lifecycle management.
/// </summary>
public sealed class RetailMatchWorker
{
    private readonly IIdentityJobRepository _jobRepo;
    private readonly IExternalLookupGuard _lookupGuard;
    private readonly IPinnedMatchGuard _pinnedGuard;
    private readonly IEnrichmentConcurrencyLimiter _concurrency;
    private readonly RetailExecutionSettings _settings;
    private readonly RetailJobProcessor _processor;
    private readonly RetailJobRunner _jobRunner;
    private readonly RetailMusicBatch _musicBatch;
    private readonly RetailTvBatch _tvBatch;
    private readonly ILogger<RetailMatchWorker> _logger;

    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(5);

    public RetailMatchWorker(
        IIdentityJobRepository jobRepo,
        IExternalLookupGuard lookupGuard,
        IPinnedMatchGuard pinnedGuard,
        IEnrichmentConcurrencyLimiter concurrencyLimiter,
        RetailExecutionSettings settings,
        RetailJobProcessor processor,
        RetailJobRunner jobRunner,
        RetailMusicBatch musicBatch,
        RetailTvBatch tvBatch,
        ILogger<RetailMatchWorker> logger)
    {
        _jobRepo = jobRepo;
        _lookupGuard = lookupGuard;
        _pinnedGuard = pinnedGuard;
        _concurrency = concurrencyLimiter;
        _settings = settings;
        _processor = processor;
        _jobRunner = jobRunner;
        _musicBatch = musicBatch;
        _tvBatch = tvBatch;
        _logger = logger;
    }

    /// <summary>Runs one retail job now, outside the polling batch (the synchronous identity pipeline).</summary>
    internal Task ProcessJobAsync(IdentityJob job, CancellationToken ct) => _processor.ProcessJobAsync(job, ct);

    /// <summary>Media types worked in their own lane because their provider allows only a few requests a minute.</summary>
    internal static readonly string[] SlowLaneMediaTypes = ["Comics"];

    /// <summary>How many slow-lane jobs are leased at once: about what the provider can serve in a minute, so none waits long.</summary>
    internal const int SlowLaneBatchSize = 3;

    private readonly object _slowLaneGate = new();
    private Task _slowLane = Task.CompletedTask;

    private void EnsureSlowLaneRunning(CancellationToken ct)
    {
        lock (_slowLaneGate)
        {
            if (!_slowLane.IsCompleted)
            {
                return;
            }

            _slowLane = Task.Run(() => RunSlowLaneAsync(ct), CancellationToken.None);
        }
    }

    /// <summary>Resolves when the slow lane has nothing left to do (used by tests).</summary>
    internal Task WhenSlowLaneIdleAsync()
    {
        lock (_slowLaneGate)
        {
            return _slowLane;
        }
    }

    private async Task RunReservedAsync(IdentityJob job, string owner, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var work = _concurrency.RunAsync(EnrichmentWorkKind.SlowRetailProvider,
            token => _jobRunner.ProcessJobWithRetryAsync(job, token), stop.Token);
        if (_jobRepo is IRetailLeaseStore leases)
        {
            using var timer = new PeriodicTimer(LeaseDuration / 3);
            try
            {
                while (!work.IsCompleted && !ct.IsCancellationRequested)
                {
                    var tick = timer.WaitForNextTickAsync(stop.Token).AsTask();
                    if (await Task.WhenAny(work, tick).ConfigureAwait(false) == work)
                    {
                        break;
                    }

                    if (!await tick.ConfigureAwait(false) || work.IsCompleted)
                    {
                        break;
                    }

                    if (!await leases.RenewRetailLeaseAsync(job.Id, owner, LeaseDuration, stop.Token).ConfigureAwait(false))
                    {
                        break; // A completed job releases its lease before final organization finishes.
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception error)
            {
                _logger.LogWarning(error, "Could not extend the retail reservation for {JobId}", job.Id);
            }
        }
        await work.ConfigureAwait(false);
    }

    private async Task RunSlowLaneAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                // Each reservation gets a unique owner, even if the same Engine reacquires this job.
                var owner = $"RetailMatchWorker/{Guid.NewGuid():N}";
                var leased = await _jobRepo.LeaseNextAsync(
                    owner,
                    [IdentityJobState.Queued],
                    SlowLaneBatchSize,
                    LeaseDuration,
                    onlyMediaTypes: SlowLaneMediaTypes,
                    exceptMediaTypes: null,
                    ct: ct).ConfigureAwait(false);
                if (leased.Count == 0)
                {
                    return;
                }

                var unblocked = await _lookupGuard.SettleBlockedJobsAsync(_jobRepo, leased, _logger, ct).ConfigureAwait(false);
                var jobs = await _pinnedGuard.SettlePinnedJobsAsync(_jobRepo, unblocked, _logger, ct).ConfigureAwait(false);

                await Task.WhenAll(jobs.Select(job => RunReservedAsync(job, owner, ct))).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutting down: the leases expire and the jobs are picked up again on the next start.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Slow-lane retail matching stopped; it restarts on the next poll");
        }
    }

    /// <summary>
    /// Polls for <see cref="IdentityJobState.Queued"/> jobs and processes them.
    /// Called by the Api-layer hosted service on each poll tick.
    /// Returns the number of jobs processed.
    /// </summary>
    public async Task<int> PollAsync(CancellationToken ct)
    {
        // Media types whose provider hands out turns slowly (Comic Vine: 5 a minute) are worked in their own lane below, so a
        // comic waiting for its turn never holds up the films, books, TV and music in the same batch.
        var laneSplit = _jobRepo.SupportsMediaTypeLeaseFilter;
        if (laneSplit)
        {
            EnsureSlowLaneRunning(ct);
        }

        var leased = laneSplit
            ? await _jobRepo.LeaseNextAsync(
                "RetailMatchWorker",
                [IdentityJobState.Queued],
                _settings.GetBatchSize(),
                LeaseDuration,
                onlyMediaTypes: null,
                exceptMediaTypes: SlowLaneMediaTypes,
                ct: ct)
            : await _jobRepo.LeaseNextAsync(
                "RetailMatchWorker",
                [IdentityJobState.Queued],
                _settings.GetBatchSize(),
                LeaseDuration,
                ct);

        // A file in a library that never looks anything up is closed here, before any provider is asked (Library setup D38).
        var unblocked = await _lookupGuard.SettleBlockedJobsAsync(_jobRepo, leased, _logger, ct).ConfigureAwait(false);

        // An item whose match a person applied is not re-identified by a scan or a folder hint that now disagrees (universal editor v5, D8).
        var jobs = await _pinnedGuard.SettlePinnedJobsAsync(_jobRepo, unblocked, _logger, ct).ConfigureAwait(false);

        // Separate Music and TV jobs for group processing; everything else is per-item.
        var musicJobs = new List<IdentityJob>();
        var tvJobs = new List<IdentityJob>();
        var otherJobs = new List<IdentityJob>();

        foreach (var job in jobs)
        {
            if (string.Equals(job.MediaType, "Music", StringComparison.OrdinalIgnoreCase))
            {
                musicJobs.Add(job);
            }
            else if (string.Equals(job.MediaType, "TV", StringComparison.OrdinalIgnoreCase))
            {
                tvJobs.Add(job);
            }
            else
            {
                otherJobs.Add(job);
            }
        }

        var work = new List<Task>();

        // Process non-Music/TV jobs independently so a slow provider or retry for
        // one file does not block unrelated Stage 1 work.
        work.AddRange(otherJobs.Select(job =>
            _concurrency.RunAsync(
                EnrichmentWorkKind.RetailProvider,
                token => _jobRunner.ProcessJobWithRetryAsync(job, token),
                ct)));

        // Process Music jobs grouped by album (artist+album key).
        if (musicJobs.Count > 0)
        {
            if (_settings.ShouldUseAppleMusicAlbumBatch())
            {
                work.Add(_musicBatch.ProcessMusicBatchAsync(musicJobs, ct));
            }
            else
            {
                _logger.LogInformation(
                    "Music: configured Stage 1 provider order does not start with apple_api; using ranked provider pipeline for {Count} track(s)",
                    musicJobs.Count);

                work.AddRange(musicJobs.Select(job =>
                    _concurrency.RunAsync(
                        EnrichmentWorkKind.RetailProvider,
                        token => _jobRunner.ProcessJobWithRetryAsync(job, token),
                        ct)));
            }
        }

        // Process TV jobs grouped by show+season (show_name+season_number key).
        if (tvJobs.Count > 0)
        {
            work.Add(_tvBatch.ProcessTvBatchAsync(tvJobs, ct));
        }

        await Task.WhenAll(work).ConfigureAwait(false);

        return leased.Count;
    }
}
