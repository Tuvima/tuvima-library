using MediaEngine.Application.Pipeline;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Jobs;
using MediaEngine.Providers.Helpers;
using MediaEngine.Providers.Services;
using MediaEngine.Providers.Workers;
using MediaEngine.Storage;

namespace MediaEngine.Application.Enrichment;

/// <summary>Optional contributor work has its own lease, timeout and outcome.</summary>
public sealed class PeopleEnrichmentHostedService(
    IMediaOperationRepository operations,
    WorkSignal signals,
    IServiceScopeFactory scopes,
    EnrichmentPipelineExecutionGate executionGate,
    ILogger<PeopleEnrichmentHostedService> logger) : MediaOperationWorker(operations, signals, logger)
{
    // How many titles' contributors are looked up side by side.
    internal const int TitlesAtOnce = 3;

    // Written to media_operations.lease_owner. Fixed text, not nameof(...): it stays this value if the blueprint is renamed or moved (health pass WP16).
    internal const string LeaseOwner = "PeopleEnrichmentHostedService";

    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(6);
    private static readonly OperationClaim FirstPass = new(LeaseOwner, [MediaOperationType.EnrichmentPeople], TitlesAtOnce, Lease);
    private static readonly OperationClaim Remainder = new(LeaseOwner, [MediaOperationType.EnrichmentPeopleRemainder], TitlesAtOnce, Lease);
    private static readonly string[] WakeTypes = [MediaOperationType.EnrichmentPeople, MediaOperationType.EnrichmentPeopleRemainder];

    protected override TimeSpan FailureWait => TimeSpan.FromSeconds(10);

    protected override IReadOnlyList<string> OperationTypes => WakeTypes;

    protected override async Task<TimeSpan> PollAsync(CancellationToken stoppingToken)
    {
        using var execution = await executionGate.EnterAsync(nameof(PeopleEnrichmentHostedService), stoppingToken);
        using var poll = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, execution.PauseCancellationToken);
        var ct = poll.Token;
        // Recover contributor operations created before their queue status was explicit.
        foreach (var pending in await Operations.GetQueueAsync("people", 1000, ct))
        {
            if (pending.OperationType is MediaOperationType.EnrichmentPeople or MediaOperationType.EnrichmentPeopleRemainder && (pending.Status == "pending"
                    || (pending.Status is "leased" or "running" && pending.LeaseExpiresAt <= DateTimeOffset.UtcNow)))
            {
                await Operations.RequeueAsync(pending.Id, ct);
            }
        }
        var jobs = await ClaimAsync(FirstPass, ct);
        if (jobs.Count == 0)
        {
            // The cast beyond the first billed actors is looked up only when no first-pass contributor work is waiting.
            jobs = await ClaimAsync(Remainder, ct);
        }
        // Titles are looked up side by side: one title at a time left most of the Wikidata request allowance unused
        // (3 to 5 titles a minute in the synthetic run, #1360). Wikidata's own per-host limit still caps the requests.
        await Task.WhenAll(jobs.Select(job => RunJobAsync(job, ct, stoppingToken)));
        return jobs.Count > 0 ? TimeSpan.Zero : UntilWork;
    }

    protected override void LogPollFailure(Exception exception) => Logger.LogWarning(exception, "Contributor queue poll failed");

    private async Task RunJobAsync(MediaOperation job, CancellationToken ct, CancellationToken stoppingToken)
    {
        using var scope = scopes.CreateScope();
        var worker = scope.ServiceProvider.GetRequiredService<PersonEnrichmentWorker>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(4));
        try
        {
            if (job.EntityId is not { } entityId)
            {
                throw new InvalidOperationException("Contributor operation has no entity.");
            }
            var remainder = job.OperationType == MediaOperationType.EnrichmentPeopleRemainder;
            await worker.EnrichFromClaimsAsync(entityId, timeout.Token, remainder ? PersonPass.Remainder : PersonPass.FirstBilled);
            // The universe pass links actors to characters only for people who already exist, and it may have run before this
            // lookup finished, so the links are made again now that the people are here.
            if (!string.IsNullOrWhiteSpace(job.SubKey))
            {
                await worker.EnrichActorCharacterMappingsAsync(entityId, job.SubKey, timeout.Token);
            }
            await Operations.MarkSucceededAsync(job.Id, "Contributor lookup completed", stoppingToken);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await Operations.MarkInterruptedAsync(job.Id, "Contributor work interrupted; queued for recovery", CancellationToken.None);
            throw;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is RateLimitedDependencyException or ProviderUnavailableException)
        {
            var delay = (ex as RateLimitedDependencyException)?.RetryAfter ?? TimeSpan.FromMinutes(1);
            if (delay < TimeSpan.FromSeconds(5))
            {
                delay = TimeSpan.FromSeconds(5);
            }

            await Operations.MarkFailedRetryableForOutcomeAsync(job.Id, "Waiting for contributor provider",
                DateTimeOffset.UtcNow.Add(delay), BackgroundJobOutcomeCategory.TransientDependencyFailure, stoppingToken);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Both leasing and scheduling a retry increment AttemptCount. Preserve
            // the existing threshold, but a provider pause is not a prior content failure.
            if (job.AttemptCount >= 3 && job.PoisonAttemptCount > 0)
            {
                await Operations.MarkBlockedAsync(job.Id, "Contributor lookup needs attention after repeated failures: " + ex.Message, stoppingToken);
            }
            else
            {
                await RetryLaterAsync(job, ex.Message, TimeSpan.FromMinutes(5), stoppingToken);
            }
        }
    }
}
