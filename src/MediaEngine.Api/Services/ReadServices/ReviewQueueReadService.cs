using MediaEngine.Api.Services.Display;
using MediaEngine.Application.ReadModels;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Review;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.ReadServices;

namespace MediaEngine.Api.Services.ReadServices;

public sealed class ReviewQueueReadService : IReviewQueueReadService
{
    private readonly ReviewQueueReadRepository _reads;
    private readonly IImportFolderService? _importFolders;
    private readonly IConfigurationLoader? _configuration;

    public ReviewQueueReadService(
        IDatabaseConnection db,
        IImportFolderService? importFolders = null,
        IConfigurationLoader? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        _reads = new ReviewQueueReadRepository(db);
        _importFolders = importFolders;
        _configuration = configuration;
    }

    public Task<IReadOnlyList<ReviewItemDto>> GetPendingAsync(int limit, CancellationToken ct = default)
        => GetPendingCoreAsync(limit, null, ReviewStatus.Pending, null, ct);

    public Task<IReadOnlyList<ReviewItemDto>> GetPendingForLibraryAsync(int limit, string libraryId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(libraryId);
        return GetPendingCoreAsync(limit, libraryId.Trim(), ReviewStatus.Pending, null, ct);
    }

    public Task<IReadOnlyList<ReviewItemDto>> GetKeptAsync(int limit, string? libraryId, CancellationToken ct = default)
        => GetPendingCoreAsync(limit, string.IsNullOrWhiteSpace(libraryId) ? null : libraryId.Trim(), ReviewStatus.Dismissed, ReviewStatus.KeptByUser, ct);

    public async Task<int> GetKeptCountAsync(string? libraryId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        return await _reads.CountKeptAsync(
            libraryId, NeedsReviewGrouping.HiddenTriggers, NeedsReviewGrouping.CanonicalShownTypes, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyDictionary<string, int>> GetPendingCountsByLibraryAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        return await _reads.CountPendingByLibraryAsync(
            NeedsReviewGrouping.HiddenTriggers, NeedsReviewGrouping.CanonicalShownTypes, ct).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<ReviewItemDto>> GetPendingCoreAsync(int limit, string? libraryId, string status, string? resolvedBy, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var items = await _reads.ReadItemsAsync(limit, libraryId, status, resolvedBy, ct).ConfigureAwait(false);

        var importPath = _importFolders?.GetImportPath();
        var managedRoots = ManagedFolderRoots();
        var result = new List<ReviewItemDto>(items.Count);
        foreach (var item in items)
        {
            var row = item.Row;
            var entry = ToEntry(row);
            result.Add(ToContract(
                entry, row.MediaType, row.EntityTitle, ResolveCoverUrl(row), item.BridgeIdentifiers, item.DetectedFacts,
                IsFromImportFolder(importPath, row.FilePath),
                IsFromMerge(managedRoots, row.FilePath),
                row.LibraryId));
        }

        return result;
    }

    public async Task<ReviewItemDto?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var item = await _reads.ReadItemAsync(id, ct).ConfigureAwait(false);
        if (item is null)
        {
            return null;
        }

        var row = item.Row;
        var entry = ToEntry(row);
        return ToContract(
            entry, row.MediaType, row.EntityTitle, ResolveCoverUrl(row), item.BridgeIdentifiers, item.DetectedFacts,
            IsFromImportFolder(_importFolders?.GetImportPath(), row.FilePath),
            IsFromMerge(ManagedFolderRoots(), row.FilePath),
            row.LibraryId);
    }

    public async Task<int> GetPendingCountAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        return await _reads.CountPendingAsync(
            NeedsReviewGrouping.HiddenTriggers, NeedsReviewGrouping.CanonicalShownTypes, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ReviewReasonCount>> GetPendingReasonCountsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var rows = await _reads.ReadPendingReasonCountsAsync(
            NeedsReviewGrouping.HiddenTriggers, NeedsReviewGrouping.CanonicalShownTypes, ct).ConfigureAwait(false);

        return rows
            .Select(row => new ReviewReasonCount(row.Trigger, row.Detail, ToInt(row.Count)))
            .ToList();
    }

    private static ReviewQueueEntry ToEntry(ReviewDisplayRow row) => new()
    {
        Id = row.Id,
        EntityId = row.EntityId,
        EntityType = row.EntityType,
        Trigger = row.Trigger,
        Status = row.Status,
        ProposedCollectionId = row.ProposedCollectionId,
        ConfidenceScore = row.ConfidenceScore,
        CandidatesJson = row.CandidatesJson,
        Detail = row.Detail,
        CreatedAt = ParseDate(row.CreatedAt) ?? DateTimeOffset.UtcNow,
        ResolvedAt = ParseDate(row.ResolvedAt),
        ResolvedBy = row.ResolvedBy,
        SourceOperationId = row.SourceOperationId,
        SourceCapabilityId = row.SourceCapabilityId,
        SourceCapabilitySubKey = row.SourceCapabilitySubKey,
        ReviewReadyAt = ParseDate(row.ReviewReadyAt),
        AutomationCompletedAt = ParseDate(row.AutomationCompletedAt),
    };

    private static ReviewItemDto ToContract(
        ReviewQueueEntry entry,
        string? mediaType,
        string? entityTitle,
        string? coverUrl,
        Dictionary<string, string> bridgeIdentifiers,
        Dictionary<string, string> detectedFacts,
        bool fromImportFolder,
        bool fromMerge,
        string? libraryId) => new()
        {
            Id = entry.Id,
            EntityId = entry.EntityId,
            EntityType = entry.EntityType,
            Trigger = entry.Trigger,
            Status = entry.Status,
            ProposedCollectionId = entry.ProposedCollectionId,
            ConfidenceScore = entry.ConfidenceScore,
            CandidatesJson = entry.CandidatesJson,
            Detail = entry.Detail,
            CreatedAt = entry.CreatedAt,
            ResolvedAt = entry.ResolvedAt,
            ResolvedBy = entry.ResolvedBy,
            SourceOperationId = entry.SourceOperationId,
            SourceCapabilityId = entry.SourceCapabilityId,
            SourceCapabilitySubKey = entry.SourceCapabilitySubKey,
            MediaType = mediaType,
            EntityTitle = entityTitle,
            CoverUrl = coverUrl,
            BridgeIdentifiers = bridgeIdentifiers,
            DetectedFacts = detectedFacts,
            FromImportFolder = fromImportFolder,
            FromMerge = fromMerge,
            LibraryId = string.IsNullOrWhiteSpace(libraryId) ? null : libraryId,
        };

    // A provider's web link never reaches the browser. Items in review often have no saved copy yet, so the work's
    // cover route is preferred: it serves the Engine's copy when there is one and otherwise fetches the image itself.
    private static string? ResolveCoverUrl(ReviewDisplayRow row)
    {
        if (!DisplayArtworkUrlResolver.IsExternalProviderUrl(row.CoverUrl))
        {
            return row.CoverUrl;
        }

        if (row.WorkId is Guid workId)
        {
            return $"/stream/entity/work/{workId:D}/cover";
        }

        return row.AssetId is Guid assetId ? DisplayArtworkUrlResolver.Resolve(row.CoverUrl, assetId, "cover", state: null) : null;
    }

    private static bool IsFromImportFolder(string? importPath, string? filePath) =>
        !string.IsNullOrWhiteSpace(importPath)
        && !string.IsNullOrWhiteSpace(filePath)
        && ImportFolderRules.IsInside(importPath, filePath);

    /// <summary>The folders Tuvima manages, read once per request. Path-based, so it does not depend on how the file got there.</summary>
    private List<string> ManagedFolderRoots() =>
        _configuration?.LoadLibraries().Libraries
            .SelectMany(library => library.Sources)
            .Where(source => source.IsManaged && !string.IsNullOrWhiteSpace(source.Path))
            .Select(source => source.Path)
            .ToList()
        ?? [];

    private static bool IsFromMerge(List<string> managedRoots, string? filePath) =>
        !string.IsNullOrWhiteSpace(filePath)
        && managedRoots.Any(root => FolderMergeFolders.IsInsideHoldingFolder(root, filePath));

    private static DateTimeOffset? ParseDate(string? value) =>
        DateTimeOffset.TryParse(value, out var parsed) ? parsed : null;

    private static int ToInt(long value) =>
        value > int.MaxValue ? int.MaxValue : (int)Math.Max(0, value);
}
