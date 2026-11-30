using Dapper;
using MediaEngine.Domain.Constants;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage.ReadServices;

public sealed class ReviewDisplayRow
{
    public Guid Id { get; init; }
    public Guid EntityId { get; init; }
    public string EntityType { get; init; } = string.Empty;
    public string Trigger { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public string? ProposedCollectionId { get; init; }
    public double? ConfidenceScore { get; init; }
    public string? CandidatesJson { get; init; }
    public string? Detail { get; init; }
    public string? CreatedAt { get; init; }
    public string? ResolvedAt { get; init; }
    public string? ResolvedBy { get; init; }
    public Guid? SourceOperationId { get; init; }
    public string? SourceCapabilityId { get; init; }
    public string? SourceCapabilitySubKey { get; init; }
    public string? ReviewReadyAt { get; init; }
    public string? AutomationCompletedAt { get; init; }
    public Guid? AssetId { get; init; }
    public Guid? WorkId { get; init; }
    public string? MediaType { get; init; }
    public string? EntityTitle { get; init; }
    public string? CoverUrl { get; init; }
    public string? FilePath { get; init; }
    public string? LibraryId { get; init; }
}

public sealed class ReviewReasonCountRow
{
    public string? Trigger { get; init; }
    public string? Detail { get; init; }
    public long Count { get; init; }
}

/// <summary>A review item with the identifiers and facts found for it.</summary>
public sealed record ReviewDisplayItem(
    ReviewDisplayRow Row,
    Dictionary<string, string> BridgeIdentifiers,
    Dictionary<string, string> DetectedFacts);

/// <summary>
/// Reads the Needs Review list and its counts. The list shows items the Engine has finished working on, that still have their file or
/// Work, and that are not in a Vault library; items matched except for their Wikidata link are hidden unless they are books or audiobooks.
/// </summary>
public sealed class ReviewQueueReadRepository(IDatabaseConnection db)
{
    private static readonly string[] BridgeIdentifierKeys =
    [
        "isbn",
        "isbn_13",
        "isbn_10",
        "asin",
        "audible_id",
        "apple_books_id",
        "tmdb_id",
        "imdb_id",
        "tvdb_id",
        "musicbrainz_release_group_id",
        "musicbrainz_release_id",
        "musicbrainz_recording_id",
        "wikidata_qid",
    ];

    private static readonly string[] DetectedFactKeys =
    [
        "title", "author", "artist", "album", "album_artist", "director", "narrator",
        "year", "release_date", "runtime", "duration", "duration_sec", "language",
        "track_number", "disc_number", "isrc", "show_name", "season_number",
        "episode_number", "episode_title", "isbn", "file_name",
    ];

    /// <summary>The kept-by-a-person items the list would show, counted without reading them.</summary>
    public Task<int> CountKeptAsync(
        string? libraryId,
        IReadOnlyCollection<string> hiddenTriggers,
        IReadOnlyCollection<string> canonicalShownTypes,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        using var conn = db.CreateConnection();
        // The same items GetKeptAsync lists, counted without reading them: kept by a person, review-ready, an entity that still exists,
        // never a Vault entity, and never a Wikidata-only item (the list hides those).
        return Task.FromResult<int>(conn.ExecuteScalar<int>($$"""
            SELECT COUNT(*)
            FROM review_queue rq
            WHERE rq.status = @status
              AND rq.resolved_by = @resolvedBy
              AND rq.review_ready_at IS NOT NULL
              AND {{NeedsReviewHiddenSql.NotHiddenSql("rq")}}
              AND (
                    (rq.entity_type = 'MediaAsset' AND EXISTS (SELECT 1 FROM media_assets ma WHERE ma.id = rq.entity_id))
                 OR (rq.entity_type = 'Work' AND EXISTS (SELECT 1 FROM works w WHERE w.id = rq.entity_id))
                 OR (rq.entity_type NOT IN ('MediaAsset', 'Work'))
              )
              AND {{VaultSql.NotVaultEntity("rq.entity_id")}}
              AND (@libraryId IS NULL OR EXISTS (
                    SELECT 1 FROM media_assets ma
                    WHERE lower(ma.library_id) = lower(@libraryId)
                      AND ma.id = CASE
                            WHEN rq.entity_type = 'MediaAsset' THEN rq.entity_id
                            WHEN rq.entity_type = 'Work' THEN (
                                SELECT ma2.id FROM editions e JOIN media_assets ma2 ON ma2.edition_id = e.id
                                WHERE e.work_id = rq.entity_id ORDER BY ma2.file_path_root LIMIT 1)
                          END));
            """, new
        {
            status = ReviewStatus.Dismissed,
            resolvedBy = ReviewStatus.KeptByUser,
            hidden = hiddenTriggers.ToArray(),
            canonicalTypes = canonicalShownTypes.ToArray(),
            libraryId = string.IsNullOrWhiteSpace(libraryId) ? null : libraryId.Trim(),
        }));
    }

    /// <summary>Pending review items per library, the same items the list shows.</summary>
    public Task<IReadOnlyDictionary<string, int>> CountPendingByLibraryAsync(
        IReadOnlyCollection<string> hiddenTriggers,
        IReadOnlyCollection<string> canonicalShownTypes,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        using var conn = db.CreateConnection();
        // The same items the Needs Review list shows: pending and review-ready, a Work through its first asset, never a Vault entity,
        // and never a Wikidata-only item (the list hides those).
        var rows = conn.Query<(string LibraryId, int Count)>($$"""
            SELECT lower(ma.library_id) AS LibraryId, COUNT(*) AS Count
            FROM review_queue rq
            JOIN media_assets ma ON ma.id = CASE
                WHEN rq.entity_type = 'MediaAsset' THEN rq.entity_id
                WHEN rq.entity_type = 'Work' THEN (
                    SELECT ma2.id FROM editions e JOIN media_assets ma2 ON ma2.edition_id = e.id
                    WHERE e.work_id = rq.entity_id ORDER BY ma2.file_path_root LIMIT 1)
                END
            WHERE rq.status = @status
              AND rq.review_ready_at IS NOT NULL
              AND {{NeedsReviewHiddenSql.NotHiddenSql("rq")}}
              AND {{VaultSql.NotVaultEntity("rq.entity_id")}}
              AND ma.library_id IS NOT NULL AND ma.library_id <> ''
            GROUP BY lower(ma.library_id)
            """, new
        {
            status = ReviewStatus.Pending,
            hidden = hiddenTriggers.ToArray(),
            canonicalTypes = canonicalShownTypes.ToArray()
        });
        return Task.FromResult<IReadOnlyDictionary<string, int>>(rows.ToDictionary(row => row.LibraryId, row => row.Count, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>The review items with the given status (newest first), each with its identifiers and detected facts.</summary>
    public Task<List<ReviewDisplayItem>> ReadItemsAsync(int limit, string? libraryId, string status, string? resolvedBy, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        using var conn = db.CreateConnection();
        var rows = (conn.Query<ReviewDisplayRow>($$"""
            WITH pending AS (
                SELECT
                    rq.id,
                    rq.entity_id,
                    rq.entity_type,
                    rq.trigger,
                    rq.status,
                    rq.proposed_collection_id,
                    rq.confidence_score,
                    rq.candidates_json,
                    rq.detail,
                    rq.created_at,
                    rq.resolved_at,
                    rq.resolved_by,
                    rq.source_operation_id,
                    rq.source_capability_id,
                    rq.source_capability_sub_key,
                    rq.review_ready_at,
                    rq.automation_completed_at,
                    CASE
                        WHEN rq.entity_type = 'MediaAsset' THEN rq.entity_id
                        WHEN rq.entity_type = 'Work' THEN (
                            SELECT ma.id
                            FROM editions e
                            JOIN media_assets ma ON ma.edition_id = e.id
                            WHERE e.work_id = rq.entity_id
                            ORDER BY ma.file_path_root
                            LIMIT 1
                        )
                        ELSE NULL
                    END AS asset_id,
                    CASE
                        WHEN rq.entity_type = 'Work' THEN rq.entity_id
                        WHEN rq.entity_type = 'MediaAsset' THEN (
                            SELECT e.work_id
                            FROM media_assets ma
                            JOIN editions e ON e.id = ma.edition_id
                            WHERE ma.id = rq.entity_id
                            LIMIT 1
                        )
                        ELSE NULL
                    END AS work_id
                FROM review_queue rq
                WHERE rq.status = @status
                  AND (@resolvedBy IS NULL OR rq.resolved_by = @resolvedBy)
                  AND rq.review_ready_at IS NOT NULL
                  AND {{VaultSql.NotVaultEntity("rq.entity_id")}}
            )
            SELECT
                p.id AS Id,
                p.entity_id AS EntityId,
                p.entity_type AS EntityType,
                p.trigger AS Trigger,
                p.status AS Status,
                p.proposed_collection_id AS ProposedCollectionId,
                p.confidence_score AS ConfidenceScore,
                p.candidates_json AS CandidatesJson,
                p.detail AS Detail,
                p.created_at AS CreatedAt,
                p.resolved_at AS ResolvedAt,
                p.resolved_by AS ResolvedBy,
                p.source_operation_id AS SourceOperationId,
                p.source_capability_id AS SourceCapabilityId,
                p.source_capability_sub_key AS SourceCapabilitySubKey,
                p.review_ready_at AS ReviewReadyAt,
                p.automation_completed_at AS AutomationCompletedAt,
                p.asset_id AS AssetId,
                p.work_id AS WorkId,
                COALESCE(
                    (SELECT cv.value FROM canonical_values cv WHERE cv.entity_id = p.work_id AND cv.key IN ('title', 'episode_title') AND cv.value <> '' ORDER BY CASE cv.key WHEN 'title' THEN 0 ELSE 1 END LIMIT 1),
                    (SELECT cv.value FROM canonical_values cv WHERE cv.entity_id = p.asset_id AND cv.key IN ('title', 'episode_title', 'file_name') AND cv.value <> '' ORDER BY CASE cv.key WHEN 'title' THEN 0 WHEN 'episode_title' THEN 1 ELSE 2 END LIMIT 1),
                    p.detail,
                    ma.file_path_root
                ) AS EntityTitle,
                COALESCE(
                    (SELECT cv.value FROM canonical_values cv WHERE cv.entity_id = p.asset_id AND cv.key IN ('media_type', 'media_type_detected') AND cv.value <> '' LIMIT 1),
                    (SELECT cv.value FROM canonical_values cv WHERE cv.entity_id = p.work_id AND cv.key IN ('media_type', 'media_type_detected') AND cv.value <> '' LIMIT 1),
                    w.media_type
                ) AS MediaType,
                COALESCE(
                    (SELECT cv.value FROM canonical_values cv WHERE cv.entity_id = p.asset_id AND cv.key IN ('cover_url', 'cover', 'poster_url') AND cv.value <> '' ORDER BY CASE cv.key WHEN 'cover_url' THEN 0 WHEN 'cover' THEN 1 ELSE 2 END LIMIT 1),
                    (SELECT cv.value FROM canonical_values cv WHERE cv.entity_id = p.work_id AND cv.key IN ('cover_url', 'cover', 'poster_url') AND cv.value <> '' ORDER BY CASE cv.key WHEN 'cover_url' THEN 0 WHEN 'cover' THEN 1 ELSE 2 END LIMIT 1)
                ) AS CoverUrl,
                ma.file_path_root AS FilePath,
                ma.library_id AS LibraryId
            FROM pending p
            LEFT JOIN media_assets ma ON ma.id = p.asset_id
            LEFT JOIN works w ON w.id = p.work_id
            WHERE ((p.entity_type = 'MediaAsset' AND ma.id IS NOT NULL)
               OR (p.entity_type = 'Work' AND w.id IS NOT NULL)
               OR (p.entity_type NOT IN ('MediaAsset', 'Work')))
              AND (@libraryId IS NULL OR (ma.id IS NOT NULL AND lower(ma.library_id) = lower(@libraryId)))
            ORDER BY p.created_at DESC
            LIMIT @limit;
            """, new { status, resolvedBy, limit, libraryId })).AsList();

        var result = new List<ReviewDisplayItem>(rows.Count);
        foreach (var row in rows)
        {
            var bridgeIds = ReadBridgeIdentifiers(conn, row, ct);
            var detectedFacts = ReadDetectedFacts(conn, row, ct);
            result.Add(new ReviewDisplayItem(row, bridgeIds, detectedFacts));
        }

        return Task.FromResult<List<ReviewDisplayItem>>(result);
    }

    /// <summary>One review item with its identifiers and detected facts, or null when it is missing or in a Vault library.</summary>
    public Task<ReviewDisplayItem?> ReadItemAsync(Guid id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        using var conn = db.CreateConnection();
        var row = conn.QueryFirstOrDefault<ReviewDisplayRow>($$"""
            WITH item AS (
                SELECT
                    rq.id,
                    rq.entity_id,
                    rq.entity_type,
                    rq.trigger,
                    rq.status,
                    rq.proposed_collection_id,
                    rq.confidence_score,
                    rq.candidates_json,
                    rq.detail,
                    rq.created_at,
                    rq.resolved_at,
                    rq.resolved_by,
                    rq.source_operation_id,
                    rq.source_capability_id,
                    rq.source_capability_sub_key,
                    rq.review_ready_at,
                    rq.automation_completed_at,
                    CASE
                        WHEN rq.entity_type = 'MediaAsset' THEN rq.entity_id
                        WHEN rq.entity_type = 'Work' THEN (
                            SELECT ma.id
                            FROM editions e
                            JOIN media_assets ma ON ma.edition_id = e.id
                            WHERE e.work_id = rq.entity_id
                            ORDER BY ma.file_path_root
                            LIMIT 1
                        )
                        ELSE NULL
                    END AS asset_id,
                    CASE
                        WHEN rq.entity_type = 'Work' THEN rq.entity_id
                        WHEN rq.entity_type = 'MediaAsset' THEN (
                            SELECT e.work_id
                            FROM media_assets ma
                            JOIN editions e ON e.id = ma.edition_id
                            WHERE ma.id = rq.entity_id
                            LIMIT 1
                        )
                        ELSE NULL
                    END AS work_id
                FROM review_queue rq
                WHERE rq.id = @id
                  AND {{VaultSql.NotVaultEntity("rq.entity_id")}}
            )
            SELECT
                i.id AS Id,
                i.entity_id AS EntityId,
                i.entity_type AS EntityType,
                i.trigger AS Trigger,
                i.status AS Status,
                i.proposed_collection_id AS ProposedCollectionId,
                i.confidence_score AS ConfidenceScore,
                i.candidates_json AS CandidatesJson,
                i.detail AS Detail,
                i.created_at AS CreatedAt,
                i.resolved_at AS ResolvedAt,
                i.resolved_by AS ResolvedBy,
                i.source_operation_id AS SourceOperationId,
                i.source_capability_id AS SourceCapabilityId,
                i.source_capability_sub_key AS SourceCapabilitySubKey,
                i.review_ready_at AS ReviewReadyAt,
                i.automation_completed_at AS AutomationCompletedAt,
                i.asset_id AS AssetId,
                i.work_id AS WorkId,
                COALESCE(
                    (SELECT cv.value FROM canonical_values cv WHERE cv.entity_id = i.work_id AND cv.key IN ('title', 'episode_title') AND cv.value <> '' ORDER BY CASE cv.key WHEN 'title' THEN 0 ELSE 1 END LIMIT 1),
                    (SELECT cv.value FROM canonical_values cv WHERE cv.entity_id = i.asset_id AND cv.key IN ('title', 'episode_title', 'file_name') AND cv.value <> '' ORDER BY CASE cv.key WHEN 'title' THEN 0 WHEN 'episode_title' THEN 1 ELSE 2 END LIMIT 1),
                    i.detail,
                    ma.file_path_root
                ) AS EntityTitle,
                COALESCE(
                    (SELECT cv.value FROM canonical_values cv WHERE cv.entity_id = i.asset_id AND cv.key IN ('media_type', 'media_type_detected') AND cv.value <> '' LIMIT 1),
                    (SELECT cv.value FROM canonical_values cv WHERE cv.entity_id = i.work_id AND cv.key IN ('media_type', 'media_type_detected') AND cv.value <> '' LIMIT 1),
                    w.media_type
                ) AS MediaType,
                COALESCE(
                    (SELECT cv.value FROM canonical_values cv WHERE cv.entity_id = i.asset_id AND cv.key IN ('cover_url', 'cover', 'poster_url') AND cv.value <> '' ORDER BY CASE cv.key WHEN 'cover_url' THEN 0 WHEN 'cover' THEN 1 ELSE 2 END LIMIT 1),
                    (SELECT cv.value FROM canonical_values cv WHERE cv.entity_id = i.work_id AND cv.key IN ('cover_url', 'cover', 'poster_url') AND cv.value <> '' ORDER BY CASE cv.key WHEN 'cover_url' THEN 0 WHEN 'cover' THEN 1 ELSE 2 END LIMIT 1)
                ) AS CoverUrl,
                ma.file_path_root AS FilePath,
                ma.library_id AS LibraryId
            FROM item i
            LEFT JOIN media_assets ma ON ma.id = i.asset_id
            LEFT JOIN works w ON w.id = i.work_id
            WHERE (i.entity_type = 'MediaAsset' AND ma.id IS NOT NULL)
               OR (i.entity_type = 'Work' AND w.id IS NOT NULL)
               OR (i.entity_type NOT IN ('MediaAsset', 'Work'));
            """, new { id });

        if (row is null)
        {
            return Task.FromResult<ReviewDisplayItem?>(null);
        }

        var bridgeIds = ReadBridgeIdentifiers(conn, row, ct);
        var detectedFacts = ReadDetectedFacts(conn, row, ct);
        return Task.FromResult<ReviewDisplayItem?>(new ReviewDisplayItem(row, bridgeIds, detectedFacts));
    }

    /// <summary>How many pending review items the list would show.</summary>
    public Task<int> CountPendingAsync(
        IReadOnlyCollection<string> hiddenTriggers,
        IReadOnlyCollection<string> canonicalShownTypes,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        using var conn = db.CreateConnection();
        return Task.FromResult<int>(conn.ExecuteScalar<int>($$"""
            SELECT COUNT(DISTINCT rq.id)
            FROM review_queue rq
            WHERE rq.status = @status
              AND rq.review_ready_at IS NOT NULL
              AND (
                    (rq.entity_type = 'MediaAsset' AND EXISTS (
                        SELECT 1 FROM media_assets ma WHERE ma.id = rq.entity_id
                    ))
                 OR (rq.entity_type = 'Work' AND EXISTS (
                        SELECT 1 FROM works w WHERE w.id = rq.entity_id
                    ))
                 OR (rq.entity_type NOT IN ('MediaAsset', 'Work'))
              )
              AND {{NeedsReviewHiddenSql.NotHiddenSql("rq")}}
              AND {{VaultSql.NotVaultEntity("rq.entity_id")}};
            """, new
        {
            status = ReviewStatus.Pending,
            hidden = hiddenTriggers.ToArray(),
            canonicalTypes = canonicalShownTypes.ToArray()
        }));
    }

    /// <summary>The pending review items grouped by reason (trigger and detail).</summary>
    public Task<IReadOnlyList<ReviewReasonCountRow>> ReadPendingReasonCountsAsync(
        IReadOnlyCollection<string> hiddenTriggers,
        IReadOnlyCollection<string> canonicalShownTypes,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        using var conn = db.CreateConnection();
        var rows = conn.Query<ReviewReasonCountRow>($$"""
            SELECT rq.trigger AS Trigger, rq.detail AS Detail, COUNT(DISTINCT rq.id) AS Count
            FROM review_queue rq
            WHERE rq.status = @status
              AND rq.review_ready_at IS NOT NULL
              AND (
                    (rq.entity_type = 'MediaAsset' AND EXISTS (
                        SELECT 1 FROM media_assets ma WHERE ma.id = rq.entity_id
                    ))
                 OR (rq.entity_type = 'Work' AND EXISTS (
                        SELECT 1 FROM works w WHERE w.id = rq.entity_id
                    ))
                 OR (rq.entity_type NOT IN ('MediaAsset', 'Work'))
              )
              AND {{NeedsReviewHiddenSql.NotHiddenSql("rq")}}
              AND {{VaultSql.NotVaultEntity("rq.entity_id")}}
            GROUP BY rq.trigger, rq.detail;
            """, new
        {
            status = ReviewStatus.Pending,
            hidden = hiddenTriggers.ToArray(),
            canonicalTypes = canonicalShownTypes.ToArray()
        });

        return Task.FromResult<IReadOnlyList<ReviewReasonCountRow>>(rows.ToList());
    }

    private static Dictionary<string, string> ReadDetectedFacts(
        System.Data.IDbConnection conn,
        ReviewDisplayRow row,
        CancellationToken ct)
    {
        var entityIds = new[] { row.EntityId, row.AssetId, row.WorkId }
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToArray();

        if (entityIds.Length == 0)
        {
            return [];
        }

        var command = new CommandDefinition("""
            SELECT key AS Key, value AS Value
            FROM canonical_values
            WHERE entity_id IN @entityIds
              AND key IN @keys
              AND value IS NOT NULL
              AND value <> ''
            ORDER BY CASE key WHEN 'title' THEN 0 WHEN 'episode_title' THEN 1 ELSE 2 END;
            """, new
        {
            entityIds = entityIds.Select(GuidSql.ToBlob).ToArray(),
            keys = DetectedFactKeys,
        }, cancellationToken: ct);

        var rows = conn.Query<KeyValueRow>(command);
        return rows
            .GroupBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Value, StringComparer.OrdinalIgnoreCase);
    }

    private static Dictionary<string, string> ReadBridgeIdentifiers(
        System.Data.IDbConnection conn,
        ReviewDisplayRow row,
        CancellationToken ct)
    {
        var entityIds = new[] { row.EntityId, row.AssetId, row.WorkId }
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToArray();

        if (entityIds.Length == 0)
        {
            return [];
        }

        var command = new CommandDefinition("""
            SELECT key AS Key, value AS Value
            FROM canonical_values
            WHERE entity_id IN @entityIds
              AND key IN @keys
              AND value IS NOT NULL
              AND value <> ''
            ORDER BY
                CASE key
                    WHEN 'wikidata_qid' THEN 0
                    WHEN 'isbn_13' THEN 1
                    WHEN 'isbn' THEN 2
                    ELSE 3
                END;
            """, new { entityIds = entityIds.Select(GuidSql.ToBlob).ToArray(), keys = BridgeIdentifierKeys }, cancellationToken: ct);

        var rows = conn.Query<KeyValueRow>(command);
        return rows
            .GroupBy(r => r.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.First().Value,
                StringComparer.OrdinalIgnoreCase);
    }

    private sealed record KeyValueRow(string Key, string Value);
}
