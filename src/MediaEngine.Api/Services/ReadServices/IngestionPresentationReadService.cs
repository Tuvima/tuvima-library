using System.Globalization;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Ingestion;
using MediaEngine.Contracts.Paging;
using MediaEngine.Domain.Entities;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.ReadServices;

namespace MediaEngine.Api.Services.ReadServices;

/// <summary>
/// Converts durable ingestion records into media-centric administration models.
/// Pipeline vocabulary is intentionally contained here rather than leaked into Razor.
/// </summary>
public sealed class IngestionPresentationReadService : IIngestionPresentationReadService
{
    private static readonly string[] ActiveStatuses =
        ["pending", "queued", "leased", "running", "processing", "active", "retry_waiting", "failed_retryable", "interrupted"];

    /// <summary>
    /// Enough in-flight rows for the Dashboard's Working now row (at most 10 shown at once) to rotate from, ordered most recently active first.
    /// </summary>
    public const int DefaultCurrentLimit = 20;

    /// <summary>The most in-flight rows a caller may ask for.</summary>
    public const int MaxCurrentLimit = 20;

    private readonly IDatabaseConnection _db;
    private readonly IIngestionQueueProgressService? _queue;
    private readonly MediaEngine.Api.Services.LocalAssets.PersonalMediaActivityRecorder? _personalMedia;
    private readonly IIdentityBypassLibraries? _bypassLibraries;
    private readonly INeedsReviewListReadService? _needsReview;
    private readonly IngestionPresentationReadRepository _reads;

    public IngestionPresentationReadService(
        IDatabaseConnection db,
        IIngestionQueueProgressService? queue = null,
        MediaEngine.Api.Services.LocalAssets.PersonalMediaActivityRecorder? personalMedia = null,
        IIdentityBypassLibraries? bypassLibraries = null,
        INeedsReviewListReadService? needsReview = null)
    {
        _db = db;
        _queue = queue;
        _personalMedia = personalMedia;
        _bypassLibraries = bypassLibraries;
        _needsReview = needsReview;
        _reads = new(db);
    }

    public async Task<IngestionPresentationSnapshotDto> GetSnapshotAsync(
        int currentLimit = DefaultCurrentLimit,
        int recentDayLimit = 3,
        int recentItemsPerDay = 9,
        bool includeUnmatchedFiles = false,
        CancellationToken ct = default)
    {
        currentLimit = Math.Clamp(currentLimit, 1, MaxCurrentLimit);
        recentDayLimit = Math.Clamp(recentDayLimit, 1, 7);
        recentItemsPerDay = Math.Clamp(recentItemsPerDay, 1, 12);

        var currentPage = await LoadCurrentGroupPageAsync(PagedRequest.From(0, currentLimit, currentLimit, MaxCurrentLimit), ct, eligibleOnly: true).ConfigureAwait(false);
        var current = currentPage.Items;
        var queue = _queue?.Current;
        var currentFactsByType = await ReadCurrentGroupFactsAsync(queue?.StartedAt, ct).ConfigureAwait(false);
        var currentFacts = new CurrentGroupFacts
        {
            TotalGroups = currentFactsByType.Sum(row => row.TotalGroups),
            ReadyGroups = currentFactsByType.Sum(row => row.ReadyGroups),
            FinishingGroups = currentFactsByType.Sum(row => row.FinishingGroups),
        };
        var recentDays = await LoadRecentDaysAsync(recentDayLimit, recentItemsPerDay, ct).ConfigureAwait(false);
        var operationFacts = await ReadCurrentOperationFactsAsync(ct).ConfigureAwait(false);
        var operationFactsByType = await ReadCurrentOperationFactsByTypeAsync(ct).ConfigureAwait(false);
        var reviewCount = await ReadNeedReviewCountAsync(includeUnmatchedFiles, ct).ConfigureAwait(false);

        var attention = new List<IngestionAttentionItemDto>();
        if (reviewCount > 0)
        {
            attention.Add(new IngestionAttentionItemDto
            {
                Kind = "review",
                Count = reviewCount,
                Label = $"{reviewCount:N0} {Pluralize("title", reviewCount)} need review",
                Description = "Missing or uncertain metadata",
                Route = "/settings/review",
            });
        }

        if (operationFacts.RetryWaiting > 0)
        {
            attention.Add(new IngestionAttentionItemDto
            {
                Kind = "provider",
                Count = operationFacts.RetryWaiting,
                Label = $"{operationFacts.RetryWaiting:N0} {Pluralize("item", operationFacts.RetryWaiting)} waiting on provider data",
                Description = "Library will retry automatically",
                // Shown on the page it would link to, so it is information, not a link.
                Route = null,
            });
        }

        if (operationFacts.Stalled > 0)
        {
            attention.Add(new IngestionAttentionItemDto
            {
                Kind = "waiting",
                Count = operationFacts.Stalled,
                Label = $"{operationFacts.Stalled:N0} {Pluralize("file", operationFacts.Stalled)} waiting",
                Description = "Not picked up yet; Library will try again",
                Route = null,
            });
        }

        if (operationFacts.TextTrackWaiting > 0)
        {
            attention.Add(new IngestionAttentionItemDto
            {
                Kind = "textTracks",
                Count = operationFacts.TextTrackWaiting,
                Label = $"{operationFacts.TextTrackWaiting:N0} lyrics or subtitles in queue",
                Description = "Fetching from providers",
                Route = null,
            });
        }

        // Working means files being added, identified or having details fetched. Titles waiting only for review and follow-up jobs
        // (preview pictures and similar) do not count: the latter are named as background work instead (spec library-activity D29).
        var backgroundWork = await ReadBackgroundWorkAsync(ct).ConfigureAwait(false);
        var isRunning = (currentPage.TotalCount ?? current.Count) > 0
            || operationFacts.Active + operationFacts.Queued + operationFacts.WorkRetryWaiting > 0;
        return new IngestionPresentationSnapshotDto
        {
            IsRunning = isRunning,
            Status = isRunning ? "active" : "idle",
            FilesDiscovered = queue?.FilesFound ?? 0,
            FilesProcessed = queue?.FilesDone ?? 0,
            LibraryGroups = currentFacts.TotalGroups,
            ReadyGroups = currentFacts.ReadyGroups,
            FinishingGroups = currentFacts.FinishingGroups,
            NeedReviewCount = reviewCount,
            ActiveOperations = operationFacts.Active,
            QueuedOperations = operationFacts.Queued,
            RetryWaitingOperations = operationFacts.RetryWaiting,
            BackgroundWork = backgroundWork,
            ByType = BuildByType(currentFactsByType, operationFactsByType),
            StartedAt = queue?.StartedAt,
            LastActivityAt = queue?.LastActivityAt ?? recentDays.FirstOrDefault()?.Items.FirstOrDefault()?.AddedAt,
            CurrentMedia = current.ToList(),
            CurrentMediaTotal = currentPage.TotalCount ?? current.Count,
            Attention = attention,
            RecentDays = recentDays,
            PersonalMediaInProgress = ReadPersonalMediaInProgress(),
            GeneratedAt = DateTimeOffset.UtcNow,
        };
    }

    // The same numbers split by media type (named as the queue names them), so the Activity page can add up only the areas chosen.
    private static List<IngestionPresentationTypeDto> BuildByType(
        IReadOnlyList<CurrentGroupFacts> groups,
        IReadOnlyList<CurrentOperationTypeFacts> operations)
    {
        var byType = new Dictionary<string, IngestionPresentationTypeDto>(StringComparer.Ordinal);
        IngestionPresentationTypeDto Of(string? rawType)
        {
            var type = NormalizeMediaType(rawType);
            if (!byType.TryGetValue(type, out var entry))
            {
                entry = new IngestionPresentationTypeDto { MediaType = type };
                byType[type] = entry;
            }

            return entry;
        }

        foreach (var row in groups)
        {
            var entry = Of(row.MediaType);
            entry.ReadyGroups += row.ReadyGroups;
        }

        foreach (var row in operations)
        {
            var entry = Of(row.MediaType);
            entry.ActiveOperations += row.Active;
            entry.QueuedOperations += row.Queued;
        }

        return byType.Values
            .Where(entry => entry.MediaType != "Unknown")
            .Where(entry => entry.ReadyGroups + entry.ActiveOperations + entry.QueuedOperations > 0)
            .OrderBy(entry => entry.MediaType, StringComparer.Ordinal)
            .ToList();
    }

    private IngestionPersonalMediaProgressDto ReadPersonalMediaInProgress()
    {
        var (photos, videos) = _personalMedia?.GetInProgress() ?? (0, 0);
        return new IngestionPersonalMediaProgressDto { Photos = photos, Videos = videos };
    }

    public async Task<PagedResponse<IngestionMediaGroupDto>> GetCurrentMediaAsync(
        int offset,
        int limit,
        CancellationToken ct = default)
    {
        var request = PagedRequest.From(offset, limit, 50, 100);
        return await LoadCurrentGroupPageAsync(request, ct, eligibleOnly: false).ConfigureAwait(false);
    }

    public async Task<PagedResponse<IngestionMediaGroupDto>> GetRecentAdditionsAsync(
        string? search,
        string? lane,
        DateTimeOffset? start,
        DateTimeOffset? end,
        int offset,
        int limit,
        string? sort = null,
        string? status = null,
        CancellationToken ct = default)
    {
        var request = PagedRequest.From(offset, limit, 50, 100);
        return await LoadHistoryGroupPageAsync(search, lane, start, end, sort, status, request, ct).ConfigureAwait(false);
    }

    public async Task<IngestionMediaGroupDto?> GetMediaGroupAsync(
        Guid groupId,
        CancellationToken ct = default)
    {
        var groups = await LoadGroupsAsync([groupId], addedOnly: false, ct).ConfigureAwait(false);
        ApplyArtworkSize(groups, "m");
        return groups.FirstOrDefault(item => item.GroupId == groupId);
    }

    public async Task<PagedResponse<IngestionMediaChildDto>> GetChildrenAsync(
        Guid groupId,
        int offset,
        int limit,
        CancellationToken ct = default)
    {
        var request = PagedRequest.From(offset, limit, 50, 250);
        var rows = await LoadRowsAsync([groupId], addedOnly: false, ct).ConfigureAwait(false);
        var children = rows
            .Where(row => PresentationGroupId(row) == groupId)
            .GroupBy(row => row.WorkId)
            .Select(group =>
            {
                var row = group.OrderByDescending(item => item.UpdatedAt).First();
                return new IngestionMediaChildDto
                {
                    Id = row.WorkId,
                    Title = MediaEngine.Domain.Services.StringHelpers
                        .FirstNonBlankOr("Untitled", row.LeafTitle, row.DetectedTitle)
                        .Trim(),
                    SequenceLabel = BuildSequenceLabel(row),
                    Status = row.ReviewCount > 0
                        ? "review"
                        : row.IsReady ? "complete" : FriendlyOperationState(row.OperationStatus),
                    DurationLabel = FormatChildDuration(row.MediaType, row.DurationLabel),
                };
            })
            .OrderBy(item => SequenceSort(item.SequenceLabel))
            .ThenBy(item => item.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return Page(children, request);
    }

    public async Task<ActivityHistorySummaryDto> GetActivitySummaryAsync(CancellationToken ct = default)
    {
        using var conn = _db.CreateConnection();
        var pending = await ReadPendingReviewCountAsync(ct).ConfigureAwait(false);
        var localToday = DateTime.Today;
        var todayStart = new DateTimeOffset(localToday, TimeZoneInfo.Local.GetUtcOffset(localToday)).ToUniversalTime();
        var tomorrowStart = todayStart.AddDays(1);
        var history = await ReadHistoryAggregateFactsAsync(conn, todayStart, tomorrowStart, ct).ConfigureAwait(false);

        return new ActivityHistorySummaryDto
        {
            ItemsAddedToday = history.ItemsAddedToday,
            ItemsNeedingFollowUp = pending,
            LastActivityAt = history.LastActivityAt,
        };
    }

    private async Task<PagedResponse<IngestionMediaGroupDto>> LoadCurrentGroupPageAsync(
        PagedRequest request,
        CancellationToken ct,
        bool eligibleOnly)
    {
        var keys = await LoadCurrentGroupKeysAsync(request.Offset, request.Limit + 1, eligibleOnly, ct).ConfigureAwait(false);
        var pageKeys = keys.Take(request.Limit).ToList();
        var groups = pageKeys.Count == 0
            ? []
            : await LoadGroupsAsync(pageKeys.Select(key => key.GroupId).Distinct().ToArray(), addedOnly: false, ct).ConfigureAwait(false);
        ApplyArtworkSize(groups, "m");

        var ordered = OrderByKeys(pageKeys, groups);
        var total = keys.FirstOrDefault()?.TotalCount ?? 0;
        var hasMore = keys.Count > request.Limit;
        return new PagedResponse<IngestionMediaGroupDto>(
            ordered,
            request.Offset,
            request.Limit,
            hasMore,
            total,
            hasMore ? (request.Offset + ordered.Count).ToString(CultureInfo.InvariantCulture) : null);
    }

    private async Task<List<IngestionRecentDayDto>> LoadRecentDaysAsync(
        int dayLimit,
        int itemLimit,
        CancellationToken ct)
    {
        var (keys, typeRows) = await _reads.ReadRecentDayRowsAsync(dayLimit, itemLimit, ct).ConfigureAwait(false);
        var typeCountsByDay = typeRows
            .GroupBy(row => row.LocalDate, StringComparer.Ordinal)
            .ToDictionary(
                day => day.Key,
                day => day
                    .GroupBy(row => NormalizeMediaType(row.MediaTypeRaw), StringComparer.Ordinal)
                    .Select(type => new IngestionTypeCountDto { MediaType = type.Key, Count = type.Sum(row => row.ItemCount) })
                    .OrderByDescending(type => type.Count)
                    .ThenBy(type => type.MediaType, StringComparer.Ordinal)
                    .ToList(),
                StringComparer.Ordinal);

        if (keys.Count == 0)
        {
            return [];
        }

        var groups = await LoadGroupsAsync(keys.Select(key => key.GroupId).Distinct().ToArray(), addedOnly: true, ct).ConfigureAwait(false);
        ApplyArtworkSize(groups, "s");
        var groupsById = groups.ToDictionary(group => group.GroupId);

        return keys
            .GroupBy(key => key.LocalDate, StringComparer.Ordinal)
            .Select(day => new IngestionRecentDayDto
            {
                Date = DateOnly.ParseExact(day.Key, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                TotalCount = day.First().TotalCount,
                TypeCounts = typeCountsByDay.GetValueOrDefault(day.Key) ?? [],
                Items = day
                    .OrderBy(key => key.GroupRank)
                    .Select(key => groupsById.GetValueOrDefault(key.GroupId))
                    .Where(item => item is not null)
                    .Cast<IngestionMediaGroupDto>()
                    .ToList(),
            })
            .OrderByDescending(day => day.Date)
            .ToList();
    }

    // The groups in flight, ordered by how actively they are being worked on, then most recently active first. With
    // eligibleOnly the Now panel's rule applies as well: a group is shown once it has a real cover and something is
    // actively happening to it.
    private Task<List<PresentationGroupKeyRow>> LoadCurrentGroupKeysAsync(
        int offset,
        int limit,
        bool eligibleOnly,
        CancellationToken ct) =>
        _reads.LoadCurrentGroupKeysAsync(offset, limit, eligibleOnly, ct);

    private async Task<PagedResponse<IngestionMediaGroupDto>> LoadHistoryGroupPageAsync(
        string? search,
        string? lane,
        DateTimeOffset? start,
        DateTimeOffset? end,
        string? sort,
        string? status,
        PagedRequest request,
        CancellationToken ct)
    {
        var keys = await LoadHistoryGroupKeysAsync(
            search,
            lane,
            start,
            end,
            request.Offset,
            request.Limit + 1,
            sort,
            status,
            ct).ConfigureAwait(false);
        var pageKeys = keys.Take(request.Limit).ToList();
        var groups = pageKeys.Count == 0
            ? []
            : await LoadGroupsAsync(pageKeys.Select(key => key.GroupId).Distinct().ToArray(), addedOnly: true, ct).ConfigureAwait(false);
        ApplyArtworkSize(groups, "m");

        var ordered = OrderByKeys(pageKeys, groups);
        var total = keys.FirstOrDefault()?.TotalCount ?? 0;
        var hasMore = keys.Count > request.Limit;
        return new PagedResponse<IngestionMediaGroupDto>(
            ordered,
            request.Offset,
            request.Limit,
            hasMore,
            total,
            hasMore ? (request.Offset + ordered.Count).ToString(CultureInfo.InvariantCulture) : null);
    }

    // The Recently Added history: every group with a file whose Work has been Ready (works.first_ready_at), one row per
    // group however many intakes its files arrived in.
    private Task<List<PresentationGroupKeyRow>> LoadHistoryGroupKeysAsync(
        string? search,
        string? lane,
        DateTimeOffset? start,
        DateTimeOffset? end,
        int offset,
        int limit,
        string? sort,
        string? status,
        CancellationToken ct) =>
        _reads.LoadHistoryGroupKeysAsync(
            search,
            NormalizeLaneFilter(lane),
            start,
            end,
            offset,
            limit,
            NormalizeHistorySort(sort),
            NormalizeHistoryStatus(status) == "added",
            ct);

    // Cards in the order of the key query; a group dropped by the placeholder-title rule leaves no gap.
    private static List<IngestionMediaGroupDto> OrderByKeys(
        IEnumerable<PresentationGroupKeyRow> keys,
        IEnumerable<IngestionMediaGroupDto> groups)
    {
        var groupsById = groups.ToDictionary(group => group.GroupId);
        return keys
            .Select(key => groupsById.GetValueOrDefault(key.GroupId))
            .Where(item => item is not null)
            .Cast<IngestionMediaGroupDto>()
            .ToList();
    }

    private async Task<List<IngestionMediaGroupDto>> LoadGroupsAsync(
        IReadOnlyCollection<Guid> groupIds,
        bool addedOnly,
        CancellationToken ct)
    {
        if (groupIds.Count == 0)
        {
            return [];
        }

        var rows = await LoadRowsAsync(groupIds, addedOnly, ct).ConfigureAwait(false);
        var operations = await LoadOperationsAsync(rows, ct).ConfigureAwait(false);

        return rows
            .GroupBy(PresentationGroupId)
            .Select(group => BuildGroup(group.Key, group.ToList(), operations))
            .Where(group => !IsPlaceholderTitle(group.Title))
            .OrderByDescending(item => item.UpdatedAt)
            .ThenBy(item => item.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // The member files of the given groups. A group is its structural identity alone (PresentationGroupSql): files that
    // arrived in separate intakes, or were scanned again later, still make one group. With addedOnly, only the files
    // whose Work has been Ready (the "Added" history) are read, so a card for Recently Added describes what was added.
    private Task<List<MediaPresentationRow>> LoadRowsAsync(
        IReadOnlyCollection<Guid> groupIds,
        bool addedOnly,
        CancellationToken ct) =>
        _reads.LoadRowsAsync(groupIds, addedOnly, _bypassLibraries?.GetLibraryIds() ?? [], ct);

    private async Task<List<PresentationOperationRow>> LoadOperationsAsync(
        IReadOnlyCollection<MediaPresentationRow> rows,
        CancellationToken ct)
    {
        var entityIds = rows
            .SelectMany(row => new Guid?[] { row.AssetId, row.WorkId, row.ParentWorkId, row.RootWorkId })
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToArray();
        if (entityIds.Length == 0)
        {
            return [];
        }

        return await _reads.LoadOperationsAsync(entityIds, ct).ConfigureAwait(false);
    }

    private static IngestionMediaGroupDto BuildGroup(
        Guid groupId,
        IReadOnlyList<MediaPresentationRow> rows,
        IReadOnlyList<PresentationOperationRow> operations)
    {
        var newest = rows.OrderByDescending(row => row.UpdatedAt).First();
        var mediaType = NormalizeMediaType(newest.MediaType);
        var memberIds = rows.SelectMany(row => new Guid?[] { row.AssetId, row.WorkId, row.ParentWorkId, row.RootWorkId })
            .Where(id => id.HasValue).Select(id => id!.Value).ToHashSet();
        var scopedOps = operations.Where(operation => operation.EntityId is { } id && memberIds.Contains(id)).ToList();
        var completed = rows
            .Where(row => row.IsReady)
            .Select(row => row.WorkId)
            .Distinct()
            .Count();
        var cover = rows.OrderByDescending(row => row.UpdatedAt).FirstOrDefault(row => row.CoverAssetId.HasValue)?.CoverAssetId;
        var needsReview = rows.Any(row => row.ReviewCount > 0 || row.IdentityState is "QidNoMatch" or "QidNeedsReview" or "RetailMatchedNeedsReview");
        // A file's own intake failure always counts. Any other failure counts only when it is no older than the group's
        // newest file: a group spans every intake (there are no runs), so a newer episode supersedes an old failure on
        // another one, while a movie whose last step failed still shows it.
        var newestArrival = rows.Max(row => row.AddedAt);
        var terminalFailure = rows.Any(row => row.OperationStatus is "failed_terminal" or "dead_lettered")
                              || scopedOps.Any(operation => operation.Status is "failed_terminal" or "dead_lettered"
                                  && operation.UpdatedAt >= newestArrival);
        // Follow-up jobs (preview pictures and similar) run after a title is usable, so they never make it "finishing" (D29).
        var hasBackgroundWork = scopedOps.Any(operation => IsActive(operation.Status)
            && !IsFileIntake(operation.OperationType)
            && !MediaOperationFollowUp.IsFollowUp(operation.OperationType));
        var intakeComplete = rows.All(row => row.IsReady);
        // A missing media tool is a wait, not a failure: it outranks adding/finishing/ready but never hides review or failed.
        var waitingForTools = rows.Any(row => row.InspectionHoldCount > 0);
        var unmatched = rows.Any(row => row.IsUnmatched) && rows.All(row => row.IsUnmatched || row.IsReady);
        var availability = needsReview ? "review"
            : terminalFailure ? "failed"
            : waitingForTools ? "waiting_for_tools"
            // A file the Engine could not match is a finished state of its own (Library setup spec D34): it stays in place, plays and
            // browses, and is looked up again later. It is not a review, and it does not sit in "adding" waiting for a match that may take weeks.
            : unmatched ? "unmatched"
            : intakeComplete ? hasBackgroundWork ? "finishing" : "ready" : "adding";

        // Only a row that is still being added says what it waits for; review, failed, waiting-for-tools and Ready rows do not.
        var waitingFor = availability == "adding" ? WaitingFor(rows) : [];

        var progressGates = BuildProgressGates(availability, scopedOps, rows, cover.HasValue);
        var completedGates = progressGates.Count(gate => gate.State == "complete");
        var currentGate = progressGates.FirstOrDefault(gate => gate.State != "complete");

        return new IngestionMediaGroupDto
        {
            GroupId = groupId,
            WorkId = groupId,
            EditionId = rows.Count == 1 ? newest.EditionId : null,
            MediaType = mediaType,
            Title = GroupTitle(mediaType, newest),
            Subtitle = GroupSubtitle(mediaType, rows),
            CoverUrl = cover is { } coverId ? $"/stream/artwork/{coverId:D}" : null,
            Availability = availability,
            StatusLabel = GroupStatus(availability, scopedOps),
            WaitingFor = waitingFor,
            ProgressPercent = progressGates.Count == 0
                ? null
                : (int)Math.Round(completedGates * 100d / progressGates.Count, MidpointRounding.AwayFromZero),
            CurrentGateKey = currentGate?.Key,
            CurrentGateLabel = currentGate?.Label,
            ProgressGates = progressGates,
            ChildCompleted = completed,
            FileCount = rows.Select(row => row.AssetId).Distinct().Count(),
            ChildExpected = null,
            ChildUnit = ChildUnit(mediaType, rows),
            DetailRoute = DetailRoute(mediaType, groupId),
            People = Facet("People", "people", scopedOps, rows.Any(row => row.PeopleCount > 0), applies: true, settled: availability == "ready"),
            Artwork = Facet("Artwork", "artwork", scopedOps, cover.HasValue, applies: true, settled: availability == "ready"),
            Metadata = Facet("Metadata", "metadata", scopedOps, intakeComplete, applies: true, settled: availability == "ready"),
            Relationships = Facet("Relationships", "relationship", scopedOps, false, applies: true, settled: availability == "ready"),
            TextTracks = Facet(mediaType == "Music" ? "Lyrics" : "Subtitles", "text", scopedOps, rows.Any(row => row.TextTrackCount > 0), applies: mediaType is "Music" or "Movies" or "TV", settled: availability == "ready"),
            // "Added" is the moment the group first became Ready (D9), the same time the Added summary and the
            // Recently Added filters use; a group not Ready yet keeps the time its files arrived.
            AddedAt = rows.Any(row => row.FirstReadyAt.HasValue)
                ? rows.Where(row => row.FirstReadyAt.HasValue).Min(row => row.FirstReadyAt!.Value)
                : rows.Min(row => row.PresentedAt ?? row.AddedAt),
            UpdatedAt = scopedOps.Select(operation => operation.UpdatedAt).Append(rows.Max(row => row.UpdatedAt)).Max(),
        };
    }

    // The Ready conditions still missing on any not-Ready Work the row covers, in the fixed order matching, placing,
    // artwork. The conditions come from WorkReadinessSql, the one definition the Ready rule itself uses.
    private static List<string> WaitingFor(IReadOnlyList<MediaPresentationRow> rows)
    {
        var notReady = rows.Where(row => !row.IsReady).ToList();
        var waiting = new List<string>(3);
        if (notReady.Any(row => !row.IsMatched))
        {
            waiting.Add(IngestionWaitingForKeys.Matching);
        }

        if (notReady.Any(row => !row.IsPlaced))
        {
            waiting.Add(IngestionWaitingForKeys.Placing);
        }

        if (notReady.Any(row => !row.HasSettledArtwork))
        {
            waiting.Add(IngestionWaitingForKeys.Artwork);
        }

        return waiting;
    }

    private static List<IngestionProgressGateDto> BuildProgressGates(
        string availability,
        IReadOnlyList<PresentationOperationRow> operations,
        IReadOnlyList<MediaPresentationRow> rows,
        bool hasPrimaryCover)
    {
        var matching = operations.Where(IsMatchingOperation).ToList();
        var enrichment = operations
            .Where(operation => !IsFileIntake(operation.OperationType) && !IsMatchingOperation(operation))
            .ToList();
        var identityStates = rows
            .Select(row => row.IdentityState)
            .Where(state => !string.IsNullOrWhiteSpace(state))
            .Select(state => state!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var gates = new List<IngestionProgressGateDto>
        {
            Gate("identified", "Identified", "complete", "Media type and library identity are known."),
        };

        if (matching.Count > 0 || identityStates.Count > 0)
        {
            gates.Add(Gate(
                "matched",
                "Matched metadata",
                ResolveMatchingGateState(matching, identityStates, availability),
                "Canonical identity and provider matching."));
        }

        var enrichmentState = identityStates.Any(IsIdentityEnriching)
            ? "active"
            : identityStates.Any(IsIdentityBeforeEnrichment)
                ? "pending"
            : !hasPrimaryCover
            ? ResolveGateState(enrichment, availability, defaultState: "active")
            : ResolveGateState(enrichment, availability, defaultState: "complete");
        if (hasPrimaryCover && enrichmentState == "complete")
        {
            enrichmentState = enrichment.Any(operation => !IsSettledOperation(operation.Status))
                ? ResolveGateState(enrichment, availability)
                : "complete";
        }

        gates.Add(Gate(
            "enriched",
            hasPrimaryCover ? "Enriching details" : "Finding cover art",
            enrichmentState,
            hasPrimaryCover
                ? "Primary cover art is ready; remaining required enrichment is settling."
                : "Waiting for the correct group-level primary cover."));

        gates.Add(Gate(
            "ready",
            "Ready in library",
            availability is "ready" or "unmatched" ? "complete"
                : availability is "review" or "failed" ? "blocked"
                : "pending",
            "Organized and available in the library."));

        // Gates may execute concurrently underneath the UI, but progress must not
        // claim a later gate as complete while an earlier required gate is open.
        var priorGateOpen = false;
        foreach (var gate in gates)
        {
            if (priorGateOpen && gate.State == "complete")
            {
                gate.State = "pending";
                gate.CompletedUnits = 0;
            }

            priorGateOpen |= gate.State != "complete";
        }

        return gates;
    }

    private static string ResolveMatchingGateState(
        IReadOnlyCollection<PresentationOperationRow> matching,
        IReadOnlyCollection<string> identityStates,
        string availability)
    {
        if (availability is "review" or "failed")
        {
            return "blocked";
        }
        if (matching.Any(operation => operation.Status is "retry_waiting" or "failed_retryable" or "interrupted"))
        {
            return "retry";
        }
        if (identityStates.Any(state => state.Equals("Queued", StringComparison.OrdinalIgnoreCase)
                                        || state.Equals("RetailSearching", StringComparison.OrdinalIgnoreCase)
                                        || state.Equals("BridgeSearching", StringComparison.OrdinalIgnoreCase)))
        {
            return "active";
        }
        if (identityStates.Any(state => state.Equals("RetailMatched", StringComparison.OrdinalIgnoreCase)
                                        || state.Equals("QidResolved", StringComparison.OrdinalIgnoreCase)
                                        || IsIdentityEnriching(state)
                                        || state.Equals("Ready", StringComparison.OrdinalIgnoreCase)
                                        || state.Equals("ReadyWithoutUniverse", StringComparison.OrdinalIgnoreCase)))
        {
            return "complete";
        }
        return ResolveGateState(matching, availability);
    }

    private static bool IsIdentityEnriching(string state) =>
        state.Equals("Hydrating", StringComparison.OrdinalIgnoreCase)
        || state.Equals("UniverseEnriching", StringComparison.OrdinalIgnoreCase);

    private static bool IsIdentityBeforeEnrichment(string state) =>
        state.Equals("Queued", StringComparison.OrdinalIgnoreCase)
        || state.Equals("RetailSearching", StringComparison.OrdinalIgnoreCase)
        || state.Equals("BridgeSearching", StringComparison.OrdinalIgnoreCase)
        || state.Equals("RetailMatched", StringComparison.OrdinalIgnoreCase);

    private static IngestionProgressGateDto Gate(string key, string label, string state, string detail) => new()
    {
        Key = key,
        Label = label,
        State = state,
        CompletedUnits = state == "complete" ? 1 : 0,
        TotalUnits = 1,
        Detail = detail,
    };

    private static string ResolveGateState(
        IReadOnlyCollection<PresentationOperationRow> operations,
        string availability,
        string defaultState = "pending")
    {
        if (availability is "review" or "failed"
            || operations.Any(operation => operation.Status is "failed_terminal" or "dead_lettered" or "blocked"))
        {
            return "blocked";
        }

        if (operations.Any(operation => operation.Status is "retry_waiting" or "failed_retryable" or "interrupted"))
        {
            return "retry";
        }

        if (operations.Any(operation => IsActive(operation.Status)))
        {
            return "active";
        }

        if (operations.Count > 0 && operations.All(operation => IsSettledOperation(operation.Status)))
        {
            return "complete";
        }

        return defaultState;
    }

    private static bool IsMatchingOperation(PresentationOperationRow operation)
    {
        var value = $"{operation.OperationType} {operation.CapabilityId} {operation.Stage}".ToLowerInvariant();
        return value.Contains("retail_match")
               || value.Contains("wikidata_bridge")
               || value.Contains("retailsearch")
               || value.Contains("retailmatched")
               || value.Contains("bridgesearch")
               || value.Contains("qidresolved")
               || value.Contains("qidnomatch")
               || value.Contains("qidneedsreview");
    }

    private static bool IsSettledOperation(string? status) => status?.ToLowerInvariant() is
        "complete" or "completed" or "succeeded" or "ready" or "readywithoutuniverse"
        or "no_result" or "not_applicable" or "missing_confirmed" or "skipped";

    private static IngestionFacetStateDto Facet(
        string label,
        string facet,
        IReadOnlyList<PresentationOperationRow> operations,
        bool hasResult,
        bool applies,
        bool settled = false)
    {
        if (!applies)
        {
            return IngestionFacetStateDto.NotApplicable(label);
        }

        var matching = operations.Where(operation => OperationFacet(operation) == facet).ToList();
        if (matching.Count == 0)
        {
            if (hasResult)
            {
                return new IngestionFacetStateDto { State = "complete", Label = $"{label} complete" };
            }

            // A Ready row has nothing more queued for this symbol: it is settled with nothing found, not "queued".
            return settled
                ? new IngestionFacetStateDto { State = "complete", Label = $"No {label.ToLowerInvariant()} found" }
                : new IngestionFacetStateDto { State = "pending", Label = $"{label} {FacetStateLabel("pending")}" };
        }
        var state = matching.Any(operation => operation.Status is "failed_terminal" or "dead_lettered")
            ? "failed"
            : matching.Any(operation => operation.Status is "retry_waiting" or "failed_retryable" or "interrupted")
                ? "attention"
                : matching.Any(operation => operation.Status is "running" or "processing" or "active")
                    ? "active"
                    : matching.Any(operation => operation.Status == "queued")
                        ? "pending"
                    : hasResult || (facet != "artwork" && matching.Any(operation => IsTerminalSuccess(operation.Status, operation.Status)))
                        ? "complete"
                        : "pending";
        if (facet == "artwork" && !hasResult && state == "pending"
            && matching.All(operation => IsTerminalSuccess(operation.Status, operation.Status)))
        {
            // The search finished without a cover. That is a settled outcome (artwork settled counts toward Ready), not
            // "does not apply".
            return new IngestionFacetStateDto { State = "complete", Label = "No artwork found" };
        }

        return new IngestionFacetStateDto { State = state, Label = $"{label} {FacetStateLabel(state)}" };
    }

    private static string OperationFacet(PresentationOperationRow operation)
    {
        var value = $"{operation.OperationType} {operation.CapabilityId} {operation.Stage}".ToLowerInvariant();
        if (value.Contains("artwork") || value.Contains("image") || value.Contains("poster") || value.Contains("cover"))
        {
            return "artwork";
        }

        if (value.Contains("people") || value.Contains("person") || value.Contains("cast") || value.Contains("credit"))
        {
            return "people";
        }

        if (value.Contains("lyric") || value.Contains("subtitle") || value.Contains("text_track") || value.Contains("text track"))
        {
            return "text";
        }

        if (value.Contains("relationship") || value.Contains("universe") || value.Contains("collection") || value.Contains("series"))
        {
            return "relationship";
        }

        if (value.Contains("metadata") || value.Contains("identity") || value.Contains("retail") || value.Contains("wikidata") || value.Contains("hydrat"))
        {
            return "metadata";
        }

        return "other";
    }

    private static Guid PresentationGroupId(MediaPresentationRow row)
    {
        var mediaType = NormalizeMediaType(row.MediaType);
        return mediaType switch
        {
            "Music" => row.ParentWorkId ?? row.WorkId,
            "TV" => row.RootWorkId ?? row.ParentWorkId ?? row.WorkId,
            "Comics" => row.ParentWorkId ?? row.WorkId,
            "Audiobooks" when row.ParentWorkId.HasValue && ParsePositiveInt(row.AudiobookPartCount).HasValue => row.ParentWorkId.Value,
            _ => row.WorkId,
        };
    }

    private static string GroupTitle(string mediaType, MediaPresentationRow row) => mediaType switch
    {
        "Music" or "Comics" => MediaEngine.Domain.Services.StringHelpers.FirstNonBlankOr("Identifying media", row.ParentTitle, row.LeafTitle, row.DetectedTitle).Trim(),
        "TV" => MediaEngine.Domain.Services.StringHelpers.FirstNonBlankOr("Identifying show", row.RootTitle, row.ParentTitle, row.LeafTitle, row.DetectedTitle).Trim(),
        "Audiobooks" when row.ParentWorkId.HasValue && ParsePositiveInt(row.AudiobookPartCount).HasValue => MediaEngine.Domain.Services.StringHelpers.FirstNonBlankOr("Identifying audiobook", row.ParentTitle, row.LeafTitle, row.DetectedTitle).Trim(),
        _ => MediaEngine.Domain.Services.StringHelpers.FirstNonBlankOr("Identifying media", row.LeafTitle, row.DetectedTitle).Trim(),
    };

    private static string? GroupSubtitle(string mediaType, IReadOnlyList<MediaPresentationRow> rows)
    {
        var newest = rows.OrderByDescending(row => row.UpdatedAt).First();
        if (mediaType == "TV")
        {
            var seasons = rows.Select(row => ParsePositiveInt(row.SeasonNumber)).Where(value => value.HasValue).Select(value => value!.Value).Distinct().Order().ToList();
            var episodeCount = rows.Select(row => row.WorkId).Distinct().Count();
            return seasons.Count switch
            {
                1 => $"Season {seasons[0]}",
                > 1 => $"{seasons.Count:N0} seasons · {episodeCount:N0} episodes added",
                _ => "TV Show",
            };
        }
        return MediaEngine.Domain.Services.StringHelpers.FirstNonBlank(newest.Creator, mediaType)?.Trim();
    }

    private static string GroupStatus(string availability, IReadOnlyList<PresentationOperationRow> operations)
    {
        if (availability == "review")
        {
            return "Needs review";
        }

        if (availability == "failed")
        {
            return "Failed";
        }

        if (availability == "waiting_for_tools")
        {
            return "Waiting for media tools";
        }

        if (availability == "unmatched")
        {
            return "Needs review";
        }

        var active = operations.Where(operation => IsActive(operation.Status)).OrderByDescending(operation => operation.UpdatedAt).FirstOrDefault();
        if (active is not null)
        {
            return OperationFacet(active) switch
            {
                "people" => "Adding people",
                "artwork" => "Finishing artwork",
                "relationship" => "Building relationships",
                "text" when $"{active.OperationType} {active.CapabilityId}".Contains("lyric", StringComparison.OrdinalIgnoreCase) => "Adding lyrics",
                "text" => "Adding subtitles",
                "metadata" => availability == "finishing" ? "Finishing details" : "Identifying",
                _ => availability == "finishing" ? "Finishing details" : "Adding",
            };
        }
        return availability switch { "ready" => "Ready", "finishing" => "Finishing details", _ => "Adding" };
    }

    private static string? ChildUnit(string mediaType, IReadOnlyList<MediaPresentationRow> rows) => mediaType switch
    {
        "Music" => "tracks",
        "TV" => "episodes",
        "Comics" => "issues",
        "Audiobooks" when rows.Select(row => row.WorkId).Distinct().Count() > 1 => "files",
        _ => null,
    };

    internal static string? DetailRoute(string mediaType, Guid groupId) => mediaType switch
    {
        "TV" => $"/details/tvshow/{groupId:D}?context=watch",
        "Music" => $"/details/musicalbum/{groupId:D}?context=listen",
        "Movies" => $"/details/work/{groupId:D}?context=watch",
        "Audiobooks" => $"/details/work/{groupId:D}?context=listen",
        "Books" => $"/details/work/{groupId:D}?context=read",
        "Comics" => $"/details/work/{groupId:D}?context=comics",
        _ => $"/details/work/{groupId:D}",
    };

    private static string BuildSequenceLabel(MediaPresentationRow row)
    {
        var mediaType = NormalizeMediaType(row.MediaType);
        return mediaType switch
        {
            "TV" when ParsePositiveInt(row.EpisodeNumber) is { } episode => $"E{episode:00}",
            "Music" when ParsePositiveInt(row.TrackNumber) is { } track => track.ToString(CultureInfo.InvariantCulture),
            "Comics" when !string.IsNullOrWhiteSpace(row.IssueNumber) => $"#{row.IssueNumber}",
            _ => "",
        };
    }

    private static string? FormatChildDuration(string mediaType, string? rawDuration)
    {
        if (string.IsNullOrWhiteSpace(rawDuration))
        {
            return null;
        }

        if (NormalizeMediaType(mediaType) is not ("Music" or "Audiobooks"))
        {
            return rawDuration;
        }

        if (!double.TryParse(rawDuration, NumberStyles.Float, CultureInfo.InvariantCulture, out var minutes) || minutes <= 0)
        {
            return rawDuration;
        }

        var duration = TimeSpan.FromSeconds(Math.Round(minutes * 60d, MidpointRounding.AwayFromZero));
        return duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}"
            : $"{duration.Minutes}:{duration.Seconds:00}";
    }

    // Counts the groups of the live set: those still in flight, plus (while the Engine has an active period) those that
    // became Ready since it began, so the numbers say how the current run is going without any run record.
    // One row per media type; the snapshot's totals are their sums.
    private Task<IReadOnlyList<CurrentGroupFacts>> ReadCurrentGroupFactsAsync(DateTimeOffset? periodStart, CancellationToken ct) =>
        _reads.ReadCurrentGroupFactsAsync(periodStart, ct);

    private static Task<HistoryAggregateFacts> ReadHistoryAggregateFactsAsync(
        Microsoft.Data.Sqlite.SqliteConnection conn,
        DateTimeOffset todayStart,
        DateTimeOffset tomorrowStart,
        CancellationToken ct) =>
        IngestionPresentationReadRepository.ReadHistoryAggregateFactsAsync(conn, todayStart, tomorrowStart, ct);

    private static double SequenceSort(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return double.MaxValue;
        }

        var numeric = new string(value.Where(character => char.IsDigit(character) || character == '.').ToArray());
        return double.TryParse(numeric, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : double.MaxValue;
    }

    private Task<CurrentOperationFacts> ReadCurrentOperationFactsAsync(CancellationToken ct) =>
        _reads.ReadCurrentOperationFactsAsync(DateTimeOffset.UtcNow.Subtract(StaleQueuedAfter).ToString("O"), ct);

    // Active and queued work per media type: an operation takes the type of the Work (or of the file's Work) it points at, an identity
    // job its own type. An operation that points at nothing yet has no type and belongs to no area.
    // Finished rows are filtered inside each inner SELECT so they never reach the type lookup or the union.
    private Task<IReadOnlyList<CurrentOperationTypeFacts>> ReadCurrentOperationFactsByTypeAsync(CancellationToken ct) =>
        _reads.ReadCurrentOperationFactsByTypeAsync(DateTimeOffset.UtcNow.Subtract(StaleQueuedAfter).ToString("O"), ct);

    // Follow-up jobs still open (preview pictures and similar), one entry per kind with its plain name and how many things it is for.
    private async Task<List<IngestionBackgroundWorkDto>> ReadBackgroundWorkAsync(CancellationToken ct)
    {
        var rows = await _reads.ReadBackgroundWorkRowsAsync(ct).ConfigureAwait(false);

        return rows
            .Select(row => (Row: row, Description: MediaOperationFollowUp.Describe(row.OperationType)))
            .Where(entry => entry.Description is not null && entry.Row.Total > 0)
            .Select(entry => new IngestionBackgroundWorkDto
            {
                Key = entry.Row.OperationType,
                Label = entry.Description!.Label,
                Count = entry.Row.Total,
                Noun = entry.Row.Total == 1 ? entry.Description.NounOne : entry.Description.NounMany,
            })
            .OrderBy(work => work.Label, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>A queued file nobody has touched for this long no longer holds the whole queue "working"; it is shown as waiting.</summary>
    private static readonly TimeSpan StaleQueuedAfter = TimeSpan.FromMinutes(10);

    // The one "need review" number (spec library-activity D28): worked out by the Needs Review list's own count, so the Activity card, the
    // Needs Review tab and the administrator banner can never disagree. A host that registers no list service (a bare read-model test) falls
    // back to the review-queue rows the list is built from.
    private async Task<int> ReadNeedReviewCountAsync(bool includeUnmatchedFiles, CancellationToken ct)
    {
        if (_needsReview is null)
        {
            return await ReadPendingReviewCountAsync(ct).ConfigureAwait(false);
        }

        return (await _needsReview.CountAsync(includeUnmatchedFiles, ct).ConfigureAwait(false)).PendingCount;
    }

    private Task<int> ReadPendingReviewCountAsync(CancellationToken ct) =>
        // The number the Needs Review list shows: Wikidata-only items (matched, only the Wikidata link missing) are neither listed nor counted.
        _reads.ReadPendingReviewCountAsync(NeedsReviewGrouping.HiddenTriggers, NeedsReviewGrouping.CanonicalShownTypes, ct);

    private static PagedResponse<T> Page<T>(IReadOnlyList<T> items, PagedRequest request)
    {
        var page = items.Skip(request.Offset).Take(request.Limit + 1).ToList();
        return PagedResponse<T>.FromPage(page, request, items.Count);
    }

    private static void ApplyArtworkSize(IEnumerable<IngestionMediaGroupDto> groups, string size)
    {
        foreach (var group in groups)
        {
            if (string.IsNullOrWhiteSpace(group.CoverUrl))
            {
                continue;
            }

            var parts = group.CoverUrl.Split('?', 2);
            List<string> query = parts.Length == 1
                ? []
                : parts[1]
                    .Split('&', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(value => !value.StartsWith("size=", StringComparison.OrdinalIgnoreCase))
                    .ToList();
            query.Add($"size={size}");
            group.CoverUrl = $"{parts[0]}?{string.Join('&', query)}";
        }
    }

    private static bool IsActive(string? status) => !string.IsNullOrWhiteSpace(status) && ActiveStatuses.Contains(status, StringComparer.OrdinalIgnoreCase);
    private static bool IsFileIntake(string? operationType) => operationType?.Equals("ingestion.file", StringComparison.OrdinalIgnoreCase) == true;
    private static bool IsTerminalSuccess(string? first, string? second) => new[] { first, second }.Any(value => value is not null && value.ToLowerInvariant() is "complete" or "completed" or "succeeded" or "ready" or "readywithoutuniverse" or "registered");
    private static string FriendlyOperationState(string? status) => status switch { "running" or "processing" or "active" => "active", "failed_terminal" or "dead_lettered" => "failed", "retry_waiting" or "failed_retryable" => "waiting", _ => "pending" };
    private static string FacetStateLabel(string state) => state switch { "complete" => "complete", "active" => "in progress", "attention" => "waiting to retry", "failed" => "failed", "pending" => "queued", _ => state };

    private static string NormalizeMediaType(string? value)
    {
        var normalized = value?.Trim().ToLowerInvariant() ?? "";
        if (normalized.Contains("audio") && normalized.Contains("book"))
        {
            return "Audiobooks";
        }

        if (normalized.Contains("comic"))
        {
            return "Comics";
        }

        if (normalized is "tv" or "television" or "tv shows" or "show" or "shows")
        {
            return "TV";
        }

        if (normalized is "movie" or "movies" or "film" or "films")
        {
            return "Movies";
        }

        if (normalized is "music" or "album" or "albums" or "track" or "tracks" or "song" or "songs")
        {
            return "Music";
        }

        if (normalized is "book" or "books" or "ebook" or "ebooks" or "epub" or "pdf")
        {
            return "Books";
        }

        return string.IsNullOrWhiteSpace(value) ? "Unknown" : value.Trim();
    }

    private static string? NormalizeLaneFilter(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Equals("all", StringComparison.OrdinalIgnoreCase)
            ? null
            : value.Trim().ToLowerInvariant();

    // Only "added" narrows the history; absent or unknown values keep every group, like lane and sort.
    private static string? NormalizeHistoryStatus(string? value) =>
        string.Equals(value?.Trim(), "added", StringComparison.OrdinalIgnoreCase) ? "added" : null;

    private static string NormalizeHistorySort(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            "oldest" => "oldest",
            "title" => "title",
            "media" => "media",
            _ => "newest",
        };

    private static bool IsPlaceholderTitle(string? value) => value is null
        || value.Equals("Identifying media", StringComparison.OrdinalIgnoreCase)
        || value.Equals("Identifying show", StringComparison.OrdinalIgnoreCase)
        || value.Equals("Identifying audiobook", StringComparison.OrdinalIgnoreCase);

    private static int? ParsePositiveInt(string? value) => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0 ? parsed : null;
    private static string Pluralize(string word, int count) => count == 1 ? word : $"{word}s";
}
