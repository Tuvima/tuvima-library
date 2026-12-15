namespace MediaEngine.Domain.Contracts;

/// <summary>The sorts of run Library records (spec library-activity D21).</summary>
public static class ActivityRunKinds
{
    public const string Added = "added";
    public const string Updated = "updated";
    public const string Fixed = "fixed";
    public const string Removed = "removed";

    public static bool IsKnown(string? kind) => kind is Added or Updated or Fixed or Removed;
}

/// <summary>The states of a run: Active while items still join it, then Completed.</summary>
public static class ActivityRunStatuses
{
    public const string Active = "active";
    public const string Completed = "completed";
    public const string Failed = "failed";
}

/// <summary>One run: a scan, refresh, fix or removal in one library, with the titles it touched.</summary>
public sealed record ActivityRunRecord(
    Guid Id,
    string LibraryId,
    string Kind,
    string Status,
    bool IsFirstRun,
    DateTimeOffset StartedAt,
    DateTimeOffset LastActivityAt,
    DateTimeOffset? EndedAt,
    int ItemCount,
    Guid? ScanId = null)
{
    /// <summary>The History entry this run belongs to: the runs opened in the same scan share it; a run with none is its own entry.</summary>
    public Guid EntryId => ScanId ?? Id;
}

/// <summary>One title a run touched, with the key the stacking rule groups it under (one tile per show, album, folder or title).</summary>
public sealed record ActivityRunItemRecord(
    Guid Id,
    Guid RunId,
    Guid? WorkId,
    Guid? AssetId,
    string MediaType,
    string Title,
    string GroupKey,
    string GroupTitle,
    Guid? GroupWorkId,
    DateTimeOffset CreatedAt,
    long SizeBytes = 0);

/// <summary>A run with the number of items it touched per media type, for the History entry's plain count.</summary>
public sealed record ActivityRunSummary(ActivityRunRecord Run, IReadOnlyDictionary<string, int> CountsByMediaType);

/// <summary>
/// What the History list asks for: a month, kinds, a date range, a title search and the area chips (D31). <c>MediaTypes</c> is the chosen area's
/// media types: a batch with nothing of them is left out, and a mixed batch is counted and drawn from those items only.
/// </summary>
public sealed record ActivityRunQuery(
    IReadOnlyCollection<string>? LibraryIds = null,
    IReadOnlyCollection<string>? Kinds = null,
    DateTimeOffset? From = null,
    DateTimeOffset? To = null,
    string? Search = null,
    bool NewestFirst = true,
    int Offset = 0,
    int Limit = 200,
    IReadOnlyCollection<string>? MediaTypes = null);

/// <summary>The part of one History entry the page is showing (D31): the chosen libraries and the chosen area's media types. Null or empty means all of it.</summary>
public sealed record ActivityRunScope(
    IReadOnlyCollection<string>? LibraryIds = null,
    IReadOnlyCollection<string>? MediaTypes = null);

/// <summary>One stacked tile inside an opened run: all the episodes of one show, the tracks of one album, or a single title.</summary>
public sealed record ActivityRunGroup(
    string GroupKey,
    string GroupTitle,
    string MediaType,
    Guid? GroupWorkId,
    Guid? FirstWorkId,
    Guid? FirstAssetId,
    int ItemCount,
    long SizeBytes = 0);

/// <summary>One file inside an opened batch's collection row (a folder of videos): its title and size on disk when it arrived.</summary>
public sealed record ActivityRunFile(Guid? WorkId, Guid? AssetId, string Title, long SizeBytes);

/// <summary>The library's own question: what asset belongs to which library, and where does its file live (for the Videos folder rule).</summary>
public sealed record ActivityAssetContext(string? LibraryId, string? FilePath);

/// <summary>
/// Storage for activity runs (spec library-activity WP1). The recorder decides when a run opens and closes; this only reads and writes.
/// </summary>
public interface IActivityRunStore
{
    /// <summary>The newest active run of this kind in this library whose last item joined at or after <paramref name="notBefore"/>, or null.</summary>
    Task<ActivityRunRecord?> FindOpenRunAsync(string libraryId, string kind, DateTimeOffset notBefore, CancellationToken ct = default);

    /// <summary>The scan id of the newest active run of this kind in any library whose last item joined at or after <paramref name="notBefore"/>, or null.</summary>
    Task<Guid?> FindOpenScanIdAsync(string kind, DateTimeOffset notBefore, CancellationToken ct = default);

    /// <summary>
    /// When this library's initial import started: the start of its earliest run, provided every run it has is a first run. Null when it has no
    /// runs, or once a later (non-first) run exists, meaning the initial import is over (D14).
    /// </summary>
    Task<DateTimeOffset?> GetInitialImportStartAsync(string libraryId, CancellationToken ct = default);

    /// <summary>True when this library has ever had a run (so the next one is not its first).</summary>
    Task<bool> LibraryHasRunsAsync(string libraryId, CancellationToken ct = default);

    Task InsertRunAsync(ActivityRunRecord run, CancellationToken ct = default);

    /// <summary>Adds one item to a run and moves the run's last activity and count forward.</summary>
    Task AddItemAsync(ActivityRunItemRecord item, DateTimeOffset at, CancellationToken ct = default);

    /// <summary>Completes every active run whose last item joined before <paramref name="quietBefore"/>; returns how many closed.</summary>
    Task<int> CompleteQuietRunsAsync(DateTimeOffset quietBefore, CancellationToken ct = default);

    /// <summary>
    /// Completes every run still active and marks it as cut off by the Engine stopping (D30), so the restart can pick it up again; returns how many.
    /// </summary>
    Task<int> CompleteInterruptedRunsAsync(CancellationToken ct = default);

    /// <summary>Reopens every run of this kind that the Engine's stopping cut off, so titles picked up again join it (D30); returns how many.</summary>
    Task<int> ReopenInterruptedRunsAsync(string kind, CancellationToken ct = default);

    /// <summary>Forgets the cut-off mark on every run: the Engine has been idle long enough that the next files are a new drop; returns how many.</summary>
    Task<int> ClearInterruptedAsync(CancellationToken ct = default);

    Task<ActivityAssetContext?> GetAssetContextAsync(Guid assetId, CancellationToken ct = default);

    /// <summary>The runs that match, with counts per media type, newest or oldest first. Offset and limit count distinct scan entries.</summary>
    Task<IReadOnlyList<ActivityRunSummary>> ListRunsAsync(ActivityRunQuery query, CancellationToken ct = default);

    /// <summary>The first groups of each visible scan, limited independently per entry.</summary>
    Task<ILookup<Guid, ActivityRunGroup>> ListCoversAsync(IReadOnlyList<Guid> entryIds, ActivityRunScope scope, int limit, CancellationToken ct = default);

    Task<ActivityRunRecord?> GetRunAsync(Guid entryId, CancellationToken ct = default);

    /// <summary>One History entry's items (every run in that scan) as stacked groups (D12), optionally narrowed to the chosen libraries and area (D31), a page at a time.</summary>
    Task<IReadOnlyList<ActivityRunGroup>> ListGroupsAsync(Guid entryId, ActivityRunScope? scope, int offset, int limit, CancellationToken ct = default);

    /// <summary>The files of one stacked group (a folder of videos) in one History entry, in arrival order, at most <paramref name="limit"/> of them (the batch list's expanded collection row).</summary>
    Task<IReadOnlyList<ActivityRunFile>> ListGroupFilesAsync(Guid entryId, string groupKey, ActivityRunScope? scope, int limit, CancellationToken ct = default);

    /// <summary>Every title that matches a search, with each run it appears in and how many items that run added (D18).</summary>
    Task<IReadOnlyList<ActivityTitleHit>> SearchTitlesAsync(ActivityRunQuery query, CancellationToken ct = default);

    /// <summary>The newest Completed or Active run end per library; used for "Last completed scan …".</summary>
    Task<DateTimeOffset?> GetLastCompletedAsync(IReadOnlyCollection<string>? libraryIds, CancellationToken ct = default);

    /// <summary>Deletes runs that started before <paramref name="olderThan"/> (D20); returns how many.</summary>
    Task<int> PurgeAsync(DateTimeOffset olderThan, CancellationToken ct = default);

    /// <summary>
    /// The Works added by a later (not first) run that ended, or is still open, within the New window (D14).
    /// </summary>
    Task<IReadOnlySet<Guid>> GetNewWorkIdsAsync(IReadOnlyCollection<Guid> workIds, DateTimeOffset newSince, CancellationToken ct = default);
}

/// <summary>One run in which a searched title (a show, album or single title) was added, with how much.</summary>
public sealed record ActivityTitleHit(
    string GroupKey,
    string GroupTitle,
    string MediaType,
    Guid? GroupWorkId,
    Guid? FirstWorkId,
    Guid EntryId,
    string LibraryId,
    string Kind,
    DateTimeOffset StartedAt,
    int ItemCount);
