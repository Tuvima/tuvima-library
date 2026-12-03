using MediaEngine.Contracts.Operations;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Enrichment;

namespace MediaEngine.Application.Enrichment;

/// <summary>
/// Owns the durable calendar for recurring enrichment. Calendar rows describe
/// future intent; actual ingestion work is created only when an item is due or
/// explicitly started by a curator.
/// </summary>
public sealed class EnrichmentRefreshScheduleService
{
    private readonly IDatabaseConnection _db;
    private readonly IConfigurationLoader _configuration;
    private readonly IPersonRepository _persons;
    private readonly ICanonicalValueRepository _canonicals;
    private readonly IMetadataHarvestingService _harvesting;
    private readonly IHydrationPipelineService _hydration;
    private readonly ISystemActivityRepository _activity;
    private readonly IExternalLookupGuard? _lookupGuard;

    public EnrichmentRefreshScheduleService(
        IDatabaseConnection db,
        IConfigurationLoader configuration,
        IPersonRepository persons,
        ICanonicalValueRepository canonicals,
        IMetadataHarvestingService harvesting,
        IHydrationPipelineService hydration,
        ISystemActivityRepository activity,
        IExternalLookupGuard? lookupGuard = null)
    {
        _lookupGuard = lookupGuard;
        _db = db;
        _configuration = configuration;
        _persons = persons;
        _canonicals = canonicals;
        _harvesting = harvesting;
        _hydration = hydration;
        _activity = activity;
    }

    public async Task<EnrichmentRefreshScheduleResponse> GetAsync(
        string? entityType,
        string? status,
        int limit,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        await SynchronizeAsync(ct).ConfigureAwait(false);

        using var conn = _db.CreateConnection();
        var rows = EnrichmentRefreshScheduleRepository.QueryScheduleRows(
            conn,
            string.IsNullOrWhiteSpace(entityType) ? null : entityType.Trim(),
            string.IsNullOrWhiteSpace(status) ? null : status.Trim(),
            Math.Clamp(limit, 1, 1000)).Select(Map).ToList();

        var now = DateTimeOffset.UtcNow;
        var summary = EnrichmentRefreshScheduleRepository.QueryScheduleSummary(
            conn,
            string.IsNullOrWhiteSpace(entityType) ? null : entityType.Trim(),
            string.IsNullOrWhiteSpace(status) ? null : status.Trim(),
            now.ToString("O"),
            now.AddDays(7).ToString("O"));
        return new EnrichmentRefreshScheduleResponse
        {
            Items = rows,
            TotalCount = summary.TotalCount,
            OverdueCount = summary.OverdueCount,
            DueNextSevenDaysCount = summary.DueNextSevenDaysCount,
            GeneratedAt = now,
        };
    }

    public async Task<EnrichmentRefreshScheduleDto?> GetForEntityAsync(
        string entityType,
        Guid entityId,
        CancellationToken ct = default)
    {
        var normalizedType = entityType.Trim();
        if (!normalizedType.Equals("Person", StringComparison.OrdinalIgnoreCase))
        {
            var target = ResolveWorkTarget(entityId);
            if (target is null)
            {
                return null;
            }

            normalizedType = "Work";
            entityId = target.EntityId;
        }
        await EnsureEntityScheduledAsync(normalizedType, entityId, ct).ConfigureAwait(false);

        using var conn = _db.CreateConnection();
        var row = EnrichmentRefreshScheduleRepository.QueryScheduleForEntity(conn, normalizedType, entityId);

        return row is null ? null : Map(row);
    }

    public async Task<EnrichmentRefreshQueuedResponse?> QueueNowAsync(
        string entityType,
        Guid entityId,
        string reason,
        CancellationToken ct = default)
    {
        var normalizedType = entityType.Trim();
        EnrichmentRefreshTarget? refreshTarget = null;
        if (!normalizedType.Equals("Person", StringComparison.OrdinalIgnoreCase))
        {
            refreshTarget = ResolveWorkTarget(entityId);
            if (refreshTarget is null)
            {
                return null;
            }

            normalizedType = "Work";
            entityId = refreshTarget.EntityId;

            // A work in a library that never looks anything up (a plain kind) is never refreshed from outside: it is skipped here,
            // not queued and marked every cycle.
            if (_lookupGuard is not null && await _lookupGuard.BlocksEntityAsync(entityId, ct).ConfigureAwait(false))
            {
                return null;
            }
        }
        await EnsureEntityScheduledAsync(normalizedType, entityId, ct).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        Guid? operationId = null;

        if (normalizedType.Equals("Person", StringComparison.OrdinalIgnoreCase))
        {
            var person = await _persons.FindByIdAsync(entityId, ct).ConfigureAwait(false);
            if (person is null)
            {
                return null;
            }

            await _harvesting.EnqueueAsync(new HarvestRequest
            {
                EntityId = person.Id,
                EntityType = EntityType.Person,
                MediaType = MediaType.Unknown,
                Hints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["name"] = person.Name,
                    ["wikidata_qid"] = person.WikidataQid ?? string.Empty,
                    ["role"] = person.IsGroup ? "Artist" : string.Join(", ", person.Roles),
                },
                PreResolvedQid = person.WikidataQid,
                IsUserResolution = reason.Equals("Manual", StringComparison.OrdinalIgnoreCase),
                SuppressReviewCreation = false,
            }, ct).ConfigureAwait(false);
        }
        else
        {
            var canonicalRows = await _canonicals.GetByEntityAsync(entityId, ct).ConfigureAwait(false);
            var hints = canonicalRows.ToDictionary(item => item.Key, item => item.Value, StringComparer.OrdinalIgnoreCase);
            hints.TryGetValue("wikidata_qid", out var qid);
            _ = Enum.TryParse<MediaType>(refreshTarget!.MediaType, true, out var mediaType);
            operationId = await _hydration.EnqueueAsync(new HarvestRequest
            {
                EntityId = entityId,
                EntityType = EntityType.Work,
                MediaType = mediaType,
                Hints = hints,
                PreResolvedQid = qid,
                SkipRetailStage = !string.IsNullOrWhiteSpace(qid),
                IsUserResolution = reason.Equals("Manual", StringComparison.OrdinalIgnoreCase),
                Pass = HydrationPass.Universe,
            }, ct).ConfigureAwait(false);
        }

        await MarkQueuedAsync(normalizedType, entityId, operationId, reason, now, ct).ConfigureAwait(false);
        await _activity.LogAsync(new SystemActivityEntry
        {
            ActionType = SystemActionType.HydrationEnqueued,
            EntityId = entityId,
            EntityType = normalizedType,
            Detail = $"{(reason.Equals("Manual", StringComparison.OrdinalIgnoreCase) ? "Manual" : "Scheduled")} enrichment refresh queued.",
            ChangesJson = System.Text.Json.JsonSerializer.Serialize(new
            {
                reason,
                operation_id = operationId,
                full_enrichment_cycle = true,
            }),
            OccurredAt = now,
        }, ct).ConfigureAwait(false);

        return new EnrichmentRefreshQueuedResponse
        {
            EntityType = normalizedType,
            EntityId = entityId,
            OperationId = operationId,
            Status = "Queued",
            Message = "The item was queued for the full enrichment cycle.",
        };
    }

    private EnrichmentRefreshTarget? ResolveWorkTarget(Guid entityId)
    {
        using var conn = _db.CreateConnection();
        return EnrichmentRefreshScheduleRepository.QueryWorkTarget(conn, entityId);
    }

    public async Task<int> QueueDueAsync(int maxItems, CancellationToken ct = default)
    {
        var due = await GetAsync(null, "Scheduled", Math.Clamp(maxItems, 1, 100), ct).ConfigureAwait(false);
        var queued = 0;
        foreach (var item in due.Items.Where(item => item.NextDueAt <= DateTimeOffset.UtcNow))
        {
            if (await QueueNowAsync(item.EntityType, item.EntityId, "Scheduled", ct).ConfigureAwait(false) is not null)
            {
                queued++;
            }
        }

        return queued;
    }

    private Task SynchronizeAsync(CancellationToken ct)
    {
        var settings = _configuration.LoadHydration();
        var personDays = Math.Max(1, settings.PersonRefreshDays);
        var mediaDays = Math.Max(1, settings.Stage3RefreshDays);
        var now = DateTimeOffset.UtcNow;
        var structuredPolicy = $"media.stage3+structured-discovery-v{StructuredDiscoveryFieldCatalog.CapabilityVersion.Replace('.', '_')}";

        return _db.ExecuteWriteAsync((conn, tx, innerCt) =>
        {
            innerCt.ThrowIfCancellationRequested();
            var people = EnrichmentRefreshScheduleRepository.QueryPeopleToSeed(conn, tx);
            foreach (var person in people)
            {
                UpsertSeed(conn, tx, "Person", person, "people", "wikidata", "people.default", personDays, now);
            }

            var works = EnrichmentRefreshScheduleRepository.QueryWorksToSeed(
                conn,
                tx,
                now.ToString("O"),
                CapabilityId.EnrichmentStructuredDiscoveryMetadata,
                StructuredDiscoveryFieldCatalog.CapabilityVersion,
                structuredPolicy);
            foreach (var work in works)
            {
                UpsertSeed(conn, tx, "Work", work, "universe", "wikidata", structuredPolicy, mediaDays, now);
            }

            EnrichmentRefreshScheduleRepository.ReleaseStaleQueuedRows(
                conn,
                tx,
                now.ToString("O"),
                now.AddHours(-24).ToString("O"));

        }, ct);
    }

    private Task EnsureEntityScheduledAsync(string entityType, Guid entityId, CancellationToken ct)
    {
        var settings = _configuration.LoadHydration();
        var now = DateTimeOffset.UtcNow;
        var structuredPolicy = $"media.stage3+structured-discovery-v{StructuredDiscoveryFieldCatalog.CapabilityVersion.Replace('.', '_')}";

        return _db.ExecuteWriteAsync((conn, tx, innerCt) =>
        {
            innerCt.ThrowIfCancellationRequested();
            if (entityType.Equals("Person", StringComparison.OrdinalIgnoreCase))
            {
                var person = EnrichmentRefreshScheduleRepository.QueryPersonSeed(conn, tx, entityId);
                if (person is not null)
                {
                    UpsertSeed(conn, tx, "Person", person, "people", "wikidata", "people.default", Math.Max(1, settings.PersonRefreshDays), now);
                }

                return;
            }

            var work = EnrichmentRefreshScheduleRepository.QueryWorkSeed(
                conn,
                tx,
                entityId,
                now.ToString("O"),
                CapabilityId.EnrichmentStructuredDiscoveryMetadata,
                StructuredDiscoveryFieldCatalog.CapabilityVersion);
            if (work is not null)
            {
                UpsertSeed(conn, tx, "Work", work, "universe", "wikidata", structuredPolicy, Math.Max(1, settings.Stage3RefreshDays), now);
            }
        }, ct);
    }

    private static void UpsertSeed(
        System.Data.IDbConnection conn,
        System.Data.IDbTransaction tx,
        string entityType,
        EnrichmentRefreshSeed seed,
        string stage,
        string provider,
        string policy,
        int intervalDays,
        DateTimeOffset now)
    {
        var lastSuccess = Parse(seed.LastSuccessAt);
        var nextDue = lastSuccess.HasValue
            ? lastSuccess.Value.AddDays(intervalDays).AddHours(StableJitterHours(seed.EntityId))
            : now;
        EnrichmentRefreshScheduleRepository.UpsertSeed(
            conn,
            tx,
            entityType,
            seed.EntityId,
            stage,
            provider,
            policy,
            intervalDays,
            lastSuccess?.ToString("O"),
            nextDue.ToString("O"),
            now.ToString("O"));
    }

    private Task MarkQueuedAsync(
        string entityType,
        Guid entityId,
        Guid? operationId,
        string reason,
        DateTimeOffset now,
        CancellationToken ct)
        => _db.ExecuteWriteAsync((conn, tx, innerCt) => EnrichmentRefreshScheduleRepository.MarkQueued(
            conn, tx, entityType, entityId, operationId, reason, now.ToString("O")), ct);

    private static EnrichmentRefreshScheduleDto Map(EnrichmentRefreshScheduleRow row) => new()
    {
        EntityType = row.EntityType,
        EntityId = row.EntityId,
        EntityName = row.EntityName,
        Stage = row.Stage,
        ProviderId = row.ProviderId,
        PolicyKey = row.PolicyKey,
        IntervalDays = row.IntervalDays,
        LastSuccessAt = Parse(row.LastSuccessAt),
        LastAttemptAt = Parse(row.LastAttemptAt),
        NextDueAt = Parse(row.NextDueAt) ?? DateTimeOffset.UtcNow,
        Status = row.Status,
        FailureCount = row.FailureCount,
        RetryAfter = Parse(row.RetryAfter),
        OperationId = row.OperationId,
        Reason = row.Reason,
    };

    private static DateTimeOffset? Parse(string? value)
        => DateTimeOffset.TryParse(value, out var parsed) ? parsed : null;

    private static int StableJitterHours(Guid entityId) => entityId.ToByteArray()[0] % 24;
}
