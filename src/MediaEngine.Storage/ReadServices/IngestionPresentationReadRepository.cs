using System.Data;
using Dapper;
using MediaEngine.Domain.Entities;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage.ReadServices;

public sealed class MediaPresentationRow
{
    public Guid LogId { get; set; }
    public Guid AssetId { get; set; }
    public Guid EditionId { get; set; }
    public Guid WorkId { get; set; }
    public Guid? ParentWorkId { get; set; }
    public Guid? RootWorkId { get; set; }
    public string MediaType { get; set; } = "Unknown";
    public string? DetectedTitle { get; set; }
    public string? LeafTitle { get; set; }
    public string? ParentTitle { get; set; }
    public string? RootTitle { get; set; }
    public string? Creator { get; set; }
    public string? SeasonNumber { get; set; }
    public string? EpisodeNumber { get; set; }
    public string? TrackNumber { get; set; }
    public string? IssueNumber { get; set; }
    public string? AudiobookPartCount { get; set; }
    public string? DurationLabel { get; set; }
    public bool IsReady { get; set; }
    public bool IsMatched { get; set; }
    public bool IsPlaced { get; set; }
    public bool HasSettledArtwork { get; set; }
    public string? IdentityState { get; set; }
    public bool IsUnmatched { get; set; }
    public string? LogStatus { get; set; }
    public string? OperationStatus { get; set; }
    public string? OperationStage { get; set; }
    public DateTimeOffset? PresentedAt { get; set; }
    public DateTimeOffset? FirstReadyAt { get; set; }
    public DateTimeOffset AddedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int ReviewCount { get; set; }
    public int PeopleCount { get; set; }
    public int TextTrackCount { get; set; }
    public int InspectionHoldCount { get; set; }
    public Guid? CoverAssetId { get; set; }
}

public sealed class PresentationGroupKeyRow
{
    public Guid GroupId { get; set; }
    public int TotalCount { get; set; }
}

public sealed class RecentDayTypeCountRow
{
    public string LocalDate { get; set; } = "";
    public string? MediaTypeRaw { get; set; }
    public int ItemCount { get; set; }
}

public sealed class RecentDayGroupKeyRow
{
    public Guid GroupId { get; set; }
    public string LocalDate { get; set; } = "";
    public int TotalCount { get; set; }
    public int GroupRank { get; set; }
}

public sealed class HistoryAggregateFacts
{
    public int ItemsAddedToday { get; set; }
    public DateTimeOffset? LastActivityAt { get; set; }
}

public sealed class CurrentGroupFacts
{
    public string? MediaType { get; set; }
    public int TotalGroups { get; set; }
    public int ReadyGroups { get; set; }
    public int FinishingGroups { get; set; }
}

public sealed class PresentationOperationRow
{
    public Guid? EntityId { get; set; }
    public string OperationType { get; set; } = "";
    public string? CapabilityId { get; set; }
    public string Status { get; set; } = "";
    public string? Stage { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class CurrentOperationTypeFacts { public string? MediaType { get; set; } public int Active { get; set; } public int Queued { get; set; } }

public sealed class BackgroundWorkRow { public string OperationType { get; set; } = string.Empty; public int Total { get; set; } }
public sealed class CurrentOperationFacts { public int Active { get; set; } public int Queued { get; set; } public int Stalled { get; set; } public int RetryWaiting { get; set; } public int WorkRetryWaiting { get; set; } public int TextTrackWaiting { get; set; } }

/// <summary>
/// The query text behind the ingestion presentation read model (Activity and Recently Added): groups are the
/// structural identity of what was added, never an intake or run record.
/// </summary>
public sealed class IngestionPresentationReadRepository(IDatabaseConnection db)
{
    public Task<(List<RecentDayGroupKeyRow> Keys, List<RecentDayTypeCountRow> TypeRows)> ReadRecentDayRowsAsync(
        int dayLimit,
        int itemLimit,
        CancellationToken ct)
    {
        using var conn = db.CreateConnection();
        // One row per group per local day, from each file's own first-Ready time: a show that got episodes on two days
        // appears on both, counted by the episodes added on each.
        var dayScopeCtes = $"""
            {LatestLogsCte},
            {LatestFileOperationsCte},
            dated AS (
                SELECT {PresentationGroupSql} AS GroupId,
                       DATE({AddedAtSql}, 'localtime') AS LocalDate,
                       MAX(COALESCE(lfo.updated_at, ll.updated_at, ll.created_at)) AS UpdatedAt,
                       MAX({NormalizedMediaTypeSql}) AS MediaTypeRaw,
                       COUNT(DISTINCT w.id) AS LeafCount
                FROM latest_logs ll
                JOIN media_assets ma ON ma.id = ll.media_asset_id
                JOIN editions e ON e.id = ma.edition_id
                JOIN works w ON w.id = e.work_id
                LEFT JOIN works p ON p.id = w.parent_work_id
                LEFT JOIN works gp ON gp.id = p.parent_work_id
                LEFT JOIN latest_file_operations lfo ON lfo.entity_id = ll.media_asset_id
                WHERE {AddedAtSql} IS NOT NULL
                  AND {PresentationTitleSql}
                GROUP BY {PresentationGroupSql}, DATE({AddedAtSql}, 'localtime')
            )
            """;
        var keys = (conn.Query<RecentDayGroupKeyRow>(new CommandDefinition($"""
            WITH {dayScopeCtes},
            ranked AS (
                SELECT GroupId,
                       LocalDate,
                       COUNT(*) OVER (PARTITION BY LocalDate) AS TotalCount,
                       ROW_NUMBER() OVER (PARTITION BY LocalDate ORDER BY UpdatedAt DESC, HEX(GroupId)) AS GroupRank,
                       DENSE_RANK() OVER (ORDER BY LocalDate DESC) AS DayRank
                FROM dated
                WHERE LocalDate IS NOT NULL
            )
            SELECT GroupId, LocalDate, TotalCount, GroupRank
            FROM ranked
            WHERE DayRank <= @dayLimit AND GroupRank <= @itemLimit
            ORDER BY LocalDate DESC, GroupRank;
            """, new { dayLimit, itemLimit }, cancellationToken: ct))).AsList();

        // Per-type counts cover every group of the day, not just the capped preview above, so the Added summary is complete.
        var typeRows = (conn.Query<RecentDayTypeCountRow>(new CommandDefinition($"""
            WITH {dayScopeCtes}
            SELECT LocalDate, MediaTypeRaw, SUM(LeafCount) AS ItemCount
            FROM dated
            WHERE LocalDate IS NOT NULL
              AND LocalDate IN (SELECT DISTINCT LocalDate FROM dated WHERE LocalDate IS NOT NULL ORDER BY LocalDate DESC LIMIT @dayLimit)
            GROUP BY LocalDate, MediaTypeRaw;
            """, new { dayLimit }, cancellationToken: ct))).AsList();
        return Task.FromResult<(List<RecentDayGroupKeyRow> Keys, List<RecentDayTypeCountRow> TypeRows)>((keys, typeRows));
    }

    // The groups in flight, ordered by how actively they are being worked on, then most recently active first. With
    // eligibleOnly the Now panel's rule applies as well: a group is shown once it has a real cover and something is
    // actively happening to it.
    public Task<List<PresentationGroupKeyRow>> LoadCurrentGroupKeysAsync(
        int offset,
        int limit,
        bool eligibleOnly,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var eligibilityFilter = eligibleOnly ? "AND HasPrimaryCover = 1 AND ActivityRank < 3" : string.Empty;
        using var conn = db.CreateConnection();
        return Task.FromResult<List<PresentationGroupKeyRow>>((conn.Query<PresentationGroupKeyRow>(new CommandDefinition($"""
            WITH {LiveScopeCtes(withRanking: true)}
            SELECT GroupId,
                   COUNT(*) OVER () AS TotalCount
            FROM grouped
            WHERE {InFlightPredicate}
              {eligibilityFilter}
            ORDER BY ActivityRank, UpdatedAt DESC, HEX(GroupId)
            LIMIT @limit OFFSET @offset;
            """, new { offset, limit, periodStart = (string?)null }, cancellationToken: ct))).AsList());
    }

    // The Recently Added history: every group with a file whose Work has been Ready (works.first_ready_at), one row per
    // group however many intakes its files arrived in.
    public Task<List<PresentationGroupKeyRow>> LoadHistoryGroupKeysAsync(
        string? search,
        string? lane,
        DateTimeOffset? start,
        DateTimeOffset? end,
        int offset,
        int limit,
        string sort,
        bool addedOnly,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var searchFilter = string.IsNullOrWhiteSpace(search) ? "" : $"AND {HistorySearchSql}";
        var laneFilter = lane switch
        {
            "read" => $"AND {NormalizedMediaTypeSql} IN ('book','books','ebook','ebooks','epub','pdf','comic','comics')",
            "watch" => $"AND {NormalizedMediaTypeSql} IN ('tv','television','tv shows','show','shows','movie','movies','film','films')",
            "listen" => $"AND ({NormalizedMediaTypeSql} IN ('music','album','albums','track','tracks','song','songs','audiobook','audiobooks') OR ({NormalizedMediaTypeSql} LIKE '%audio%' AND {NormalizedMediaTypeSql} LIKE '%book%'))",
            "movies" => $"AND {NormalizedMediaTypeSql} IN ('movie','movies','film','films')",
            "tv" => $"AND {NormalizedMediaTypeSql} IN ('tv','television','tv shows','show','shows')",
            "music" => $"AND {NormalizedMediaTypeSql} IN ('music','album','albums','track','tracks','song','songs')",
            "books" => $"AND {NormalizedMediaTypeSql} IN ('book','books','ebook','ebooks','epub','pdf')",
            "audiobooks" => $"AND ({NormalizedMediaTypeSql} IN ('audiobook','audiobooks') OR ({NormalizedMediaTypeSql} LIKE '%audio%' AND {NormalizedMediaTypeSql} LIKE '%book%'))",
            "comics" => $"AND {NormalizedMediaTypeSql} IN ('comic','comics','cbz','cbr')",
            _ => "",
        };
        var attentionCte = addedOnly ? AttentionGroupsCte : "";
        var addedFilter = addedOnly
            ? """
              WHERE NOT EXISTS (
                  SELECT 1 FROM attention_groups ag
                  WHERE ag.GroupId = grouped.GroupId)
              """
            : "";
        var startFilter = start.HasValue ? $"AND julianday({AddedAtSql}) >= julianday(@start)" : "";
        var endFilter = end.HasValue ? $"AND julianday({AddedAtSql}) <= julianday(@end)" : "";
        var orderBy = sort switch
        {
            "oldest" => "UpdatedAt ASC, HEX(GroupId)",
            "title" => "SortTitle ASC, UpdatedAt DESC, HEX(GroupId)",
            "media" => "SortMediaType ASC, UpdatedAt DESC, HEX(GroupId)",
            _ => "UpdatedAt DESC, HEX(GroupId)",
        };

        using var conn = db.CreateConnection();
        return Task.FromResult<List<PresentationGroupKeyRow>>((conn.Query<PresentationGroupKeyRow>(new CommandDefinition($"""
            WITH {LatestLogsCte},
            {LatestFileOperationsCte},
            scoped AS (
                SELECT {PresentationGroupSql} AS GroupId,
                       LOWER(COALESCE(
                           (SELECT cv.value
                            FROM canonical_values cv
                            WHERE cv.entity_id = {PresentationGroupSql}
                              AND cv.key IN ('title','episode_title','issue_title','album','show_name','series','book_title')
                            ORDER BY CASE cv.key WHEN 'title' THEN 0 WHEN 'album' THEN 1 WHEN 'show_name' THEN 2 ELSE 3 END
                            LIMIT 1),
                           ll.detected_title,
                           '')) AS SortTitle,
                       {NormalizedMediaTypeSql} AS SortMediaType,
                       COALESCE(lfo.updated_at, ll.updated_at, ll.created_at) AS UpdatedAt
                FROM latest_logs ll
                JOIN media_assets ma ON ma.id = ll.media_asset_id
                JOIN editions e ON e.id = ma.edition_id
                JOIN works w ON w.id = e.work_id
                LEFT JOIN works p ON p.id = w.parent_work_id
                LEFT JOIN works gp ON gp.id = p.parent_work_id
                LEFT JOIN latest_file_operations lfo ON lfo.entity_id = ll.media_asset_id
                -- Items appear as soon as their own Work is Ready, so a long first-run import fills Recently Added
                -- while it runs. Items still in flight have no added-at time yet.
                WHERE {AddedAtSql} IS NOT NULL
                  AND {PresentationTitleSql}
                  {searchFilter}
                  {laneFilter}
                  {startFilter}
                  {endFilter}
            ),
            {attentionCte}
            grouped AS (
                SELECT GroupId, MIN(SortTitle) AS SortTitle, MIN(SortMediaType) AS SortMediaType, MAX(UpdatedAt) AS UpdatedAt
                FROM scoped
                GROUP BY GroupId
            )
            SELECT GroupId,
                   COUNT(*) OVER () AS TotalCount
            FROM grouped
            {addedFilter}
            ORDER BY {orderBy}
            LIMIT @limit OFFSET @offset;
            """, new
        {
            search = string.IsNullOrWhiteSpace(search) ? null : $"%{search.Trim().ToLowerInvariant()}%",
            start = start?.ToUniversalTime().ToString("O"),
            end = end?.ToUniversalTime().ToString("O"),
            offset,
            limit,
        }, cancellationToken: ct))).AsList());
    }

    // The member files of the given groups. A group is its structural identity alone (PresentationGroupSql): files that
    // arrived in separate intakes, or were scanned again later, still make one group. With addedOnly, only the files
    // whose Work has been Ready (the "Added" history) are read, so a card for Recently Added describes what was added.
    public Task<List<MediaPresentationRow>> LoadRowsAsync(
        IReadOnlyCollection<Guid> groupIds,
        bool addedOnly,
        IReadOnlyCollection<string> bypassIdentityLibraryIds,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var addedFilter = addedOnly ? $"AND {AddedAtSql} IS NOT NULL" : "";
        var groupIdHexes = groupIds.Select(GuidHex).ToArray();
        var selectedGroups = groupIdHexes.Length > 0
            ? $"AND LOWER(HEX({PresentationGroupSql})) IN @groupIdHexes"
            : "";

        using var conn = db.CreateConnection();
        var rows = (conn.Query<MediaPresentationRow>(new CommandDefinition($"""
            WITH {LatestLogsCte},
            {LatestFileOperationsCte}
            SELECT
                ll.id AS LogId,
                ll.media_asset_id AS AssetId,
                e.id AS EditionId,
                w.id AS WorkId,
                p.id AS ParentWorkId,
                gp.id AS RootWorkId,
                COALESCE(NULLIF(w.media_type, ''), NULLIF(ll.media_type, ''), 'Unknown') AS MediaType,
                ll.detected_title AS DetectedTitle,
                (SELECT value FROM canonical_values WHERE entity_id = w.id AND key IN ('title','episode_title','issue_title') ORDER BY CASE key WHEN 'title' THEN 0 ELSE 1 END LIMIT 1) AS LeafTitle,
                (SELECT value FROM canonical_values WHERE entity_id = p.id AND key IN ('title','album','show_name','series','book_title') ORDER BY CASE key WHEN 'title' THEN 0 WHEN 'album' THEN 1 ELSE 2 END LIMIT 1) AS ParentTitle,
                (SELECT value FROM canonical_values WHERE entity_id = gp.id AND key IN ('title','show_name','series') ORDER BY CASE key WHEN 'title' THEN 0 ELSE 1 END LIMIT 1) AS RootTitle,
                COALESCE(
                    (SELECT group_concat(value, '; ') FROM (SELECT value FROM canonical_value_arrays WHERE entity_id = COALESCE(gp.id,p.id,w.id) AND key IN ('artist','album_artist','author','creator','narrator') ORDER BY ordinal)),
                    (SELECT value FROM canonical_values WHERE entity_id = COALESCE(gp.id,p.id,w.id) AND key IN ('artist','album_artist','author','creator','narrator') LIMIT 1)
                ) AS Creator,
                (SELECT value FROM canonical_values WHERE entity_id IN (ll.media_asset_id,w.id,p.id,gp.id) AND key = 'season_number' LIMIT 1) AS SeasonNumber,
                (SELECT value FROM canonical_values WHERE entity_id IN (ll.media_asset_id,w.id) AND key = 'episode_number' LIMIT 1) AS EpisodeNumber,
                (SELECT value FROM canonical_values WHERE entity_id IN (ll.media_asset_id,w.id) AND key = 'track_number' LIMIT 1) AS TrackNumber,
                (SELECT value FROM canonical_values WHERE entity_id IN (ll.media_asset_id,w.id) AND key IN ('issue_number','series_position') LIMIT 1) AS IssueNumber,
                (SELECT value FROM canonical_values WHERE entity_id IN (ll.media_asset_id,w.id,p.id) AND key = 'audiobook_part_count' LIMIT 1) AS AudiobookPartCount,
                (SELECT value FROM canonical_values WHERE entity_id IN (ll.media_asset_id,w.id) AND key IN ('duration','runtime') LIMIT 1) AS DurationLabel,
                CASE WHEN {WorkReadinessSql.ReadyMarkPredicate("w")} THEN 1 ELSE 0 END AS IsReady,
                CASE WHEN {WorkReadinessSql.ReadyMarkPredicate("w")} OR {WorkReadinessSql.MatchedPredicate("w")} THEN 1 ELSE 0 END AS IsMatched,
                CASE WHEN {WorkReadinessSql.ReadyMarkPredicate("w")} OR {WorkReadinessSql.PlacedPredicate("w")} THEN 1 ELSE 0 END AS IsPlaced,
                CASE WHEN {WorkReadinessSql.ReadyMarkPredicate("w")} OR {WorkReadinessSql.ArtworkPresentOrSettledPredicate("w")} THEN 1 ELSE 0 END AS HasSettledArtwork,
                (SELECT ij.state FROM ({WorkIdentityJobsSql}) ij
                 ORDER BY ij.updated_at DESC, ij.created_at DESC LIMIT 1) AS IdentityState,
                CASE WHEN EXISTS (SELECT 1 FROM unmatched_assets ua WHERE ua.asset_id = ll.media_asset_id) THEN 1 ELSE 0 END AS IsUnmatched,
                ll.status AS LogStatus,
                lfo.status AS OperationStatus,
                lfo.stage AS OperationStage,
                ma.presented_at AS PresentedAt,
                w.first_ready_at AS FirstReadyAt,
                ll.created_at AS AddedAt,
                COALESCE(lfo.updated_at, ll.updated_at, ll.created_at) AS UpdatedAt,
                (SELECT COUNT(*) FROM review_queue rq WHERE rq.entity_id IN (ll.media_asset_id,w.id,p.id,gp.id) AND rq.status = 'Pending' AND rq.review_ready_at IS NOT NULL) AS ReviewCount,
                (SELECT COUNT(*) FROM person_media_links pml WHERE pml.media_asset_id = ll.media_asset_id) AS PeopleCount,
                (SELECT COUNT(*) FROM text_tracks tt WHERE tt.asset_id = ll.media_asset_id) AS TextTrackCount,
                (SELECT COUNT(*) FROM media_inspection_holds mih WHERE mih.asset_id = ll.media_asset_id) AS InspectionHoldCount,
                CASE
                    WHEN LOWER(COALESCE(w.media_type,'')) IN ('tv','television','tv show','tv shows') THEN
                        (SELECT ea.id FROM entity_assets ea WHERE ea.entity_id = COALESCE(gp.id,p.id,w.id) AND ea.asset_type = 'CoverArt'
                         ORDER BY COALESCE(ea.is_user_override,0) DESC, COALESCE(ea.is_preferred,0) DESC, COALESCE(ea.updated_at,ea.created_at) DESC LIMIT 1)
                    WHEN LOWER(COALESCE(w.media_type,'')) IN ('music','track','song','album')
                         OR LOWER(COALESCE(w.media_type,'')) LIKE '%audiobook%' THEN
                        (SELECT ea.id FROM entity_assets ea WHERE ea.entity_id = COALESCE(p.id,w.id) AND ea.asset_type = 'CoverArt'
                         ORDER BY COALESCE(ea.is_user_override,0) DESC, COALESCE(ea.is_preferred,0) DESC, COALESCE(ea.updated_at,ea.created_at) DESC LIMIT 1)
                    WHEN LOWER(COALESCE(w.media_type,'')) IN ('comic','comics','cbz','cbr') THEN
                        COALESCE(
                            (SELECT ea.id FROM entity_assets ea WHERE ea.entity_id = w.id AND ea.asset_type = 'CoverArt'
                             ORDER BY COALESCE(ea.is_user_override,0) DESC, COALESCE(ea.is_preferred,0) DESC, COALESCE(ea.updated_at,ea.created_at) DESC LIMIT 1),
                            (SELECT ea.id FROM entity_assets ea WHERE ea.entity_id = p.id AND ea.asset_type = 'CoverArt'
                             ORDER BY COALESCE(ea.is_user_override,0) DESC, COALESCE(ea.is_preferred,0) DESC, COALESCE(ea.updated_at,ea.created_at) DESC LIMIT 1))
                    ELSE
                        (SELECT ea.id FROM entity_assets ea WHERE ea.entity_id = w.id AND ea.asset_type = 'CoverArt'
                         ORDER BY COALESCE(ea.is_user_override,0) DESC, COALESCE(ea.is_preferred,0) DESC, COALESCE(ea.updated_at,ea.created_at) DESC LIMIT 1)
                END AS CoverAssetId
            FROM latest_logs ll
            JOIN media_assets ma ON ma.id = ll.media_asset_id
            JOIN editions e ON e.id = ma.edition_id
            JOIN works w ON w.id = e.work_id
            LEFT JOIN works p ON p.id = w.parent_work_id
            LEFT JOIN works gp ON gp.id = p.parent_work_id
            LEFT JOIN latest_file_operations lfo ON lfo.entity_id = ll.media_asset_id
            WHERE 1 = 1
              {addedFilter}
              {selectedGroups}
            ORDER BY COALESCE(lfo.updated_at, ll.updated_at, ll.created_at) DESC;
            """, new
        {
            groupIdHexes,
            bypassIdentityLibraryIds = bypassIdentityLibraryIds.ToArray(),
        }, cancellationToken: ct))).AsList();
        return Task.FromResult<List<MediaPresentationRow>>(rows);
    }

    public Task<List<PresentationOperationRow>> LoadOperationsAsync(
        Guid[] entityIds,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = db.CreateConnection();
        return Task.FromResult<List<PresentationOperationRow>>((conn.Query<PresentationOperationRow>(new CommandDefinition("""
            SELECT entity_id AS EntityId, operation_type AS OperationType,
                   capability_id AS CapabilityId, status AS Status, stage AS Stage,
                   COALESCE(updated_at, completed_at, started_at, created_at) AS UpdatedAt
            FROM media_operations
            WHERE entity_id IN @entityIds
            UNION ALL
            SELECT entity_id AS EntityId,
                   CASE WHEN pass = 'Universe' THEN 'identity.relationships' ELSE 'identity.metadata' END AS OperationType,
                   NULL AS CapabilityId,
                   CASE WHEN state IN ('Ready','ReadyWithoutUniverse','RetailNoMatch','RetailMatchedNeedsReview','QidNoMatch','QidNeedsReview') THEN 'completed'
                        WHEN state = 'Failed' THEN 'failed_terminal'
                        WHEN state IN ('Queued','RetailMatched','QidResolved') THEN 'queued'
                        ELSE 'running' END AS Status,
                   state AS Stage, updated_at AS UpdatedAt
            FROM identity_jobs
            WHERE entity_id IN @entityIds;
            """,
            new { entityIds = entityIds.Select(GuidSql.ToBlob).ToArray() },
            cancellationToken: ct))).AsList());
    }

    // Counts the groups of the live set: those still in flight, plus (while the Engine has an active period) those that
    // became Ready since it began, so the numbers say how the current run is going without any run record.
    // One row per media type; the snapshot's totals are their sums.
    public Task<IReadOnlyList<CurrentGroupFacts>> ReadCurrentGroupFactsAsync(DateTimeOffset? periodStart, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = db.CreateConnection();
        return Task.FromResult<IReadOnlyList<CurrentGroupFacts>>((conn.Query<CurrentGroupFacts>(new CommandDefinition($"""
            WITH {LiveScopeCtes(withRanking: false)}
            SELECT MediaType,
                   COUNT(*) AS TotalGroups,
                   COUNT(CASE WHEN AnyReview = 0 AND AnyFailed = 0 AND AnyHold = 0 AND AllReady = 1 AND AnyBackground = 0 THEN 1 END) AS ReadyGroups,
                   COUNT(CASE WHEN AnyReview = 0 AND AnyFailed = 0 AND AnyHold = 0 AND AllReady = 1 AND AnyBackground = 1 THEN 1 END) AS FinishingGroups
            FROM grouped
            GROUP BY MediaType;
            """, new
        {
            periodStart = periodStart?.ToUniversalTime().ToString("O"),
        }, cancellationToken: ct))).AsList());
    }

    public static Task<HistoryAggregateFacts> ReadHistoryAggregateFactsAsync(
        IDbConnection conn,
        DateTimeOffset todayStart,
        DateTimeOffset tomorrowStart,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<HistoryAggregateFacts>(conn.QuerySingle<HistoryAggregateFacts>(new CommandDefinition($"""
            WITH {LatestLogsCte},
            scoped AS (
                SELECT {PresentationGroupSql} AS GroupId
                FROM latest_logs ll
                JOIN media_assets ma ON ma.id = ll.media_asset_id
                JOIN editions e ON e.id = ma.edition_id
                JOIN works w ON w.id = e.work_id
                LEFT JOIN works p ON p.id = w.parent_work_id
                LEFT JOIN works gp ON gp.id = p.parent_work_id
                WHERE {AddedAtSql} IS NOT NULL
                  AND julianday({AddedAtSql}) >= julianday(@todayStart)
                  AND julianday({AddedAtSql}) < julianday(@tomorrowStart)
                  AND {PresentationTitleSql}
                GROUP BY {PresentationGroupSql}
            )
            SELECT COUNT(*) AS ItemsAddedToday,
                   (SELECT MAX(COALESCE(updated_at, created_at)) FROM ingestion_log WHERE media_asset_id IS NULL OR {VaultSql.NotVaultAsset("ingestion_log.media_asset_id")}) AS LastActivityAt
            FROM scoped;
            """, new
        {
            todayStart = todayStart.ToString("O"),
            tomorrowStart = tomorrowStart.ToString("O"),
        }, cancellationToken: ct)));
    }

    public Task<CurrentOperationFacts> ReadCurrentOperationFactsAsync(string staleBefore, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = db.CreateConnection();
        return Task.FromResult<CurrentOperationFacts>(conn.QuerySingle<CurrentOperationFacts>(new CommandDefinition($"""
            SELECT
                COUNT(CASE WHEN status IN ('leased','running','processing','active') AND operation_type NOT IN ({FollowUpTypesSql}) THEN 1 END) + (SELECT COUNT(*) FROM identity_jobs WHERE state IN ('RetailSearching','BridgeSearching','Hydrating','UniverseEnriching') AND {VaultSql.NotVaultEntity("identity_jobs.entity_id")}) AS Active,
                COUNT(CASE WHEN status IN ('pending','queued') AND updated_at >= @staleBefore AND operation_type NOT IN ({FollowUpTypesSql}) THEN 1 END) + (SELECT COUNT(*) FROM identity_jobs WHERE state IN ('Queued','RetailMatched','QidResolved') AND {VaultSql.NotVaultEntity("identity_jobs.entity_id")}) AS Queued,
                COUNT(CASE WHEN status IN ('pending','queued') AND updated_at < @staleBefore AND operation_type = 'ingestion.file' THEN 1 END) AS Stalled,
                COUNT(CASE WHEN status IN ('retry_waiting','failed_retryable','interrupted') THEN 1 END) AS RetryWaiting,
                COUNT(CASE WHEN status IN ('retry_waiting','failed_retryable','interrupted') AND operation_type NOT IN ({FollowUpTypesSql}) THEN 1 END) AS WorkRetryWaiting,
                COUNT(CASE WHEN status IN ('pending','queued','leased','running','processing','active','retry_waiting','failed_retryable','interrupted')
                             AND (LOWER(operation_type) LIKE '%lyric%' OR LOWER(operation_type) LIKE '%subtitle%' OR LOWER(COALESCE(capability_id,'')) LIKE '%lyric%' OR LOWER(COALESCE(capability_id,'')) LIKE '%subtitle%') THEN 1 END) AS TextTrackWaiting
            FROM media_operations
            WHERE {VaultSql.NotVaultEntity("media_operations.entity_id")};
            """, new { staleBefore }, cancellationToken: ct)));
    }

    // Active and queued work per media type: an operation takes the type of the Work (or of the file's Work) it points at, an identity
    // job its own type. An operation that points at nothing yet has no type and belongs to no area.
    // Finished rows are filtered inside each inner SELECT so they never reach the type lookup or the union.
    public Task<IReadOnlyList<CurrentOperationTypeFacts>> ReadCurrentOperationFactsByTypeAsync(string staleBefore, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = db.CreateConnection();
        return Task.FromResult<IReadOnlyList<CurrentOperationTypeFacts>>((conn.Query<CurrentOperationTypeFacts>(new CommandDefinition($"""
            SELECT MediaType,
                   COUNT(CASE WHEN IsActive = 1 THEN 1 END) AS Active,
                   COUNT(CASE WHEN IsQueued = 1 THEN 1 END) AS Queued
            FROM (
                SELECT COALESCE((SELECT w.media_type FROM works w WHERE w.id = media_operations.entity_id),
                                (SELECT w.media_type FROM media_assets ma
                                   JOIN editions e ON e.id = ma.edition_id
                                   JOIN works w ON w.id = e.work_id
                                  WHERE ma.id = media_operations.entity_id)) AS MediaType,
                       CASE WHEN status IN ('leased','running','processing','active') THEN 1 ELSE 0 END AS IsActive,
                       CASE WHEN status IN ('pending','queued') AND updated_at >= @staleBefore THEN 1 ELSE 0 END AS IsQueued
                FROM media_operations
                WHERE {VaultSql.NotVaultEntity("media_operations.entity_id")}
                  AND operation_type NOT IN ({FollowUpTypesSql})
                  AND (status IN ('leased','running','processing','active')
                       OR (status IN ('pending','queued') AND updated_at >= @staleBefore))
                UNION ALL
                SELECT identity_jobs.media_type AS MediaType,
                       CASE WHEN state IN ('RetailSearching','BridgeSearching','Hydrating','UniverseEnriching') THEN 1 ELSE 0 END AS IsActive,
                       CASE WHEN state IN ('Queued','RetailMatched','QidResolved') THEN 1 ELSE 0 END AS IsQueued
                FROM identity_jobs
                WHERE {VaultSql.NotVaultEntity("identity_jobs.entity_id")}
                  AND state IN ('RetailSearching','BridgeSearching','Hydrating','UniverseEnriching','Queued','RetailMatched','QidResolved')
            )
            WHERE MediaType IS NOT NULL
            GROUP BY MediaType;
            """, new { staleBefore }, cancellationToken: ct))).AsList());
    }

    public Task<List<BackgroundWorkRow>> ReadBackgroundWorkRowsAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = db.CreateConnection();
        return Task.FromResult<List<BackgroundWorkRow>>((conn.Query<BackgroundWorkRow>(new CommandDefinition($"""
            SELECT operation_type AS OperationType, COUNT(*) AS Total
            FROM media_operations
            WHERE operation_type IN ({FollowUpTypesSql})
              AND status IN ({OpenOperationStatusSql})
              AND {VaultSql.NotVaultEntity("media_operations.entity_id")}
            GROUP BY operation_type;
            """, cancellationToken: ct))).AsList());
    }

    public Task<int> ReadPendingReviewCountAsync(
        IReadOnlyCollection<string> hiddenTriggers,
        IReadOnlyCollection<string> canonicalShownTypes,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = db.CreateConnection();
        // The number the Needs Review list shows: Wikidata-only items (matched, only the Wikidata link missing) are neither listed nor counted.
        return Task.FromResult<int>(conn.ExecuteScalar<int>(new CommandDefinition($"""
            SELECT COUNT(*) FROM review_queue
            WHERE status = 'Pending' AND review_ready_at IS NOT NULL
              AND {NeedsReviewHiddenSql.NotHiddenSql("review_queue")}
              AND {VaultSql.NotVaultEntity("review_queue.entity_id")};
            """, new { hidden = hiddenTriggers.ToArray(), canonicalTypes = canonicalShownTypes.ToArray() }, cancellationToken: ct)));
    }

    private static string GuidHex(Guid value) => Convert.ToHexString(GuidSql.ToBlob(value)).ToLowerInvariant();

    private const string PresentationGroupSql = """
        CASE
            WHEN LOWER(TRIM(COALESCE(NULLIF(w.media_type, ''), NULLIF(ll.media_type, ''), ''))) IN
                 ('music', 'album', 'albums', 'track', 'tracks', 'song', 'songs')
                THEN COALESCE(p.id, w.id)
            WHEN LOWER(TRIM(COALESCE(NULLIF(w.media_type, ''), NULLIF(ll.media_type, ''), ''))) IN
                 ('tv', 'television', 'tv shows', 'show', 'shows')
                THEN COALESCE(gp.id, p.id, w.id)
            WHEN LOWER(TRIM(COALESCE(NULLIF(w.media_type, ''), NULLIF(ll.media_type, ''), ''))) LIKE '%comic%'
                THEN COALESCE(p.id, w.id)
            WHEN LOWER(TRIM(COALESCE(NULLIF(w.media_type, ''), NULLIF(ll.media_type, ''), ''))) LIKE '%audio%'
                 AND LOWER(TRIM(COALESCE(NULLIF(w.media_type, ''), NULLIF(ll.media_type, ''), ''))) LIKE '%book%'
                 AND p.id IS NOT NULL
                 AND EXISTS (
                     SELECT 1
                     FROM canonical_values audiobook_parts
                     WHERE audiobook_parts.entity_id IN (ll.media_asset_id, w.id, p.id)
                       AND audiobook_parts.key = 'audiobook_part_count'
                       AND CAST(audiobook_parts.value AS INTEGER) > 0)
                THEN p.id
            ELSE w.id
        END
        """;

    private const string NormalizedMediaTypeSql = """
        LOWER(TRIM(COALESCE(NULLIF(w.media_type, ''), NULLIF(ll.media_type, ''), '')))
        """;

    private const string HistorySearchSql = """
        (
            LOWER(COALESCE(ll.detected_title, '')) LIKE @search
            OR EXISTS (
                SELECT 1
                FROM canonical_values search_value
                WHERE search_value.entity_id IN (w.id, p.id, gp.id)
                  AND search_value.key IN ('title','episode_title','issue_title','album','show_name','series','book_title','artist','album_artist','author','creator','narrator')
                  AND LOWER(search_value.value) LIKE @search)
            OR EXISTS (
                SELECT 1
                FROM canonical_value_arrays search_array
                WHERE search_array.entity_id IN (w.id, p.id, gp.id)
                  AND search_array.key IN ('artist','album_artist','author','creator','narrator')
                  AND LOWER(search_array.value) LIKE @search)
        )
        """;

    private static readonly string PresentationTitleSql = $"""
        (
            NULLIF(TRIM(COALESCE(ll.detected_title, '')), '') IS NOT NULL
            OR EXISTS (
                SELECT 1 FROM canonical_values leaf_title
                WHERE leaf_title.entity_id = w.id
                  AND leaf_title.key IN ('title','episode_title','issue_title')
                  AND NULLIF(TRIM(COALESCE(leaf_title.value, '')), '') IS NOT NULL)
            OR (
                (
                    {NormalizedMediaTypeSql} IN ('music','album','albums','track','tracks','song','songs')
                    OR {NormalizedMediaTypeSql} LIKE '%comic%'
                    OR {NormalizedMediaTypeSql} IN ('tv','television','tv shows','show','shows')
                    OR (
                        {NormalizedMediaTypeSql} LIKE '%audio%'
                        AND {NormalizedMediaTypeSql} LIKE '%book%'
                        AND EXISTS (
                            SELECT 1 FROM canonical_values audiobook_parts
                            WHERE audiobook_parts.entity_id IN (ll.media_asset_id, w.id, p.id)
                              AND audiobook_parts.key = 'audiobook_part_count'
                              AND CAST(audiobook_parts.value AS INTEGER) > 0)))
                AND EXISTS (
                    SELECT 1 FROM canonical_values parent_title
                    WHERE parent_title.entity_id = p.id
                      AND parent_title.key IN ('title','album','show_name','series','book_title')
                      AND NULLIF(TRIM(COALESCE(parent_title.value, '')), '') IS NOT NULL))
            OR (
                {NormalizedMediaTypeSql} IN ('tv','television','tv shows','show','shows')
                AND EXISTS (
                    SELECT 1 FROM canonical_values root_title
                    WHERE root_title.entity_id = gp.id
                      AND root_title.key IN ('title','show_name','series')
                      AND NULLIF(TRIM(COALESCE(root_title.value, '')), '') IS NOT NULL))
        )
        """;

    // A multi-file audiobook shares one work identity. Intake completion alone
    // cannot make a known unmatched or still-processing work a completed addition.
    private const string WorkIdentityJobsSql = """
        SELECT ij.* FROM identity_jobs ij
        JOIN media_assets identity_asset ON identity_asset.id = ij.entity_id
        JOIN editions identity_edition ON identity_edition.id = identity_asset.edition_id
        WHERE identity_edition.work_id = w.id
        """;

    // "Added" means the moment the Work first became Ready (works.first_ready_at), the one Ready rule's own timestamp.
    private const string AddedAtSql = "w.first_ready_at";

    // The newest ingestion log row of each file, from any intake. A file that is scanned again is still one file.
    // A file in a Vault library never shows here (Videos spec D17, D32): not as a row, not in any count.
    private static readonly string LatestLogsCte = $"""
        latest_logs AS (
            SELECT *
            FROM (
                SELECT il.*,
                       ROW_NUMBER() OVER (
                           PARTITION BY il.media_asset_id
                           ORDER BY il.updated_at DESC, il.created_at DESC) AS rn
                FROM ingestion_log il
                WHERE il.media_asset_id IS NOT NULL
                  AND {VaultSql.NotVaultAsset("il.media_asset_id")}
            )
            WHERE rn = 1
        )
        """;

    // The newest "ingestion.file" work row of each file.
    private const string LatestFileOperationsCte = """
        latest_file_operations AS (
            SELECT *
            FROM (
                SELECT mo.*,
                       ROW_NUMBER() OVER (
                           PARTITION BY mo.entity_id
                           ORDER BY COALESCE(mo.updated_at, mo.completed_at, mo.started_at, mo.created_at) DESC) AS rn
                FROM media_operations mo
                WHERE mo.operation_type = 'ingestion.file'
            )
            WHERE rn = 1
        )
        """;

    private const string OpenOperationStatusSql =
        "'pending','queued','leased','running','processing','active','retry_waiting','failed_retryable','interrupted'";

    // The one rule for "working" (spec library-activity D29): a title is worked on only while its files are being added, identified or
    // having their details fetched. A title that only waits for a person (review) is not working, and follow-up jobs that run after a
    // title is usable (preview pictures and similar, MediaOperationFollowUp) never make it so: they are reported as background work.
    // So a group is in flight when one of its files still has an open "ingestion.file" row, or it has not failed and is waiting for
    // tools, has identity or detail-fetching work open, or is not Ready and is not simply waiting in review.
    private const string InFlightPredicate =
        "(AnyFileOp = 1 OR (AnyFailed = 0 AND (AnyHold = 1 OR AnyBackground = 1 OR (AnyReview = 0 AND AllReady = 0))))";

    // The operation types of follow-up work, as a SQL list. They come from code constants, never from input.
    private static readonly string FollowUpTypesSql = string.Join(",", MediaOperationFollowUp.OperationTypes.Select(type => $"'{type}'"));

    // The live set: one row per file that could belong to a group in flight, grouped by the group's structural identity
    // alone (no intake or run record). A file is only looked at when its Work is not Ready, it became Ready in the active
    // period (@periodStart, null when none), or something is open on it or its parents (live_signals), so the cost follows
    // the work in progress, not the size of the library. Needs @periodStart. Ends with the "grouped" CTE.
    private static string LiveScopeCtes(bool withRanking)
    {
        var rankingColumns = withRanking
            ? """
                ,
                       MAX(COALESCE(lfo.updated_at, ll.updated_at, ll.created_at),
                           COALESCE((SELECT MAX(COALESCE(activity.updated_at,activity.started_at,activity.created_at))
                               FROM media_operations activity
                               WHERE activity.entity_id IN (ll.media_asset_id,w.id,p.id,gp.id)), ''),
                           COALESCE((SELECT MAX(ij.updated_at) FROM identity_jobs ij
                               WHERE ij.entity_id IN (ll.media_asset_id,w.id,p.id,gp.id)), '')) AS UpdatedAt,
                       MIN(COALESCE((SELECT MIN(CASE WHEN activity.status IN ('running','processing','active') THEN 0
                                                WHEN activity.status IN ('retry_waiting','failed_retryable','interrupted') THEN 1
                                                WHEN activity.status = 'queued' THEN 2 ELSE 3 END)
                           FROM media_operations activity
                           WHERE activity.entity_id IN (ll.media_asset_id,w.id,p.id,gp.id)), 3),
                           COALESCE((SELECT MIN(CASE WHEN ij.state IN ('RetailSearching','BridgeSearching','Hydrating','UniverseEnriching') THEN 0
                               WHEN ij.state IN ('RetailMatched','QidResolved') THEN 1
                               WHEN ij.state = 'Queued' THEN 2 ELSE 3 END)
                               FROM identity_jobs ij
                               WHERE ij.entity_id IN (ll.media_asset_id,w.id,p.id,gp.id)), 3)) AS ActivityRank,
                       EXISTS (
                           SELECT 1
                           FROM entity_assets ea
                           WHERE ea.asset_type = 'CoverArt'
                             AND (
                                 (LOWER(COALESCE(w.media_type,'')) IN ('tv','television','tv show','tv shows') AND ea.entity_id = COALESCE(gp.id,p.id,w.id))
                                 OR (LOWER(COALESCE(w.media_type,'')) IN ('music','track','song','album') AND ea.entity_id = COALESCE(p.id,w.id))
                                 OR (LOWER(COALESCE(w.media_type,'')) IN ('comic','comics','cbz','cbr') AND ea.entity_id IN (w.id,p.id))
                                 OR (LOWER(COALESCE(w.media_type,'')) LIKE '%audiobook%' AND ea.entity_id = COALESCE(p.id,w.id))
                                 OR (LOWER(COALESCE(w.media_type,'')) NOT IN ('tv','television','tv show','tv shows','music','track','song','album','comic','comics','cbz','cbr')
                                     AND LOWER(COALESCE(w.media_type,'')) NOT LIKE '%audiobook%'
                                     AND ea.entity_id = w.id)
                             )
                       ) AS HasPrimaryCover
                """
            : string.Empty;
        var rankingAggregates = withRanking
            ? """
                ,
                       MAX(UpdatedAt) AS UpdatedAt,
                       MIN(ActivityRank) AS ActivityRank,
                       MAX(HasPrimaryCover) AS HasPrimaryCover
                """
            : string.Empty;

        return $"""
            {LatestLogsCte},
            {LatestFileOperationsCte},
            live_signals AS (
                SELECT mo.entity_id AS EntityId
                FROM media_operations mo
                WHERE mo.entity_id IS NOT NULL
                  AND mo.status IN ({OpenOperationStatusSql},'failed_terminal','dead_lettered')
                UNION
                SELECT ij.entity_id FROM identity_jobs ij WHERE ij.state NOT IN ('Ready','ReadyWithoutUniverse')
                UNION
                SELECT rq.entity_id FROM review_queue rq WHERE rq.status = 'Pending' AND rq.review_ready_at IS NOT NULL
                UNION
                SELECT mih.asset_id FROM media_inspection_holds mih
            ),
            scoped AS (
                SELECT {PresentationGroupSql} AS GroupId,
                       w.media_type AS MediaType,
                       CASE WHEN {WorkReadinessSql.ReadyMarkPredicate("w")} THEN 1 ELSE 0 END AS RowReady,
                       CASE WHEN lfo.status IN ('failed_terminal','dead_lettered') THEN 1 ELSE 0 END AS OwnIntakeFailed,
                       MAX(COALESCE((SELECT MAX(julianday(fo.updated_at)) FROM media_operations fo
                                     WHERE fo.entity_id IN (ll.media_asset_id,w.id,p.id,gp.id)
                                       AND fo.status IN ('failed_terminal','dead_lettered')), 0),
                           COALESCE((SELECT MAX(julianday(fj.updated_at)) FROM identity_jobs fj
                                     WHERE fj.entity_id IN (ll.media_asset_id,w.id,p.id,gp.id)
                                       AND fj.state = 'Failed'), 0)) AS FailedAtDay,
                       julianday(ll.created_at) AS ArrivedAtDay,
                       CASE WHEN EXISTS (SELECT 1 FROM review_queue rq
                                         WHERE rq.entity_id IN (ll.media_asset_id,w.id,p.id,gp.id)
                                           AND rq.status = 'Pending' AND rq.review_ready_at IS NOT NULL)
                                 OR (SELECT ij.state FROM ({WorkIdentityJobsSql}) ij
                                     ORDER BY ij.updated_at DESC, ij.created_at DESC LIMIT 1)
                                    IN ('QidNoMatch','QidNeedsReview','RetailMatchedNeedsReview')
                            THEN 1 ELSE 0 END AS NeedsReview,
                       CASE WHEN EXISTS (SELECT 1 FROM media_inspection_holds mih WHERE mih.asset_id = ll.media_asset_id)
                            THEN 1 ELSE 0 END AS RowHold,
                       -- Identity and detail-fetching work still open (follow-up jobs such as preview pictures are left out, D29).
                       CASE WHEN EXISTS (SELECT 1 FROM media_operations bo
                                         WHERE bo.entity_id IN (ll.media_asset_id,w.id,p.id,gp.id)
                                           AND bo.operation_type <> 'ingestion.file'
                                           AND bo.operation_type NOT IN ({FollowUpTypesSql})
                                           AND bo.status IN ({OpenOperationStatusSql}))
                                 OR EXISTS (SELECT 1 FROM identity_jobs bj
                                            WHERE bj.entity_id IN (ll.media_asset_id,w.id,p.id,gp.id)
                                              AND bj.state IN ('Queued','RetailSearching','RetailMatched','BridgeSearching','QidResolved','Hydrating','UniverseEnriching'))
                            THEN 1 ELSE 0 END AS RowBackground,
                       CASE WHEN lfo.status IN ({OpenOperationStatusSql}) THEN 1 ELSE 0 END AS FileOpOpen
                       {rankingColumns}
                FROM latest_logs ll
                JOIN media_assets ma ON ma.id = ll.media_asset_id
                JOIN editions e ON e.id = ma.edition_id
                JOIN works w ON w.id = e.work_id
                LEFT JOIN works p ON p.id = w.parent_work_id
                LEFT JOIN works gp ON gp.id = p.parent_work_id
                LEFT JOIN latest_file_operations lfo ON lfo.entity_id = ll.media_asset_id
                WHERE (NOT {WorkReadinessSql.ReadyMarkPredicate("w")}
                       OR julianday({AddedAtSql}) >= julianday(@periodStart)
                       OR ll.media_asset_id IN (SELECT EntityId FROM live_signals)
                       OR w.id IN (SELECT EntityId FROM live_signals)
                       OR p.id IN (SELECT EntityId FROM live_signals)
                       OR gp.id IN (SELECT EntityId FROM live_signals))
                  AND {PresentationTitleSql}
            ),
            grouped AS (
                SELECT GroupId,
                       MAX(MediaType) AS MediaType,
                       MIN(RowReady) AS AllReady,
                       -- Same rule as BuildGroup: an own intake failure, or a failure no older than the group's newest file.
                       CASE WHEN MAX(OwnIntakeFailed) = 1 OR (MAX(FailedAtDay) > 0 AND MAX(FailedAtDay) >= MAX(ArrivedAtDay))
                            THEN 1 ELSE 0 END AS AnyFailed,
                       MAX(NeedsReview) AS AnyReview,
                       MAX(RowHold) AS AnyHold,
                       MAX(RowBackground) AS AnyBackground,
                       MAX(FileOpOpen) AS AnyFileOp
                       {rankingAggregates}
                FROM scoped
                GROUP BY GroupId
            )
            """;
    }

    // Groups whose BuildGroup availability would be "review" or "failed" (StatusLabel "Needs review" / "Failed"),
    // among the groups with a file whose Work has been Ready. It is evaluated over every such row of the group, as
    // BuildGroup does, so the search, lane and date filters on the key query cannot change a group's status. Keep
    // these conditions in step with BuildGroup (needsReview / terminalFailure) and LoadOperationsAsync.
    private static readonly string AttentionGroupsCte = $"""
        attention_groups AS (
            SELECT {PresentationGroupSql} AS GroupId
            FROM latest_logs ll
            JOIN media_assets ma ON ma.id = ll.media_asset_id
            JOIN editions e ON e.id = ma.edition_id
            JOIN works w ON w.id = e.work_id
            LEFT JOIN works p ON p.id = w.parent_work_id
            LEFT JOIN works gp ON gp.id = p.parent_work_id
            LEFT JOIN latest_file_operations lfo ON lfo.entity_id = ll.media_asset_id
            WHERE {AddedAtSql} IS NOT NULL
            GROUP BY {PresentationGroupSql}
            HAVING MAX(CASE WHEN EXISTS (SELECT 1 FROM review_queue rq
                                         WHERE rq.entity_id IN (ll.media_asset_id,w.id,p.id,gp.id)
                                           AND rq.status = 'Pending' AND rq.review_ready_at IS NOT NULL)
                                 OR (SELECT ij.state FROM ({WorkIdentityJobsSql}) ij
                                     ORDER BY ij.updated_at DESC, ij.created_at DESC LIMIT 1)
                                    IN ('QidNoMatch','QidNeedsReview','RetailMatchedNeedsReview')
                                 OR lfo.status IN ('failed_terminal','dead_lettered')
                            THEN 1 ELSE 0 END) = 1
                -- A failure other than the file's own intake counts only when no older than the group's newest file.
                OR MAX(COALESCE((SELECT MAX(julianday(mo.updated_at)) FROM media_operations mo
                                 WHERE mo.entity_id IN (ll.media_asset_id,w.id,p.id,gp.id)
                                   AND mo.status IN ('failed_terminal','dead_lettered')), 0),
                       COALESCE((SELECT MAX(julianday(fj.updated_at)) FROM identity_jobs fj
                                 WHERE fj.entity_id IN (ll.media_asset_id,w.id,p.id,gp.id)
                                   AND fj.state = 'Failed'), 0))
                   >= MAX(julianday(ll.created_at))
                   AND MAX(COALESCE((SELECT MAX(julianday(mo.updated_at)) FROM media_operations mo
                                     WHERE mo.entity_id IN (ll.media_asset_id,w.id,p.id,gp.id)
                                       AND mo.status IN ('failed_terminal','dead_lettered')), 0),
                           COALESCE((SELECT MAX(julianday(fj.updated_at)) FROM identity_jobs fj
                                     WHERE fj.entity_id IN (ll.media_asset_id,w.id,p.id,gp.id)
                                       AND fj.state = 'Failed'), 0)) > 0
        ),
        """;
}
