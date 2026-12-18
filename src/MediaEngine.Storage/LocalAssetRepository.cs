using System.Text.Json;
using Dapper;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.PersonalMedia;
using MediaEngine.Storage.Contracts;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage;

/// <summary>
/// Stores personal-library items independently from catalogue identities.
/// Logical items, hash-addressed files, and observed source paths are separate
/// so compound assets and exact duplicates retain truthful provenance.
/// </summary>
public sealed class LocalAssetRepository(IDatabaseConnection database) : ILocalAssetRepository
{
    public Guid? FindUnchangedPhoto(Guid libraryId, Guid? spaceId, Guid? ownerId, LocalAssetFileRegistration file,
        DateTimeOffset created, int scanVersion, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return connection.QuerySingleOrDefault<Guid?>(new CommandDefinition("""
            SELECT MIN(li.id)
              FROM local_file_sources s
              JOIN local_files f ON f.id = s.file_id
              JOIN local_item_files link ON link.file_id = f.id AND link.role = 'primary'
              JOIN local_items li ON li.id = link.item_id AND li.library_id = s.library_id
              JOIN local_item_metadata m ON m.item_id = li.id
             WHERE s.library_id = @libraryId AND s.source_id = @SourceId
               AND s.file_path = @FilePath COLLATE NOCASE AND s.file_path = @FilePath COLLATE BINARY
               AND s.modified_at = @ModifiedAt AND s.missing_since IS NULL
               AND f.content_hash = @ContentHash AND f.byte_size = @ByteSize
               AND li.scope_kind = @scope AND li.personal_space_id IS @spaceId AND li.owner_profile_id IS @ownerId
               AND li.media_kind = 'image' AND li.primary_file_name = @FileName AND li.primary_mime_type = @MimeType
               AND li.missing_since IS NULL AND li.trashed_at IS NULL
               AND m.range_version = @detector AND m.scan_version = @scanVersion AND m.scan_created_at = @created
               AND NOT EXISTS (SELECT 1 FROM local_item_files l WHERE l.item_id = li.id AND l.role <> 'primary')
               AND NOT EXISTS (SELECT 1 FROM local_file_sources other WHERE other.file_id = f.id
                               AND other.library_id = s.library_id AND other.id <> s.id)
            HAVING COUNT(*) = 1;
            """, new
        {
            libraryId,
            spaceId,
            ownerId,
            scope = spaceId is null ? LocalAssetScopeKinds.Shared : LocalAssetScopeKinds.Personal,
            file.SourceId,
            file.FilePath,
            file.ModifiedAt,
            file.ContentHash,
            file.ByteSize,
            file.FileName,
            file.MimeType,
            detector = PhotoRangeFacts.DetectorVersion,
            scanVersion,
            created,
        }, cancellationToken: ct));
    }

    private sealed class ItemRow
    {
        public Guid Id { get; init; }
        public string ScopeKind { get; init; } = LocalAssetScopeKinds.Personal;
        public Guid LibraryId { get; init; }
        public Guid? PersonalSpaceId { get; init; }
        public Guid? OwnerProfileId { get; init; }
        public string MediaKind { get; init; } = string.Empty;
        public string? ContentKind { get; init; }
        public Guid? AddedByProfileId { get; init; }
        public string? AddedByName { get; init; }
        public string? Title { get; init; }
        public string FileName { get; init; } = string.Empty;
        public string MimeType { get; init; } = string.Empty;
        public DateTimeOffset? CapturedAt { get; init; }
        public DateTimeOffset? EmbeddedCapturedAt { get; init; }
        public long CapturedAtUserOverride { get; init; }
        public DateTimeOffset CreatedAt { get; init; }
        public int? Width { get; init; }
        public int? Height { get; init; }
        public double? DurationSeconds { get; init; }
        public int? PageCount { get; init; }
        public string? DeviceMake { get; init; }
        public string? DeviceModel { get; init; }
        public double? Latitude { get; init; }
        public double? Longitude { get; init; }
        public string? LocationName { get; init; }
        public string? LocationCity { get; init; }
        public string? LocationRegion { get; init; }
        public string? LocationCountry { get; init; }
        public string? LocationCountryCode { get; init; }
        public string? LocationSource { get; init; }
        public long LocationUserOverride { get; init; }
        public double? EmbeddedLatitude { get; init; }
        public double? EmbeddedLongitude { get; init; }
        public int Rating { get; init; }
        public string? Description { get; init; }
        public string? LensModel { get; init; }
        public string? ExposureTime { get; init; }
        public double? Aperture { get; init; }
        public int? Iso { get; init; }
        public double? FocalLengthMm { get; init; }
        public string? VideoCodec { get; init; }
        public double? FrameRate { get; init; }
        public string? DynamicRange { get; init; }
        public string? RangeEncoding { get; init; }
        public string? GainMapType { get; init; }
        public int? RangeVersion { get; init; }
        public string? TextSource { get; init; }
        public long TextTruncated { get; init; }
        public long TextEncrypted { get; init; }
        public long HasText { get; init; }
        public string? DocumentDate { get; init; }
        public Guid? CorrespondentId { get; init; }
        public string? CorrespondentName { get; init; }
        public string? CorrespondentColour { get; init; }
        public Guid? DocumentTypeId { get; init; }
        public string? DocumentTypeName { get; init; }
        public string? ArchiveNumber { get; init; }
        public string? Notes { get; init; }
        public string? FilingState { get; init; }
        public string? SuggestionsJson { get; init; }
        public long Favorite { get; init; }
        public long Hidden { get; init; }
        public DateTimeOffset? ArchivedAt { get; init; }
        public DateTimeOffset? TrashedAt { get; init; }
        public long FileMissing { get; init; }
        public long PartMissing { get; init; }
        public DateTimeOffset EffectiveAt { get; init; }
        public Guid? StackId { get; init; }
        public int StackSize { get; init; }
        public long SourceCount { get; init; }
        public long TotalCount { get; init; }
    }

    private sealed class FileRow
    {
        public Guid Id { get; init; }
        public string Role { get; init; } = string.Empty;
        public string? DerivativeKind { get; init; }
        public string MimeType { get; init; } = string.Empty;
        public long ByteSize { get; init; }
        public long SourceCount { get; init; }
        public string? FileName { get; init; }
    }

    private sealed class ItemFileRow
    {
        public Guid ItemId { get; init; }
        public Guid Id { get; init; }
        public string Role { get; init; } = string.Empty;
        public string? DerivativeKind { get; init; }
        public string MimeType { get; init; } = string.Empty;
        public long ByteSize { get; init; }
        public long SourceCount { get; init; }
        public string? FileName { get; init; }
    }

    private sealed class ItemTagRow
    {
        public Guid ItemId { get; init; }
        public Guid TagId { get; init; }
        public string Tag { get; init; } = string.Empty;
        public string? Colour { get; init; }
    }

    private sealed class FieldValueRow
    {
        public Guid FieldId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Kind { get; init; } = string.Empty;
        public string? TextValue { get; init; }
        public double? NumberValue { get; init; }
        public string? DateValue { get; init; }
        public long? BoolValue { get; init; }
    }

    private sealed class ContentRow
    {
        public Guid ItemId { get; init; }
        public Guid FileId { get; init; }
        public Guid LibraryId { get; init; }
        public Guid? OwnerProfileId { get; init; }
        public Guid? SourceId { get; init; }
        public Guid? DeviceId { get; init; }
        public string FilePath { get; init; } = string.Empty;
        public string MimeType { get; init; } = string.Empty;
        public long ByteSize { get; init; }
        public string ContentHash { get; init; } = string.Empty;
        public string Role { get; init; } = string.Empty;
        public string? DerivativeKind { get; init; }
    }

    private sealed class SearchDocumentRow
    {
        public string? Title { get; init; }
        public string FileName { get; init; } = string.Empty;
        public string MimeType { get; init; } = string.Empty;
        public string MediaKind { get; init; } = string.Empty;
        public string? CapturedAt { get; init; }
        public string? Device { get; init; }
        public string? Location { get; init; }
        public string? DocumentText { get; init; }
        public string? Tags { get; init; }
        public string? People { get; init; }
        public string? Filing { get; init; }
        public string? Notes { get; init; }
        public string? FieldText { get; init; }
    }

    public LocalAssetPageDto Query(LocalAssetQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ValidateQuery(query);
        ct.ThrowIfCancellationRequested();

        var mediaKinds = query.MediaKinds?
            .Where(kind => !string.IsNullOrWhiteSpace(kind))
            .Select(NormalizeMediaKind)
            .Distinct(StringComparer.Ordinal)
            .ToArray() ?? [];
        var searchExpression = BuildSearchExpression(query.Search);

        using var connection = database.CreateConnection();
        var rows = connection.Query<ItemRow>("""
            SELECT li.id AS Id, li.scope_kind AS ScopeKind,
                   li.library_id AS LibraryId,
                   li.personal_space_id AS PersonalSpaceId,
                   li.owner_profile_id AS OwnerProfileId,
                   li.media_kind AS MediaKind,
                   li.content_kind AS ContentKind, li.added_by_profile_id AS AddedByProfileId,
                   abp.display_name AS AddedByName,
                   li.title AS Title,
                   li.primary_file_name AS FileName,
                   li.primary_mime_type AS MimeType,
                   li.captured_at AS CapturedAt,
                   li.embedded_captured_at AS EmbeddedCapturedAt,
                   li.captured_at_user_override AS CapturedAtUserOverride,
                   li.created_at AS CreatedAt,
                   lm.width AS Width,
                   lm.height AS Height,
                   lm.duration_seconds AS DurationSeconds,
                   lm.page_count AS PageCount,
                   lm.device_make AS DeviceMake,
                   lm.device_model AS DeviceModel,
                   lm.latitude AS Latitude,
                   lm.longitude AS Longitude,
                   lm.location_name AS LocationName,
                   lm.location_city AS LocationCity, lm.location_region AS LocationRegion,
                   lm.location_country AS LocationCountry, lm.location_country_code AS LocationCountryCode,
                   lm.location_source AS LocationSource, lm.location_user_override AS LocationUserOverride,
                   lm.embedded_latitude AS EmbeddedLatitude, lm.embedded_longitude AS EmbeddedLongitude,
                   li.rating AS Rating, lm.description AS Description, lm.lens_model AS LensModel,
                   lm.exposure_time AS ExposureTime, lm.aperture AS Aperture, lm.iso AS Iso,
                   lm.focal_length_mm AS FocalLengthMm, lm.video_codec AS VideoCodec, lm.frame_rate AS FrameRate,
                   lm.dynamic_range AS DynamicRange, lm.range_encoding AS RangeEncoding,
                   lm.gain_map_type AS GainMapType, lm.range_version AS RangeVersion,
                   lm.text_source AS TextSource,
                   dd.document_date AS DocumentDate,
                   dd.correspondent_id AS CorrespondentId, dc.name AS CorrespondentName, dc.colour AS CorrespondentColour,
                   dd.doc_type_id AS DocumentTypeId, dt.name AS DocumentTypeName,
                   dd.archive_number AS ArchiveNumber, dd.notes AS Notes, dd.filing_state AS FilingState, dd.suggestions_json AS SuggestionsJson,
                   CASE WHEN lm.metadata_json IS NOT NULL AND json_valid(lm.metadata_json) THEN COALESCE(json_extract(lm.metadata_json, '$.document_text_truncated'), 0) ELSE 0 END AS TextTruncated,
                   CASE WHEN lm.metadata_json IS NOT NULL AND json_valid(lm.metadata_json) THEN COALESCE(json_extract(lm.metadata_json, '$.document_encrypted'), 0) ELSE 0 END AS TextEncrypted,
                   CASE WHEN lm.document_text IS NOT NULL AND lm.document_text <> '' THEN 1 ELSE 0 END AS HasText,
                   li.favorite AS Favorite,
                   li.hidden AS Hidden,
                   li.archived_at AS ArchivedAt,
                   li.trashed_at AS TrashedAt,
                   CASE WHEN li.missing_since IS NULL THEN 0 ELSE 1 END AS FileMissing, li.part_missing AS PartMissing,
                   COALESCE(li.captured_at, li.created_at) AS EffectiveAt,
                   (SELECT COUNT(DISTINCT lfs.id)
                      FROM local_item_files lif
                      JOIN local_file_sources lfs
                        ON lfs.file_id = lif.file_id AND lfs.library_id = li.library_id
                     WHERE lif.item_id = li.id) AS SourceCount,
                   COUNT(*) OVER() AS TotalCount
              FROM local_items li
              LEFT JOIN local_item_metadata lm ON lm.item_id = li.id
              LEFT JOIN doc_item_details dd ON dd.item_id = li.id
              LEFT JOIN doc_correspondents dc ON dc.id = dd.correspondent_id
              LEFT JOIN doc_types dt ON dt.id = dd.doc_type_id
              LEFT JOIN profiles abp ON abp.id = li.added_by_profile_id
             WHERE li.library_id = @LibraryId
               AND NOT EXISTS (SELECT 1 FROM vault_image_items vx WHERE vx.item_id = li.id)
               AND ((@HiddenOnly = 1 AND li.hidden = 1)
                    OR (@HiddenOnly = 0 AND (@IncludeHidden = 1 OR li.hidden = 0)))
               AND (@FavoritesOnly = 0 OR li.favorite = 1)
               AND (@Lifecycle = 3
                    OR (@Lifecycle = 0 AND li.archived_at IS NULL AND li.trashed_at IS NULL)
                    OR (@Lifecycle = 1 AND li.archived_at IS NOT NULL AND li.trashed_at IS NULL)
                    OR (@Lifecycle = 2 AND li.trashed_at IS NOT NULL))
               AND (li.missing_since IS NULL OR @IncludeMissing = 1 OR li.trashed_at IS NOT NULL)
               AND (@HasMediaKinds = 0 OR li.media_kind IN @MediaKinds)
               AND (@GalleryId IS NULL OR EXISTS (
                    SELECT 1 FROM view_gallery_items vgi
                     WHERE vgi.gallery_id = @GalleryId AND vgi.item_id = li.id))
               AND (@SearchExpression IS NULL OR EXISTS (
                    SELECT 1 FROM local_item_search lis
                      JOIN local_item_search_keys lsk ON lsk.rowid = lis.rowid
                     WHERE lsk.item_id = li.id
                       AND local_item_search MATCH @SearchExpression))
             ORDER BY COALESCE(li.captured_at, li.created_at) DESC, li.id
             LIMIT @Limit OFFSET @Offset;
            """, new
        {
            query.LibraryId,
            query.Offset,
            query.Limit,
            HiddenOnly = query.HiddenOnly ? 1 : 0,
            IncludeHidden = query.IncludeHidden ? 1 : 0,
            FavoritesOnly = query.FavoritesOnly ? 1 : 0,
            HasMediaKinds = mediaKinds.Length == 0 ? 0 : 1,
            MediaKinds = mediaKinds.Length == 0 ? [LocalAssetMediaKinds.Other] : mediaKinds,
            query.GalleryId,
            Lifecycle = (int)query.Lifecycle,
            IncludeMissing = query.IncludeMissing ? 1 : 0,
            SearchExpression = searchExpression,
        }).ToList();

        var items = MapItems(connection, rows);
        var total = rows.Count == 0 ? 0 : checked((int)rows[0].TotalCount);
        return new LocalAssetPageDto(
            items,
            query.Offset,
            query.Limit,
            total,
            query.Offset + items.Count < total);
    }

    public LocalAssetTimelinePage QueryTimeline(LocalAssetTimelineQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if ((query.AuthorizedLibraryIds is null || query.AuthorizedLibraryIds.Count == 0)
            && !query.IncludeSharedLibraryAssets)
        {
            throw new ArgumentException("At least one resolver-authorized library is required.", nameof(query));
        }

        if (query.AuthorizedLibraryIds?.Any(id => id == Guid.Empty) == true)
        {
            throw new ArgumentException("Authorized library IDs cannot be empty.", nameof(query));
        }

        if ((query.BeforeEffectiveAt.HasValue) != (query.BeforeItemId.HasValue))
        {
            throw new ArgumentException("Both timeline cursor values are required together.", nameof(query));
        }

        if (query.AnchorBefore.HasValue && query.BeforeEffectiveAt.HasValue)
        {
            throw new ArgumentException("A timeline date anchor cannot be combined with a cursor.", nameof(query));
        }

        if (query.Limit is < 1 or > 500)
        {
            throw new ArgumentOutOfRangeException(nameof(query), "Limit must be between 1 and 500.");
        }

        ct.ThrowIfCancellationRequested();

        var libraryIds = query.AuthorizedLibraryIds?.Distinct().ToArray() ?? [];
        var mediaKinds = query.MediaKinds?
            .Where(kind => !string.IsNullOrWhiteSpace(kind))
            .Select(NormalizeMediaKind)
            .Distinct(StringComparer.Ordinal)
            .ToArray() ?? [];
        var searchExpression = BuildSearchExpression(query.Search);
        // The Shared scope reads only the libraries the resolver authorized (the caller's household's), never every
        // household's shared assets.
        var parameters = new DynamicParameters();
        var libraryPredicate = ViewCatalogueSql.LibraryPredicate("li", libraryIds, parameters);
        var vaultPredicate = VaultPredicate(query.Vault, parameters);

        var smartRule = query.SmartRule is null
            ? new LocalAssetSmartRuleSql("1 = 1", new DynamicParameters())
            : query.Vault is null ? LocalAssetSmartRuleSqlCompiler.Compile(query.SmartRule) : LocalAssetSmartRuleSqlCompiler.CompileForVault(query.SmartRule);
        parameters.AddDynamicParams(new
        {
            query.IncludeHidden,
            query.HiddenOnly,
            query.FavoritesOnly,
            Lifecycle = (int)query.Lifecycle,
            HasMediaKinds = mediaKinds.Length == 0 ? 0 : 1,
            MediaKinds = mediaKinds.Length == 0 ? [LocalAssetMediaKinds.Other] : mediaKinds,
            query.GalleryId,
            SearchExpression = searchExpression,
            query.BeforeEffectiveAt,
            query.AddedBefore,
            query.AddedAfterKey,
            query.BeforeItemId,
            query.AnchorBefore,
            query.WithoutLocation,
            LocationSearch = string.IsNullOrWhiteSpace(query.Search) ? null : "%" + query.Search.Trim().Replace("~", "~~").Replace("%", "~%").Replace("_", "~_") + "%",
            PersonKey = query.PersonKey?.Trim().ToLowerInvariant(),
            query.From,
            query.To,
            query.TimelineEligibleOnly,
            HasOnThisDay = query.OnThisDay is null ? 0 : 1,
            OnThisDayMonthDay = query.OnThisDay is { } day ? $"{day.Month:00}-{day.Day:00}" : string.Empty,
            OnThisDayBeforeYear = query.OnThisDay?.BeforeYear.ToString("0000", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
            Take = query.Limit + 1,
        });
        AddKindAddedByAndSourceParameters(parameters, query);
        parameters.AddDynamicParams(smartRule.Parameters);
        var documentFilterPredicate = BuildDocumentFilter(query.DocumentFilter, parameters);

        var effectiveAtSql = query.SortByAddedAt ? "li.created_at" : "COALESCE(li.captured_at, li.created_at)";
        var dateComparison = query.Newer ? ">" : "<";
        var addedKeyComparison = query.Newer ? "<" : ">";
        var orderSql = query.SortByAddedAt ? "li.created_at DESC, lower(hex(li.id)) ASC" : "COALESCE(li.captured_at, li.created_at) DESC, li.id DESC";
        if (query.Newer)
        {
            orderSql = query.SortByAddedAt ? "li.created_at ASC, lower(hex(li.id)) DESC" : "COALESCE(li.captured_at, li.created_at) ASC, li.id ASC";
        }
        // A Documents sort pages by position (the caller passes the offset), not by the date boundary.
        if (DocumentSortSql(query.DocumentFilter?.Sort) is { } documentOrder)
        {
            orderSql = documentOrder;
        }

        parameters.Add("DocOffset", Math.Max(0, query.DocumentFilter?.Offset ?? 0));
        using var connection = database.CreateConnection();
        var rows = connection.Query<ItemRow>(new CommandDefinition($$"""
            SELECT li.id AS Id, li.scope_kind AS ScopeKind, li.library_id AS LibraryId,
                   li.personal_space_id AS PersonalSpaceId, li.owner_profile_id AS OwnerProfileId,
                   li.media_kind AS MediaKind, li.title AS Title,
                   li.content_kind AS ContentKind, li.added_by_profile_id AS AddedByProfileId,
                   abp.display_name AS AddedByName,
                   li.primary_file_name AS FileName, li.primary_mime_type AS MimeType,
                   li.captured_at AS CapturedAt, li.embedded_captured_at AS EmbeddedCapturedAt,
                   li.captured_at_user_override AS CapturedAtUserOverride, li.created_at AS CreatedAt,
                   lm.width AS Width, lm.height AS Height,
                   lm.duration_seconds AS DurationSeconds, lm.page_count AS PageCount,
                   lm.device_make AS DeviceMake, lm.device_model AS DeviceModel,
                   lm.latitude AS Latitude, lm.longitude AS Longitude,
                   lm.location_name AS LocationName,
                   lm.location_city AS LocationCity, lm.location_region AS LocationRegion,
                   lm.location_country AS LocationCountry, lm.location_country_code AS LocationCountryCode,
                   lm.location_source AS LocationSource, lm.location_user_override AS LocationUserOverride,
                   lm.embedded_latitude AS EmbeddedLatitude, lm.embedded_longitude AS EmbeddedLongitude,
                   li.rating AS Rating, lm.description AS Description, lm.lens_model AS LensModel,
                   lm.exposure_time AS ExposureTime, lm.aperture AS Aperture, lm.iso AS Iso,
                   lm.focal_length_mm AS FocalLengthMm, lm.video_codec AS VideoCodec, lm.frame_rate AS FrameRate,
                   lm.dynamic_range AS DynamicRange, lm.range_encoding AS RangeEncoding,
                   lm.gain_map_type AS GainMapType, lm.range_version AS RangeVersion,
                   lm.text_source AS TextSource,
                   dd.document_date AS DocumentDate,
                   dd.correspondent_id AS CorrespondentId, dc.name AS CorrespondentName, dc.colour AS CorrespondentColour,
                   dd.doc_type_id AS DocumentTypeId, dt.name AS DocumentTypeName,
                   dd.archive_number AS ArchiveNumber, dd.notes AS Notes, dd.filing_state AS FilingState, dd.suggestions_json AS SuggestionsJson,
                   CASE WHEN lm.metadata_json IS NOT NULL AND json_valid(lm.metadata_json) THEN COALESCE(json_extract(lm.metadata_json, '$.document_text_truncated'), 0) ELSE 0 END AS TextTruncated,
                   CASE WHEN lm.metadata_json IS NOT NULL AND json_valid(lm.metadata_json) THEN COALESCE(json_extract(lm.metadata_json, '$.document_encrypted'), 0) ELSE 0 END AS TextEncrypted,
                   CASE WHEN lm.document_text IS NOT NULL AND lm.document_text <> '' THEN 1 ELSE 0 END AS HasText,
                   li.favorite AS Favorite, li.hidden AS Hidden,
                   li.archived_at AS ArchivedAt, li.trashed_at AS TrashedAt,
                   CASE WHEN li.missing_since IS NULL THEN 0 ELSE 1 END AS FileMissing, li.part_missing AS PartMissing,
                   CASE WHEN @CollapseStacks THEN li.photo_stack_id END AS StackId,
                   CASE WHEN @CollapseStacks AND li.photo_stack_id IS NOT NULL THEN
                       (SELECT COUNT(*) {{StackMembers}}) ELSE 0 END AS StackSize,
                   {{effectiveAtSql}} AS EffectiveAt,
                   (SELECT COUNT(DISTINCT lfs.id)
                      FROM local_item_files lif
                      JOIN local_file_sources lfs
                        ON lfs.file_id = lif.file_id AND lfs.library_id = li.library_id
                     WHERE lif.item_id = li.id) AS SourceCount,
                   0 AS TotalCount
              FROM local_items li
              LEFT JOIN local_item_metadata lm ON lm.item_id = li.id
              LEFT JOIN doc_item_details dd ON dd.item_id = li.id
              LEFT JOIN doc_correspondents dc ON dc.id = dd.correspondent_id
              LEFT JOIN doc_types dt ON dt.id = dd.doc_type_id
              LEFT JOIN profiles abp ON abp.id = li.added_by_profile_id
              LEFT JOIN view_shared_assets vsa ON vsa.item_id = li.id
             WHERE ({{libraryPredicate}}) AND ({{vaultPredicate}})
               AND ((@HiddenOnly = 1 AND li.hidden = 1)
                    OR (@HiddenOnly = 0 AND (@IncludeHidden = 1 OR li.hidden = 0)))
               AND (@FavoritesOnly = 0 OR li.favorite = 1)
               AND (@Lifecycle = 3
                    OR (@Lifecycle = 0 AND li.archived_at IS NULL AND li.trashed_at IS NULL)
                    OR (@Lifecycle = 1 AND li.archived_at IS NOT NULL AND li.trashed_at IS NULL)
                    OR (@Lifecycle = 2 AND li.trashed_at IS NOT NULL))
               AND (@HasMediaKinds = 0 OR li.media_kind IN @MediaKinds)
               AND (@HasExcludedKinds = 0 OR li.content_kind IS NULL OR li.content_kind NOT IN @ExcludedKinds)
               AND (@HasAddedBy = 0 OR li.added_by_profile_id IN @AddedByIds)
               AND (@HasRatings = 0 OR (li.media_kind IN ('image', 'video') AND li.rating IN @Ratings))
               AND (@HasRanges = 0 OR (li.media_kind = 'image' AND COALESCE(lm.dynamic_range, 'unknown') IN @DynamicRanges))
               AND (@HasSources = 0 OR EXISTS (SELECT 1 FROM local_item_files sflif
                    JOIN local_file_sources sflfs ON sflfs.file_id = sflif.file_id AND sflfs.library_id = li.library_id
                   WHERE sflif.item_id = li.id AND sflfs.source_id IN @SourceIds))
               AND (@GalleryId IS NULL OR EXISTS (
                    SELECT 1 FROM view_gallery_items vgi
                     WHERE vgi.gallery_id = @GalleryId AND vgi.item_id = li.id))
               AND {{TimelineEligiblePredicate}}
               AND (@CollapseStacks = 0 OR li.photo_stack_id IS NULL OR li.id =
                    (SELECT peer.id {{StackMembers}} ORDER BY peer.photo_stack_order, peer.id LIMIT 1))
               AND {{MissingVisibilityPredicate}}
               AND ({{smartRule.Predicate}})
               AND ({{documentFilterPredicate}})
               AND (@SearchExpression IS NULL OR EXISTS (
                    SELECT 1 FROM local_item_search lis
                      JOIN local_item_search_keys lsk ON lsk.rowid = lis.rowid
                     WHERE lsk.item_id = li.id AND local_item_search MATCH @SearchExpression))
               AND (@AddedBefore IS NULL OR li.created_at {{dateComparison}} @AddedBefore
                    OR (li.created_at = @AddedBefore AND ('view:' || lower(hex(li.id))) {{addedKeyComparison}} @AddedAfterKey))
               AND (@BeforeEffectiveAt IS NULL
                    OR COALESCE(li.captured_at, li.created_at) {{dateComparison}} @BeforeEffectiveAt
                    OR (COALESCE(li.captured_at, li.created_at) = @BeforeEffectiveAt
                        AND li.id {{dateComparison}} @BeforeItemId))
               AND (@AnchorBefore IS NULL
                    OR COALESCE(li.captured_at, li.created_at) < @AnchorBefore)
               AND (@From IS NULL OR COALESCE(li.captured_at, li.created_at) >= @From)
               AND (@To IS NULL OR COALESCE(li.captured_at, li.created_at) <= @To)
               AND (@HasOnThisDay = 0 OR (strftime('%m-%d', COALESCE(li.captured_at, li.created_at)) = @OnThisDayMonthDay
                    AND strftime('%Y', COALESCE(li.captured_at, li.created_at)) < @OnThisDayBeforeYear))
               AND (@WithoutLocation = 0 OR @LocationSearch IS NULL OR lm.location_name LIKE @LocationSearch ESCAPE '~'
                    OR printf('%.3f,%.3f', ROUND(lm.latitude, 3), ROUND(lm.longitude, 3)) LIKE @LocationSearch ESCAPE '~')
               AND (@WithoutLocation = 0 OR lm.latitude IS NULL OR lm.longitude IS NULL
                    OR lm.latitude NOT BETWEEN -90 AND 90 OR lm.longitude NOT BETWEEN -180 AND 180)
               AND (@PersonKey IS NULL OR EXISTS (
                    SELECT 1 FROM local_item_annotations lia WHERE lia.item_id = li.id
                      AND LOWER(TRIM(lia.annotation_value)) = @PersonKey
                      AND (lia.annotation_kind IN ('person_name', 'named_person', 'face_name')
                           OR (lia.annotation_kind IN ('person_identity', 'face_identity') AND lia.reviewed_at IS NOT NULL))))
             ORDER BY {{orderSql}}
             LIMIT @Take OFFSET @DocOffset;
            """, parameters, cancellationToken: ct)).ToList();
        var hasMore = rows.Count > query.Limit;
        if (hasMore)
        {
            rows.RemoveAt(rows.Count - 1);
        }

        if (query.Newer)
        {
            rows.Reverse();
        }

        var items = AttachSnippets(connection, MapItems(connection, rows), searchExpression);
        var last = rows.LastOrDefault();
        return new LocalAssetTimelinePage(
            items,
            hasMore && last is not null ? new LocalAssetTimelineCursor(last.EffectiveAt, last.Id) : null,
            hasMore);
    }

    private sealed class ItemPersonRow
    {
        public Guid ItemId { get; init; }
        public string Person { get; init; } = string.Empty;
    }

    private sealed class TimelineBucketRow
    {
        public int Year { get; init; }
        public int Month { get; init; }
        public long AssetCount { get; init; }
        public DateTimeOffset EarliestAt { get; init; }
        public DateTimeOffset LatestAt { get; init; }
    }

    public IReadOnlyList<LocalAssetTimelineBucket> QueryTimelineIndex(
        LocalAssetTimelineQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if ((query.AuthorizedLibraryIds is null || query.AuthorizedLibraryIds.Count == 0)
            && !query.IncludeSharedLibraryAssets)
        {
            throw new ArgumentException("At least one resolver-authorized library is required.", nameof(query));
        }
        if (query.AuthorizedLibraryIds?.Any(id => id == Guid.Empty) == true)
        {
            throw new ArgumentException("Authorized library IDs cannot be empty.", nameof(query));
        }

        ct.ThrowIfCancellationRequested();
        var libraryIds = query.AuthorizedLibraryIds?.Distinct().ToArray() ?? [];
        var mediaKinds = query.MediaKinds?
            .Where(kind => !string.IsNullOrWhiteSpace(kind))
            .Select(NormalizeMediaKind)
            .Distinct(StringComparer.Ordinal)
            .ToArray() ?? [];
        var searchExpression = BuildSearchExpression(query.Search);
        // The Shared scope reads only the libraries the resolver authorized (the caller's household's), never every
        // household's shared assets.
        var parameters = new DynamicParameters();
        var libraryPredicate = ViewCatalogueSql.LibraryPredicate("li", libraryIds, parameters);
        var vaultPredicate = VaultPredicate(query.Vault, parameters);

        var smartRule = query.SmartRule is null
            ? new LocalAssetSmartRuleSql("1 = 1", new DynamicParameters())
            : query.Vault is null ? LocalAssetSmartRuleSqlCompiler.Compile(query.SmartRule) : LocalAssetSmartRuleSqlCompiler.CompileForVault(query.SmartRule);
        parameters.AddDynamicParams(new
        {
            query.From,
            query.To,
            query.IncludeHidden,
            query.HiddenOnly,
            query.FavoritesOnly,
            Lifecycle = (int)query.Lifecycle,
            HasMediaKinds = mediaKinds.Length == 0 ? 0 : 1,
            MediaKinds = mediaKinds.Length == 0 ? [LocalAssetMediaKinds.Other] : mediaKinds,
            query.GalleryId,
            SearchExpression = searchExpression,
            query.TimelineEligibleOnly,
        });
        AddKindAddedByAndSourceParameters(parameters, query);
        if (query.WithoutLocation)
        {
            parameters.Add("SearchExpression", null);
        }
        parameters.AddDynamicParams(smartRule.Parameters);
        // Tag filters count the same rows the list shows when a tag chip is on.
        var documentFilterPredicate = BuildDocumentFilter(query.DocumentFilter, parameters);

        using var connection = database.CreateConnection();
        var rows = connection.Query<TimelineBucketRow>(new CommandDefinition($$"""
            SELECT CAST(strftime('%Y', COALESCE(li.captured_at, li.created_at)) AS INTEGER) AS Year,
                   CAST(strftime('%m', COALESCE(li.captured_at, li.created_at)) AS INTEGER) AS Month,
                   COUNT(DISTINCT li.id) AS AssetCount,
                   MIN(COALESCE(li.captured_at, li.created_at)) AS EarliestAt,
                   MAX(COALESCE(li.captured_at, li.created_at)) AS LatestAt
              FROM local_items li
              LEFT JOIN local_item_metadata lm ON lm.item_id = li.id
              LEFT JOIN view_shared_assets vsa ON vsa.item_id = li.id
             WHERE ({{libraryPredicate}}) AND ({{vaultPredicate}})
               AND ((@HiddenOnly = 1 AND li.hidden = 1)
                    OR (@HiddenOnly = 0 AND (@IncludeHidden = 1 OR li.hidden = 0)))
               AND (@FavoritesOnly = 0 OR li.favorite = 1)
               AND (@Lifecycle = 3
                    OR (@Lifecycle = 0 AND li.archived_at IS NULL AND li.trashed_at IS NULL)
                    OR (@Lifecycle = 1 AND li.archived_at IS NOT NULL AND li.trashed_at IS NULL)
                    OR (@Lifecycle = 2 AND li.trashed_at IS NOT NULL))
               AND (@HasMediaKinds = 0 OR li.media_kind IN @MediaKinds)
               AND (@HasExcludedKinds = 0 OR li.content_kind IS NULL OR li.content_kind NOT IN @ExcludedKinds)
               AND (@HasAddedBy = 0 OR li.added_by_profile_id IN @AddedByIds)
               AND (@HasRatings = 0 OR (li.media_kind IN ('image', 'video') AND li.rating IN @Ratings))
               AND (@HasRanges = 0 OR (li.media_kind = 'image' AND COALESCE(lm.dynamic_range, 'unknown') IN @DynamicRanges))
               AND (@HasSources = 0 OR EXISTS (SELECT 1 FROM local_item_files sflif
                    JOIN local_file_sources sflfs ON sflfs.file_id = sflif.file_id AND sflfs.library_id = li.library_id
                   WHERE sflif.item_id = li.id AND sflfs.source_id IN @SourceIds))
               AND (@GalleryId IS NULL OR EXISTS (
                    SELECT 1 FROM view_gallery_items vgi
                     WHERE vgi.gallery_id = @GalleryId AND vgi.item_id = li.id))
               AND {{TimelineEligiblePredicate}}
               AND (@CollapseStacks = 0 OR li.photo_stack_id IS NULL OR li.id =
                    (SELECT peer.id {{StackMembers}} ORDER BY peer.photo_stack_order, peer.id LIMIT 1))
               AND {{MissingVisibilityPredicate}}
               AND (@From IS NULL OR COALESCE(li.captured_at, li.created_at) >= @From)
               AND (@To IS NULL OR COALESCE(li.captured_at, li.created_at) <= @To)
               AND ({{smartRule.Predicate}})
               AND ({{documentFilterPredicate}})
               AND (@SearchExpression IS NULL OR EXISTS (
                    SELECT 1 FROM local_item_search lis
                      JOIN local_item_search_keys lsk ON lsk.rowid = lis.rowid
                     WHERE lsk.item_id = li.id AND local_item_search MATCH @SearchExpression))
             GROUP BY Year, Month
             ORDER BY Year DESC, Month DESC;
            """, parameters, cancellationToken: ct)).ToList();
        return rows.Select(row => new LocalAssetTimelineBucket(
            row.Year,
            row.Month,
            checked((int)row.AssetCount),
            row.EarliestAt,
            row.LatestAt)).ToList();
    }

    // Choose the first still-visible member before paging or counting. If the preferred
    // cover is hidden, archived or missing, another photo represents the stack.
    private static readonly string StackMembers = """
        FROM local_items peer WHERE peer.photo_stack_id = li.photo_stack_id
        AND peer.library_id = li.library_id AND peer.owner_profile_id = li.owner_profile_id AND
        """ + " " + ViewPhotoGroupRepository.Eligible.Replace("li.", "peer.", StringComparison.Ordinal);

    /// <summary>
    /// Items whose files were deleted outside Library are hidden everywhere (Safer deleting in View D7). Only a search with the Missing
    /// filter on finds them, and Trash still lists its own so Empty Trash can clear them.
    /// </summary>
    private const string MissingVisibilityPredicate = "(li.missing_since IS NULL OR @IncludeMissing = 1 OR li.trashed_at IS NOT NULL)";

    /// <summary>The "belongs in the timeline" test, shared by the timeline, its index and the added-by counts.</summary>
    private const string TimelineEligiblePredicate = """
        (@TimelineEligibleOnly = 0 OR EXISTS (
             SELECT 1
               FROM local_item_files tlif
               JOIN local_file_sources tlfs ON tlfs.file_id = tlif.file_id AND tlfs.library_id = li.library_id
               LEFT JOIN view_sources tvs ON tvs.id = tlfs.source_id
               LEFT JOIN view_source_policies tvsp ON tvsp.source_id = tvs.id
              WHERE tlif.item_id = li.id
                AND (vsa.item_id IS NOT NULL OR COALESCE(
                    tvsp.include_in_timeline,
                    CASE WHEN tvs.source_type = 'browser_upload' THEN 1 ELSE 0 END) = 1))
        )
        """;

    private static void AddKindAddedByAndSourceParameters(DynamicParameters parameters, LocalAssetTimelineQuery query)
    {
        var excluded = query.ExcludedContentKinds?
            .Where(kind => !string.IsNullOrWhiteSpace(kind))
            .Select(kind => kind.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToArray() ?? [];
        var addedBy = query.AddedByProfileIds?
            .Where(id => id != Guid.Empty)
            .Distinct()
            .Select(GuidSql.ToBlob)
            .ToArray() ?? [];
        parameters.Add("IncludeMissing", query.IncludeMissing ? 1 : 0);
        parameters.Add("HasExcludedKinds", excluded.Length == 0 ? 0 : 1);
        parameters.Add("ExcludedKinds", excluded.Length == 0 ? new[] { ViewContentKinds.Photos } : excluded);
        parameters.Add("HasAddedBy", query.AddedByProfileIds is null ? 0 : 1);
        // An added_by filter that names only unknown ids matches nothing, rather than silently matching everything.
        parameters.Add("AddedByIds", addedBy.Length == 0 ? new[] { GuidSql.ToBlob(Guid.Empty) } : addedBy);
        var ratings = query.Ratings?.Where(value => value is [>= '0' and <= '5'])
            .Select(value => value[0] - '0').Distinct().ToArray() ?? [];
        parameters.Add("HasRatings", query.Ratings is { Count: > 0 } ? 1 : 0);
        parameters.Add("Ratings", ratings.Length == 0 ? new[] { -1 } : ratings);
        var ranges = query.DynamicRanges?.Select(value => value.Trim().ToLowerInvariant())
            .Where(value => value is "hdr" or "sdr" or "unknown").Distinct().ToArray() ?? [];
        parameters.Add("CollapseStacks", query.CollapseStacks && query.Vault is null ? 1 : 0);
        parameters.Add("HasRanges", query.DynamicRanges is { Count: > 0 } ? 1 : 0);
        parameters.Add("DynamicRanges", ranges.Length == 0 ? new[] { "" } : ranges);
        var sources = query.SourceIds?
            .Where(id => id != Guid.Empty)
            .Distinct()
            .Select(GuidSql.ToBlob)
            .ToArray() ?? [];
        parameters.Add("HasSources", query.SourceIds is { Count: > 0 } ? 1 : 0);
        // Like added_by, a folder filter that names only unknown ids matches nothing; a null or empty list filters nothing.
        parameters.Add("SourceIds", sources.Length == 0 ? new[] { GuidSql.ToBlob(Guid.Empty) } : sources);
    }

    public string? GetContentKind(Guid itemId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return connection.ExecuteScalar<string?>(new CommandDefinition(
            "SELECT content_kind FROM local_items WHERE id = @itemId;",
            new { itemId }, cancellationToken: ct));
    }

    public IReadOnlyList<LocalAssetAddedByCount> QueryAddedBy(LocalAssetTimelineQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if ((query.AuthorizedLibraryIds is null || query.AuthorizedLibraryIds.Count == 0)
            && !query.IncludeSharedLibraryAssets)
        {
            throw new ArgumentException("At least one resolver-authorized library is required.", nameof(query));
        }
        if (query.AuthorizedLibraryIds?.Any(id => id == Guid.Empty) == true)
        {
            throw new ArgumentException("Authorized library IDs cannot be empty.", nameof(query));
        }

        ct.ThrowIfCancellationRequested();
        var libraryIds = query.AuthorizedLibraryIds?.Distinct().ToArray() ?? [];
        var mediaKinds = query.MediaKinds?
            .Where(kind => !string.IsNullOrWhiteSpace(kind))
            .Select(NormalizeMediaKind)
            .Distinct(StringComparer.Ordinal)
            .ToArray() ?? [];
        var parameters = new DynamicParameters();
        var libraryPredicate = ViewCatalogueSql.LibraryPredicate("li", libraryIds, parameters);
        parameters.AddDynamicParams(new
        {
            query.IncludeHidden,
            query.HiddenOnly,
            Lifecycle = (int)query.Lifecycle,
            HasMediaKinds = mediaKinds.Length == 0 ? 0 : 1,
            MediaKinds = mediaKinds.Length == 0 ? [LocalAssetMediaKinds.Other] : mediaKinds,
            query.TimelineEligibleOnly,
        });
        AddKindAddedByAndSourceParameters(parameters, query);
        using var connection = database.CreateConnection();
        var rows = connection.Query<AddedByRow>(new CommandDefinition($$"""
            SELECT p.id AS ProfileId, p.display_name AS Name, COUNT(*) AS ItemCount
              FROM local_items li
              JOIN profiles p ON p.id = li.added_by_profile_id
              LEFT JOIN local_item_metadata lm ON lm.item_id = li.id
              LEFT JOIN view_shared_assets vsa ON vsa.item_id = li.id
             WHERE ({{libraryPredicate}})
               AND ((@HiddenOnly = 1 AND li.hidden = 1)
                    OR (@HiddenOnly = 0 AND (@IncludeHidden = 1 OR li.hidden = 0)))
               AND (@Lifecycle = 3
                    OR (@Lifecycle = 0 AND li.archived_at IS NULL AND li.trashed_at IS NULL)
                    OR (@Lifecycle = 1 AND li.archived_at IS NOT NULL AND li.trashed_at IS NULL)
                    OR (@Lifecycle = 2 AND li.trashed_at IS NOT NULL))
               AND (@HasMediaKinds = 0 OR li.media_kind IN @MediaKinds)
               AND (@HasExcludedKinds = 0 OR li.content_kind IS NULL OR li.content_kind NOT IN @ExcludedKinds)
               AND (@HasRatings = 0 OR (li.media_kind IN ('image', 'video') AND li.rating IN @Ratings))
               AND (@HasRanges = 0 OR (li.media_kind = 'image' AND COALESCE(lm.dynamic_range, 'unknown') IN @DynamicRanges))
               AND (@HasSources = 0 OR EXISTS (SELECT 1 FROM local_item_files sflif
                    JOIN local_file_sources sflfs ON sflfs.file_id = sflif.file_id AND sflfs.library_id = li.library_id
                   WHERE sflif.item_id = li.id AND sflfs.source_id IN @SourceIds))
               AND {{TimelineEligiblePredicate}}
               AND {{MissingVisibilityPredicate}}
             GROUP BY p.id, p.display_name
             ORDER BY COUNT(*) DESC, p.display_name COLLATE NOCASE, p.id;
            """, parameters, cancellationToken: ct)).ToList();
        return rows.Select(row => new LocalAssetAddedByCount(row.ProfileId, row.Name, checked((int)row.ItemCount))).ToList();
    }

    private sealed class AddedByRow
    {
        public Guid ProfileId { get; init; }
        public string Name { get; init; } = string.Empty;
        public long ItemCount { get; init; }
    }

    public LocalAssetPresence? FindPrimaryContent(
        string scopeKind, Guid libraryId, Guid? personalSpaceId, string contentHash, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var hash = NormalizeHash(contentHash);
        using var connection = database.CreateConnection();
        var row = connection.QueryFirstOrDefault<PresenceRow>(new CommandDefinition("""
            SELECT li.id AS ItemId, li.trashed_at AS TrashedAt
              FROM local_items li
              JOIN local_item_files lif ON lif.item_id = li.id AND lif.role = 'primary'
              JOIN local_files lf ON lf.id = lif.file_id
             WHERE li.scope_kind = @scopeKind AND li.library_id = @libraryId
               AND ((@scopeKind = 'shared' AND li.personal_space_id IS NULL) OR li.personal_space_id = @personalSpaceId)
               AND lf.content_hash = @hash COLLATE NOCASE
             ORDER BY CASE WHEN li.trashed_at IS NULL THEN 0 ELSE 1 END
             LIMIT 1;
            """, new { scopeKind, libraryId, personalSpaceId, hash }, cancellationToken: ct));
        return row is null ? null : new LocalAssetPresence(row.ItemId, row.TrashedAt is not null);
    }

    private sealed class PresenceRow
    {
        public Guid ItemId { get; init; }
        public string? TrashedAt { get; init; }
    }

    public bool IsDocument(Guid itemId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return connection.ExecuteScalar<long>(new CommandDefinition(
            "SELECT COUNT(1) FROM local_items WHERE id = @itemId AND media_kind = 'document';",
            new { itemId }, cancellationToken: ct)) != 0;
    }

    public IReadOnlyDictionary<Guid, string> GetMediaKinds(IReadOnlyCollection<Guid> itemIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        var kinds = new Dictionary<Guid, string>();
        using var connection = database.CreateConnection();
        foreach (var chunk in itemIds.Where(id => id != Guid.Empty).Distinct().Chunk(500))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var row in connection.Query<MediaKindRow>(new CommandDefinition(
                         "SELECT id AS Id, media_kind AS MediaKind FROM local_items WHERE id IN @ids;",
                         new { ids = chunk.Select(GuidSql.ToBlob).ToArray() }, cancellationToken: ct)))
            {
                kinds[row.Id] = row.MediaKind;
            }
        }

        return kinds;
    }

    public IReadOnlyDictionary<Guid, string> GetContentKinds(IReadOnlyCollection<Guid> itemIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        var kinds = new Dictionary<Guid, string>();
        using var connection = database.CreateConnection();
        foreach (var chunk in itemIds.Where(id => id != Guid.Empty).Distinct().Chunk(500))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var row in connection.Query<ContentKindRow>(new CommandDefinition(
                         "SELECT id AS Id, content_kind AS ContentKind FROM local_items WHERE id IN @ids AND content_kind IS NOT NULL;",
                         new { ids = chunk.Select(GuidSql.ToBlob).ToArray() }, cancellationToken: ct)))
            {
                kinds[row.Id] = row.ContentKind;
            }
        }

        return kinds;
    }

    private sealed class ContentKindRow
    {
        public Guid Id { get; init; }
        public string ContentKind { get; init; } = string.Empty;
    }

    private sealed class MediaKindRow
    {
        public Guid Id { get; init; }
        public string MediaKind { get; init; } = string.Empty;
    }

    public IReadOnlySet<Guid> GetReadOnlyItemIds(IReadOnlyCollection<Guid> itemIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        using var connection = database.CreateConnection();
        return ReadOnlyItemIds(connection, itemIds.Where(id => id != Guid.Empty).Distinct().ToList(), ct);
    }

    /// <summary>
    /// An item is read-only when any of its files has a source in a linked folder of the item's own library. Linked folders
    /// belong to the person, so Tuvima never moves, renames or deletes what is in them. File records are shared across
    /// libraries by content, so another person's copy of the same bytes never counts.
    /// </summary>
    private static HashSet<Guid> ReadOnlyItemIds(
        SqliteConnection connection, IReadOnlyCollection<Guid> itemIds, CancellationToken ct = default)
    {
        var result = new HashSet<Guid>();
        foreach (var chunk in itemIds.Chunk(500))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var id in connection.Query<Guid>(new CommandDefinition("""
                SELECT DISTINCT lif.item_id
                  FROM local_item_files lif
                  JOIN local_items li ON li.id = lif.item_id
                  JOIN local_file_sources lfs ON lfs.file_id = lif.file_id AND lfs.library_id = li.library_id
                  JOIN view_sources vs ON vs.id = lfs.source_id
                 WHERE vs.storage_mode = 'linked' AND lif.item_id IN @ids;
                """, new { ids = chunk.Select(GuidSql.ToBlob).ToArray() }, cancellationToken: ct)))
            {
                result.Add(id);
            }
        }

        return result;
    }

    public (string Text, bool Cut)? GetDocumentText(Guid itemId, int maxCharacters, CancellationToken ct = default)
    {
        if (itemId == Guid.Empty)
        {
            throw new ArgumentException("Item ID is required.", nameof(itemId));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(maxCharacters, 1);
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var text = connection.QuerySingleOrDefault<string?>(new CommandDefinition(
            "SELECT substr(document_text, 1, @limit) FROM local_item_metadata WHERE item_id = @itemId;",
            new { itemId, limit = maxCharacters + 1 }, cancellationToken: ct));
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        return text.Length > maxCharacters ? (text[..maxCharacters], true) : (text, false);
    }

    public LocalAssetDto? Find(Guid itemId, CancellationToken ct = default) => FindCore(itemId, null, ct);

    public IReadOnlyList<LocalAssetDto> FindMany(IReadOnlyList<Guid> itemIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        if (itemIds.Count == 0)
        {
            return [];
        }

        // One read-only lookup for the whole page instead of one per item.
        var readOnly = GetReadOnlyItemIds(itemIds, ct);
        var items = new List<LocalAssetDto>(itemIds.Count);
        foreach (var id in itemIds)
        {
            if (FindCore(id, readOnly, ct) is { } item)
            {
                items.Add(item);
            }
        }

        return items;
    }

    private LocalAssetDto? FindCore(Guid itemId, IReadOnlySet<Guid>? knownReadOnly, CancellationToken ct)
    {
        if (itemId == Guid.Empty)
        {
            throw new ArgumentException("Item ID is required.", nameof(itemId));
        }

        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var row = connection.QuerySingleOrDefault<ItemRow>("""
            SELECT li.id AS Id, li.scope_kind AS ScopeKind, li.library_id AS LibraryId, li.media_kind AS MediaKind,
                   li.content_kind AS ContentKind, li.added_by_profile_id AS AddedByProfileId,
                   abp.display_name AS AddedByName,
                   li.personal_space_id AS PersonalSpaceId, li.owner_profile_id AS OwnerProfileId,
                   li.title AS Title, li.primary_file_name AS FileName,
                   li.primary_mime_type AS MimeType, li.captured_at AS CapturedAt,
                   li.embedded_captured_at AS EmbeddedCapturedAt,
                   li.captured_at_user_override AS CapturedAtUserOverride,
                   li.created_at AS CreatedAt, lm.width AS Width, lm.height AS Height,
                   lm.duration_seconds AS DurationSeconds, lm.page_count AS PageCount,
                   lm.device_make AS DeviceMake, lm.device_model AS DeviceModel,
                   lm.latitude AS Latitude, lm.longitude AS Longitude,
                   lm.location_name AS LocationName,
                   lm.location_city AS LocationCity, lm.location_region AS LocationRegion,
                   lm.location_country AS LocationCountry, lm.location_country_code AS LocationCountryCode,
                   lm.location_source AS LocationSource, lm.location_user_override AS LocationUserOverride,
                   lm.embedded_latitude AS EmbeddedLatitude, lm.embedded_longitude AS EmbeddedLongitude,
                   li.rating AS Rating, lm.description AS Description, lm.lens_model AS LensModel,
                   lm.exposure_time AS ExposureTime, lm.aperture AS Aperture, lm.iso AS Iso,
                   lm.focal_length_mm AS FocalLengthMm, lm.video_codec AS VideoCodec, lm.frame_rate AS FrameRate,
                   lm.dynamic_range AS DynamicRange, lm.range_encoding AS RangeEncoding,
                   lm.gain_map_type AS GainMapType, lm.range_version AS RangeVersion,
                   lm.text_source AS TextSource,
                   dd.document_date AS DocumentDate,
                   dd.correspondent_id AS CorrespondentId, dc.name AS CorrespondentName, dc.colour AS CorrespondentColour,
                   dd.doc_type_id AS DocumentTypeId, dt.name AS DocumentTypeName,
                   dd.archive_number AS ArchiveNumber, dd.notes AS Notes, dd.filing_state AS FilingState, dd.suggestions_json AS SuggestionsJson,
                   CASE WHEN lm.metadata_json IS NOT NULL AND json_valid(lm.metadata_json) THEN COALESCE(json_extract(lm.metadata_json, '$.document_text_truncated'), 0) ELSE 0 END AS TextTruncated,
                   CASE WHEN lm.metadata_json IS NOT NULL AND json_valid(lm.metadata_json) THEN COALESCE(json_extract(lm.metadata_json, '$.document_encrypted'), 0) ELSE 0 END AS TextEncrypted,
                   CASE WHEN lm.document_text IS NOT NULL AND lm.document_text <> '' THEN 1 ELSE 0 END AS HasText,
                   li.favorite AS Favorite,
                   li.hidden AS Hidden,
                   li.archived_at AS ArchivedAt, li.trashed_at AS TrashedAt,
                   CASE WHEN li.missing_since IS NULL THEN 0 ELSE 1 END AS FileMissing, li.part_missing AS PartMissing,
                   COALESCE(li.captured_at, li.created_at) AS EffectiveAt,
                   (SELECT COUNT(DISTINCT lfs.id)
                      FROM local_item_files lif
                      JOIN local_file_sources lfs
                        ON lfs.file_id = lif.file_id AND lfs.library_id = li.library_id
                     WHERE lif.item_id = li.id) AS SourceCount,
                   1 AS TotalCount
              FROM local_items li
              LEFT JOIN local_item_metadata lm ON lm.item_id = li.id
              LEFT JOIN doc_item_details dd ON dd.item_id = li.id
              LEFT JOIN doc_correspondents dc ON dc.id = dd.correspondent_id
              LEFT JOIN doc_types dt ON dt.id = dd.doc_type_id
              LEFT JOIN profiles abp ON abp.id = li.added_by_profile_id
             WHERE li.id = @itemId;
            """, new { itemId });
        return row is null ? null : MapItem(connection, row, knownReadOnly);
    }

    public LocalAssetContentLocation? ResolveContent(
        Guid itemId,
        string role = LocalAssetFileRoles.Primary,
        CancellationToken ct = default)
    {
        if (itemId == Guid.Empty)
        {
            throw new ArgumentException("Item ID is required.", nameof(itemId));
        }

        role = NormalizeRole(role);
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var row = connection.QueryFirstOrDefault<ContentRow>("""
            SELECT li.id AS ItemId, lf.id AS FileId, li.library_id AS LibraryId,
                   li.owner_profile_id AS OwnerProfileId,
                   lfs.source_id AS SourceId, lfs.device_id AS DeviceId,
                   lfs.file_path AS FilePath, lf.mime_type AS MimeType,
                   lf.byte_size AS ByteSize, lf.content_hash AS ContentHash,
                   lif.role AS Role, lif.derivative_kind AS DerivativeKind
              FROM local_items li
              JOIN local_item_files lif ON lif.item_id = li.id
              JOIN local_files lf ON lf.id = lif.file_id
              JOIN local_file_sources lfs
                ON lfs.file_id = lf.id AND lfs.library_id = li.library_id
             WHERE li.id = @itemId AND lif.role = @role
             ORDER BY lfs.indexed_at DESC, lfs.id
             LIMIT 1;
            """, new { itemId, role });
        return row is null
            ? null
            : new LocalAssetContentLocation(
                row.ItemId,
                row.FileId,
                row.LibraryId,
                row.OwnerProfileId,
                row.SourceId,
                row.DeviceId,
                row.FilePath,
                row.MimeType,
                row.ByteSize,
                row.ContentHash,
                row.Role,
                row.DerivativeKind);
    }

    public Task<LocalAssetUpsertResult> UpsertAsync(
        LocalAssetRegistration registration,
        CancellationToken ct = default)
    {
        ValidateRegistration(registration);
        return database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            var now = DateTimeOffset.UtcNow;
            var normalizedKind = NormalizeMediaKind(registration.MediaKind);
            var scopeKind = NormalizeScopeKind(registration.ScopeKind);
            var isVault = string.Equals(registration.ScopeKind, LocalAssetScopeKinds.Vault, StringComparison.Ordinal);
            if (scopeKind == LocalAssetScopeKinds.Personal)
            {
                var spaceOwner = connection.QuerySingleOrDefault<(Guid OwnerProfileId, Guid LibraryId)>("""
                    SELECT owner_profile_id AS OwnerProfileId, library_id AS LibraryId
                      FROM view_personal_spaces WHERE id = @PersonalSpaceId;
                    """, registration, transaction);
                if (spaceOwner.OwnerProfileId == Guid.Empty)
                {
                    throw new InvalidOperationException($"Personal Space '{registration.PersonalSpaceId:D}' does not exist.");
                }

                if (spaceOwner.OwnerProfileId != registration.OwnerProfileId || spaceOwner.LibraryId != registration.LibraryId)
                {
                    throw new InvalidOperationException("Asset owner, Personal Space, and configured library must identify the same ownership boundary.");
                }
            }
            else if (isVault)
            {
                if (connection.ExecuteScalar<long>(
                        "SELECT COUNT(*) FROM vault_image_libraries WHERE library_id=@LibraryId;", registration, transaction) == 0)
                {
                    throw new InvalidOperationException("A Vault image must use a Vault image library.");
                }
            }
            else if (connection.ExecuteScalar<long>("""
                    SELECT COUNT(*) FROM view_shared_library
                     WHERE library_id=@LibraryId;
                    """, registration, transaction) == 0)
            {
                throw new InvalidOperationException("A Shared item must use a household's Shared library.");
            }

            var primary = registration.Files.SingleOrDefault(file =>
                string.Equals(file.Role, LocalAssetFileRoles.Primary, StringComparison.OrdinalIgnoreCase));

            var editedInPlace = false;
            var itemId = registration.ExistingItemId;
            if (itemId.HasValue)
            {
                var actualOwner = connection.QuerySingleOrDefault<(Guid LibraryId, Guid? PersonalSpaceId, Guid? OwnerProfileId, string ScopeKind)>(
                    """
                    SELECT library_id AS LibraryId, personal_space_id AS PersonalSpaceId,
                           owner_profile_id AS OwnerProfileId, scope_kind AS ScopeKind
                      FROM local_items WHERE id = @itemId;
                    """,
                    new { itemId }, transaction);
                if (actualOwner.LibraryId == Guid.Empty)
                {
                    throw new InvalidOperationException($"Local item '{itemId:D}' does not exist.");
                }
                if (actualOwner.LibraryId != registration.LibraryId
                    || actualOwner.PersonalSpaceId != registration.PersonalSpaceId
                    || actualOwner.OwnerProfileId != registration.OwnerProfileId
                    || actualOwner.ScopeKind != scopeKind)
                {
                    throw new InvalidOperationException("A local item cannot be attached across ownership boundaries.");
                }
            }
            else if (primary is not null)
            {
                var primaryHash = NormalizeHash(primary.ContentHash);
                itemId = connection.QuerySingleOrDefault<Guid?>("""
                    SELECT li.id
                      FROM local_items li
                      JOIN local_item_files lif ON lif.item_id = li.id AND lif.role = 'primary'
                      JOIN local_files lf ON lf.id = lif.file_id
                     WHERE li.scope_kind=@scopeKind AND li.library_id=@LibraryId
                       AND ((@scopeKind='shared' AND li.personal_space_id IS NULL)
                         OR li.personal_space_id=@PersonalSpaceId)
                       AND lf.content_hash = @primaryHash COLLATE NOCASE
                     LIMIT 1;
                    """, new { registration.PersonalSpaceId, registration.LibraryId, scopeKind, primaryHash }, transaction);

                if (!itemId.HasValue)
                {
                    // Same path, new bytes: an edited file updates its existing item in place
                    // (keeping tags, notes and favourite) instead of creating a duplicate.
                    itemId = connection.QuerySingleOrDefault<Guid?>("""
                        SELECT li.id
                          FROM local_file_sources lfs
                          JOIN local_item_files lif ON lif.file_id = lfs.file_id AND lif.role = 'primary'
                          JOIN local_items li ON li.id = lif.item_id
                         WHERE lfs.library_id = @LibraryId AND lfs.file_path = @FilePath COLLATE NOCASE
                           AND li.scope_kind=@scopeKind AND li.library_id=@LibraryId
                           AND ((@scopeKind='shared' AND li.personal_space_id IS NULL)
                             OR li.personal_space_id=@PersonalSpaceId)
                         LIMIT 1;
                        """, new { registration.PersonalSpaceId, registration.LibraryId, scopeKind, primary.FilePath }, transaction);
                    editedInPlace = itemId.HasValue;
                }
            }

            var itemAdded = !itemId.HasValue;
            itemId ??= Guid.NewGuid();
            if (itemAdded)
            {
                connection.Execute("""
                    INSERT INTO local_items
                        (id, scope_kind, personal_space_id, owner_profile_id, library_id, media_kind, content_kind,
                         added_by_profile_id, title, primary_file_name,
                         primary_mime_type, captured_at, embedded_captured_at, captured_at_user_override,
                         created_at, updated_at, favorite, hidden)
                    VALUES
                        (@itemId, @scopeKind, @PersonalSpaceId, @OwnerProfileId, @LibraryId, @MediaKind, @ContentKind,
                         @AddedByProfileId, @Title, @FileName,
                         @MimeType, @CapturedAt, @CapturedAt, 0, @now, @now, 0, 0);
                    """, new
                {
                    itemId,
                    scopeKind,
                    registration.PersonalSpaceId,
                    registration.OwnerProfileId,
                    registration.LibraryId,
                    MediaKind = normalizedKind,
                    // A row written without a kind takes the one that matches its file type (a data store rule).
                    registration.ContentKind,
                    registration.AddedByProfileId,
                    registration.Title,
                    FileName = primary!.FileName.Trim(),
                    MimeType = primary.MimeType.Trim().ToLowerInvariant(),
                    registration.CapturedAt,
                    now,
                }, transaction);
                if (normalizedKind == LocalAssetMediaKinds.Document)
                {
                    // A new document waits in the Inbox until someone files it. Documents with no row count as filed.
                    connection.Execute("""
                        INSERT OR IGNORE INTO doc_item_details (item_id, filing_state, updated_at)
                        VALUES (@itemId, 'inbox', @now);
                        """, new { itemId, now }, transaction);
                }
            }
            else
            {
                if (editedInPlace)
                {
                    // The bytes changed, so text read from the old bytes is stale until it is read again.
                    connection.Execute("""
                        UPDATE local_item_metadata
                           SET document_text = NULL, text_source = NULL, updated_at = @now
                         WHERE item_id = @itemId;
                        """, new { itemId, now }, transaction);
                    connection.Execute("""
                        UPDATE local_items
                           SET primary_file_name = @FileName, primary_mime_type = @MimeType
                         WHERE id = @itemId;
                        """, new
                    {
                        itemId,
                        FileName = primary!.FileName.Trim(),
                        MimeType = primary.MimeType.Trim().ToLowerInvariant(),
                    }, transaction);
                }

                connection.Execute("""
                    UPDATE local_items
                       SET added_by_profile_id = COALESCE(added_by_profile_id, @AddedByProfileId),
                           title = COALESCE(@Title, title),
                           embedded_captured_at = COALESCE(@CapturedAt, embedded_captured_at),
                           captured_at = CASE WHEN captured_at_user_override = 1
                               THEN captured_at ELSE COALESCE(@CapturedAt, captured_at) END,
                           updated_at = @now
                     WHERE id = @itemId;
                    """, new { itemId, registration.Title, registration.CapturedAt, registration.AddedByProfileId, now }, transaction);
            }

            connection.Execute("""
                INSERT INTO local_item_metadata
                    (item_id, width, height, duration_seconds, page_count, device_make,
                     device_model, latitude, longitude, location_name, embedded_latitude,
                     embedded_longitude, location_source, lens_model, exposure_time, aperture,
                     iso, focal_length_mm, video_codec, frame_rate, dynamic_range, range_encoding, gain_map_type, range_version, scan_version, scan_created_at,
                     document_text, text_source, metadata_json, updated_at)
                VALUES
                    (@itemId, @Width, @Height, @DurationSeconds, @PageCount, @DeviceMake,
                     @DeviceModel, @Latitude, @Longitude, @LocationName, @Latitude,
                     @Longitude, CASE WHEN @Latitude IS NOT NULL AND @Longitude IS NOT NULL THEN 'embedded' END,
                     @LensModel, @ExposureTime, @Aperture, @Iso, @FocalLengthMm, @VideoCodec,
                     @FrameRate, @DynamicRange, @RangeEncoding, @GainMapType, @RangeVersion, @ScanVersion, @ScanCreatedAt,
                     @DocumentText, CASE WHEN @DocumentText IS NOT NULL THEN 'embedded' END, @MetadataJson, @now)
                ON CONFLICT(item_id) DO UPDATE SET
                    width = COALESCE(excluded.width, local_item_metadata.width),
                    height = COALESCE(excluded.height, local_item_metadata.height),
                    duration_seconds = COALESCE(excluded.duration_seconds, local_item_metadata.duration_seconds),
                    page_count = COALESCE(excluded.page_count, local_item_metadata.page_count),
                    device_make = COALESCE(excluded.device_make, local_item_metadata.device_make),
                    device_model = COALESCE(excluded.device_model, local_item_metadata.device_model),
                    embedded_latitude = COALESCE(excluded.embedded_latitude, local_item_metadata.embedded_latitude),
                    embedded_longitude = COALESCE(excluded.embedded_longitude, local_item_metadata.embedded_longitude),
                    latitude = CASE WHEN local_item_metadata.location_user_override = 1
                        THEN local_item_metadata.latitude ELSE COALESCE(excluded.latitude, local_item_metadata.latitude) END,
                    longitude = CASE WHEN local_item_metadata.location_user_override = 1
                        THEN local_item_metadata.longitude ELSE COALESCE(excluded.longitude, local_item_metadata.longitude) END,
                    location_name = CASE WHEN local_item_metadata.location_user_override = 1
                        THEN local_item_metadata.location_name ELSE COALESCE(excluded.location_name, local_item_metadata.location_name) END,
                    location_source = CASE WHEN local_item_metadata.location_user_override = 1
                        THEN local_item_metadata.location_source ELSE COALESCE(excluded.location_source, local_item_metadata.location_source) END,
                    lens_model = COALESCE(excluded.lens_model, local_item_metadata.lens_model),
                    exposure_time = COALESCE(excluded.exposure_time, local_item_metadata.exposure_time),
                    aperture = COALESCE(excluded.aperture, local_item_metadata.aperture),
                    iso = COALESCE(excluded.iso, local_item_metadata.iso),
                    focal_length_mm = COALESCE(excluded.focal_length_mm, local_item_metadata.focal_length_mm),
                    video_codec = COALESCE(excluded.video_codec, local_item_metadata.video_codec),
                    frame_rate = COALESCE(excluded.frame_rate, local_item_metadata.frame_rate),
                    dynamic_range = excluded.dynamic_range,
                    range_encoding = excluded.range_encoding,
                    gain_map_type = excluded.gain_map_type,
                    range_version = excluded.range_version,
                    scan_version = excluded.scan_version,
                    scan_created_at = excluded.scan_created_at,
                    document_text = COALESCE(excluded.document_text, local_item_metadata.document_text),
                    text_source = COALESCE(excluded.text_source, local_item_metadata.text_source),
                    metadata_json = COALESCE(excluded.metadata_json, local_item_metadata.metadata_json),
                    updated_at = excluded.updated_at;
                """, new
            {
                itemId,
                registration.Width,
                registration.Height,
                registration.DurationSeconds,
                registration.PageCount,
                registration.DeviceMake,
                registration.DeviceModel,
                registration.Latitude,
                registration.Longitude,
                registration.LocationName,
                registration.LensModel,
                registration.ExposureTime,
                registration.Aperture,
                registration.Iso,
                registration.FocalLengthMm,
                registration.VideoCodec,
                registration.FrameRate,
                DynamicRange = registration.PhotoRange?.DynamicRange,
                RangeEncoding = registration.PhotoRange?.Encoding,
                GainMapType = registration.PhotoRange?.GainMapType,
                RangeVersion = registration.PhotoRange?.Version,
                registration.ScanVersion,
                registration.ScanCreatedAt,
                registration.DocumentText,
                registration.MetadataJson,
                now,
            }, transaction);

            if (editedInPlace)
            {
                // An item has one primary file, so drop the link to the previous bytes before linking the new ones.
                var newPrimaryHash = NormalizeHash(primary!.ContentHash);
                connection.Execute("""
                    DELETE FROM local_item_files
                     WHERE item_id = @itemId AND role = 'primary'
                       AND file_id NOT IN (SELECT id FROM local_files WHERE content_hash = @newPrimaryHash COLLATE NOCASE);
                    """, new { itemId, newPrimaryHash }, transaction);
            }

            var filesAdded = 0;
            var sourcesAdded = 0;
            var position = 0;
            foreach (var file in registration.Files)
            {
                token.ThrowIfCancellationRequested();
                ValidateSourceIdentity(connection, transaction, registration, scopeKind, isVault, file);
                var hash = NormalizeHash(file.ContentHash);
                var role = NormalizeRole(file.Role);
                var fileId = connection.QuerySingleOrDefault<Guid?>(
                    "SELECT id FROM local_files WHERE content_hash = @hash COLLATE NOCASE;",
                    new { hash }, transaction);
                if (!fileId.HasValue)
                {
                    fileId = Guid.NewGuid();
                    filesAdded += connection.Execute("""
                        INSERT INTO local_files
                            (id, content_hash, byte_size, mime_type, extension, created_at)
                        VALUES (@fileId, @hash, @ByteSize, @MimeType, @Extension, @now);
                        """, new
                    {
                        fileId,
                        hash,
                        file.ByteSize,
                        MimeType = file.MimeType.Trim().ToLowerInvariant(),
                        Extension = Path.GetExtension(file.FileName).ToLowerInvariant(),
                        now,
                    }, transaction);
                }

                var sourceExists = connection.ExecuteScalar<long>("""
                    SELECT COUNT(*) FROM local_file_sources
                     WHERE library_id = @LibraryId AND file_path = @FilePath COLLATE NOCASE;
                    """, new { registration.LibraryId, file.FilePath }, transaction) != 0;
                connection.Execute("""
                    INSERT INTO local_file_sources
                        (id, file_id, library_id, source_id, device_id, file_path, modified_at, indexed_at)
                    VALUES (@observationId, @fileId, @LibraryId, @SourceId, @DeviceId, @FilePath, @ModifiedAt, @now)
                    ON CONFLICT(library_id, file_path COLLATE NOCASE) DO UPDATE SET
                        file_id = excluded.file_id,
                        source_id = excluded.source_id,
                        device_id = excluded.device_id,
                        modified_at = excluded.modified_at,
                        indexed_at = excluded.indexed_at,
                        missing_since = NULL;
                    """, new
                {
                    observationId = Guid.NewGuid(),
                    fileId,
                    registration.LibraryId,
                    file.SourceId,
                    file.DeviceId,
                    file.FilePath,
                    file.ModifiedAt,
                    now,
                }, transaction);
                if (!sourceExists)
                {
                    sourcesAdded++;
                }

                connection.Execute("""
                    INSERT INTO local_item_files
                        (item_id, file_id, role, derivative_kind, position, added_at)
                    VALUES (@itemId, @fileId, @role, @DerivativeKind, @position, @now)
                    ON CONFLICT(item_id, file_id, role) DO UPDATE SET
                        derivative_kind = excluded.derivative_kind,
                        position = excluded.position;
                    """, new
                {
                    itemId,
                    fileId,
                    role,
                    file.DerivativeKind,
                    position,
                    now,
                }, transaction);
                position++;
            }

            if (registration.Tags is not null)
            {
                ReplaceTags(connection, transaction, itemId.Value, registration.Tags, now);
            }
            RebuildSearchDocument(connection, transaction, itemId.Value);
            // A file that came back (or a new place for the same contents, such as a move) brings the item back with everything on it.
            ViewMissingFileRepository.Recompute(connection, transaction, itemId.Value);
            return new LocalAssetUpsertResult(itemId.Value, itemAdded, filesAdded, sourcesAdded);
        }, ct);
    }

    public Task<bool> SetDocumentTextAsync(
        Guid itemId,
        LocalAssetDocumentTextWrite write,
        CancellationToken ct = default)
    {
        if (itemId == Guid.Empty)
        {
            throw new ArgumentException("Item ID is required.", nameof(itemId));
        }

        ArgumentNullException.ThrowIfNull(write);
        if (write.TextSource is not (LocalAssetTextSources.Embedded or LocalAssetTextSources.Ocr or LocalAssetTextSources.Mixed or LocalAssetTextSources.None))
        {
            throw new ArgumentOutOfRangeException(nameof(write), "Unknown text source.");
        }

        // Written explicitly (including clearing to NULL); UpsertAsync keeps old text when the new value is empty.
        var text = string.IsNullOrEmpty(write.Text) ? null : write.Text;
        return database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            var changed = connection.Execute("""
                UPDATE local_item_metadata
                   SET document_text = @text,
                       text_source = @TextSource,
                       page_count = COALESCE(@PageCount, page_count),
                       metadata_json = CASE
                           WHEN @ocrConfidence IS NULL THEN json_remove(
                               json_set(
                                   CASE WHEN metadata_json IS NOT NULL AND json_valid(metadata_json) THEN metadata_json ELSE '{}' END,
                                   '$.document_text_truncated', json(@truncated),
                                   '$.document_encrypted', json(@encrypted)),
                               '$.ocr_average_confidence', '$.ocr_pages')
                           ELSE json_set(
                               CASE WHEN metadata_json IS NOT NULL AND json_valid(metadata_json) THEN metadata_json ELSE '{}' END,
                               '$.document_text_truncated', json(@truncated),
                               '$.document_encrypted', json(@encrypted),
                               '$.ocr_average_confidence', @ocrConfidence,
                               '$.ocr_pages', @ocrPages)
                       END,
                       updated_at = @now
                 WHERE item_id = @itemId;
                """, new
            {
                itemId,
                text,
                write.TextSource,
                write.PageCount,
                truncated = write.Truncated ? "true" : "false",
                encrypted = write.Encrypted ? "true" : "false",
                ocrConfidence = write.OcrAverageConfidence,
                ocrPages = write.OcrPages,
                now = DateTimeOffset.UtcNow,
            }, transaction) > 0;
            if (changed)
            {
                RebuildSearchDocument(connection, transaction, itemId);
            }

            return changed;
        }, ct);
    }

    public Task<IReadOnlyList<LocalAssetOcrCandidate>> GetOcrCandidatesAsync(
        Guid? afterItemId,
        int limit,
        IReadOnlyCollection<string> imageExtensions,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var extensions = imageExtensions.Select(extension => extension.TrimStart('.').ToLowerInvariant()).Append("pdf").Distinct().ToArray();
        var parameters = new DynamicParameters();
        parameters.Add("after", afterItemId);
        parameters.Add("limit", Math.Clamp(limit, 1, 1000));
        var matches = new List<string>();
        for (var i = 0; i < extensions.Length; i++)
        {
            parameters.Add($"ext{i}", "%." + extensions[i]);
            matches.Add($"lower(li.primary_file_name) LIKE @ext{i}");
        }

        using var connection = database.CreateConnection();
        var rows = connection.Query<(Guid ItemId, string ContentHash, string FilePath)>($"""
            SELECT li.id AS ItemId, lf.content_hash AS ContentHash, MIN(lfs.file_path) AS FilePath
              FROM local_items li
              LEFT JOIN local_item_metadata m ON m.item_id = li.id
              JOIN local_item_files lif ON lif.item_id = li.id AND lif.role = 'primary'
              JOIN local_files lf ON lf.id = lif.file_id
              JOIN local_file_sources lfs ON lfs.file_id = lf.id AND lfs.library_id = li.library_id
             WHERE li.media_kind IN ('document', 'image')
               AND li.trashed_at IS NULL
               AND li.missing_since IS NULL
               AND NOT EXISTS (SELECT 1 FROM vault_image_items vx WHERE vx.item_id = li.id)
               AND (@after IS NULL OR li.id > @after)
               AND (m.text_source IS NULL OR m.text_source = 'none')
               AND CASE WHEN m.metadata_json IS NOT NULL AND json_valid(m.metadata_json)
                        THEN COALESCE(json_extract(m.metadata_json, '$.document_encrypted'), 0) ELSE 0 END = 0
               AND ({string.Join(" OR ", matches)})
             GROUP BY li.id
             ORDER BY li.id
             LIMIT @limit;
            """, parameters).ToList();
        return Task.FromResult<IReadOnlyList<LocalAssetOcrCandidate>>(
            rows.Select(row => new LocalAssetOcrCandidate(row.ItemId, row.ContentHash, row.FilePath)).ToList());
    }

    public Task<IReadOnlyList<LocalAssetOcrCandidate>> GetPhotoWordsCandidatesAsync(
        IReadOnlyCollection<Guid> libraryIds,
        Guid? afterItemId,
        int limit,
        IReadOnlyCollection<string> imageExtensions,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var extensions = imageExtensions.Select(extension => extension.TrimStart('.').ToLowerInvariant()).Distinct().ToArray();
        var parameters = new DynamicParameters();
        parameters.Add("after", afterItemId);
        parameters.Add("limit", Math.Clamp(limit, 1, 1000));
        var matches = new List<string>();
        for (var i = 0; i < extensions.Length; i++)
        {
            parameters.Add($"ext{i}", "%." + extensions[i]);
            matches.Add($"lower(li.primary_file_name) LIKE @ext{i}");
        }

        if (libraryIds.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<LocalAssetOcrCandidate>>([]);
        }

        parameters.Add("libraryIds", libraryIds.Select(GuidSql.ToBlob).ToArray());
        using var connection = database.CreateConnection();
        var rows = connection.Query<(Guid ItemId, string ContentHash, string FilePath)>($"""
            SELECT li.id AS ItemId, lf.content_hash AS ContentHash, MIN(lfs.file_path) AS FilePath
              FROM local_items li
              LEFT JOIN local_item_metadata m ON m.item_id = li.id
              JOIN local_item_files lif ON lif.item_id = li.id AND lif.role = 'primary'
              JOIN local_files lf ON lf.id = lif.file_id
              JOIN local_file_sources lfs ON lfs.file_id = lf.id AND lfs.library_id = li.library_id
             WHERE li.media_kind = 'image'
               AND li.library_id IN @libraryIds
               AND li.trashed_at IS NULL
               AND li.missing_since IS NULL
               AND NOT EXISTS (SELECT 1 FROM vault_image_items vx WHERE vx.item_id = li.id)
               AND (@after IS NULL OR li.id > @after)
               AND (m.text_source IS NULL OR m.text_source = 'none')
               AND CASE WHEN m.metadata_json IS NOT NULL AND json_valid(m.metadata_json)
                        THEN COALESCE(json_extract(m.metadata_json, '$.document_encrypted'), 0) ELSE 0 END = 0
               AND ({string.Join(" OR ", matches)})
             GROUP BY li.id
             ORDER BY li.id
             LIMIT @limit;
            """, parameters).ToList();
        return Task.FromResult<IReadOnlyList<LocalAssetOcrCandidate>>(
            rows.Select(row => new LocalAssetOcrCandidate(row.ItemId, row.ContentHash, row.FilePath)).ToList());
    }

    public Task<bool> SetFlagsAsync(
        Guid itemId,
        bool? favorite,
        bool? hidden,
        CancellationToken ct = default)
    {
        if (itemId == Guid.Empty)
        {
            throw new ArgumentException("Item ID is required.", nameof(itemId));
        }

        if (!favorite.HasValue && !hidden.HasValue)
        {
            throw new ArgumentException("At least one flag value is required.");
        }
        return database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            return connection.Execute("""
                UPDATE local_items
                   SET favorite = COALESCE(@Favorite, favorite),
                       hidden = COALESCE(@Hidden, hidden),
                       updated_at = @now
                 WHERE id = @itemId;
                """, new
            {
                itemId,
                Favorite = favorite.HasValue ? (favorite.Value ? 1 : 0) : (int?)null,
                Hidden = hidden.HasValue ? (hidden.Value ? 1 : 0) : (int?)null,
                now = DateTimeOffset.UtcNow,
            }, transaction) > 0;
        }, ct);
    }

    public Task<bool> SetLifecycleStateAsync(
        Guid itemId,
        LocalAssetLifecycleState state,
        CancellationToken ct = default)
    {
        if (itemId == Guid.Empty)
        {
            throw new ArgumentException("Item ID is required.", nameof(itemId));
        }

        if (!Enum.IsDefined(state))
        {
            throw new ArgumentOutOfRangeException(nameof(state));
        }

        return database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            var now = DateTimeOffset.UtcNow;
            return connection.Execute("""
                UPDATE local_items SET
                    archived_at = CASE WHEN @state = 1 THEN @now ELSE NULL END,
                    trashed_at = CASE WHEN @state = 2 THEN @now ELSE NULL END,
                    updated_at = @now
                 WHERE id = @itemId;
                """, new { itemId, state = (int)state, now }, transaction) != 0;
        }, ct);
    }

    public Task ReplaceTagsAsync(
        Guid itemId,
        IReadOnlyCollection<string> tags,
        CancellationToken ct = default)
    {
        if (itemId == Guid.Empty)
        {
            throw new ArgumentException("Item ID is required.", nameof(itemId));
        }

        ArgumentNullException.ThrowIfNull(tags);
        return database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (connection.ExecuteScalar<long>(
                    "SELECT COUNT(*) FROM local_items WHERE id = @itemId;",
                    new { itemId }, transaction) == 0)
            {
                throw new InvalidOperationException($"Local item '{itemId:D}' does not exist.");
            }
            ReplaceTags(connection, transaction, itemId, tags, DateTimeOffset.UtcNow);
            RebuildSearchDocument(connection, transaction, itemId);
        }, ct);
    }

    public Task ReplacePeopleAsync(Guid itemId, IReadOnlyCollection<string> people, CancellationToken ct = default)
    {
        if (itemId == Guid.Empty)
        {
            throw new ArgumentException("Item ID is required.", nameof(itemId));
        }
        ArgumentNullException.ThrowIfNull(people);
        return database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (connection.ExecuteScalar<long>("SELECT COUNT(*) FROM local_items WHERE id=@itemId;", new { itemId }, transaction) == 0)
            {
                throw new InvalidOperationException($"Local item '{itemId:D}' does not exist.");
            }
            connection.Execute("""
                DELETE FROM local_item_annotations
                 WHERE item_id=@itemId AND annotation_kind='person_name' AND source='user_assignment';
                """, new { itemId }, transaction);
            var now = DateTimeOffset.UtcNow;
            foreach (var person in people.Where(value => !string.IsNullOrWhiteSpace(value))
                         .Select(value => value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                connection.Execute("""
                    INSERT INTO local_item_annotations
                        (id, item_id, annotation_kind, annotation_value, source, created_at, reviewed_at)
                    VALUES (@id, @itemId, 'person_name', @person, 'user_assignment', @now, @now);
                    """, new { id = Guid.NewGuid(), itemId, person, now }, transaction);
            }
            RebuildSearchDocument(connection, transaction, itemId);
        }, ct);
    }

    public Task<bool> UpdateRatingAsync(Guid itemId, int rating, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(rating);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rating, 5);
        return database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            return connection.Execute("""
                UPDATE local_items SET rating = @rating, updated_at = @now
                 WHERE id = @itemId AND media_kind IN ('image', 'video');
                """, new { rating, now = DateTimeOffset.UtcNow, itemId }, transaction) == 1;
        }, ct);
    }

    public Task<bool> UpdateDescriptionAsync(Guid itemId, string? description, CancellationToken ct = default)
    {
        if (itemId == Guid.Empty)
        {
            throw new ArgumentException("Item ID is required.", nameof(itemId));
        }
        var normalized = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        if (normalized?.Length > 4000)
        {
            throw new ArgumentException("Description cannot exceed 4000 characters.", nameof(description));
        }
        return database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            var changed = connection.Execute("""
                UPDATE local_item_metadata
                   SET description = @normalized, updated_at = @now
                 WHERE item_id = @itemId;
                """, new { itemId, normalized, now = DateTimeOffset.UtcNow }, transaction) > 0;
            if (changed)
            {
                RebuildSearchDocument(connection, transaction, itemId);
            }
            return changed;
        }, ct);
    }

    public Task<bool> UpdateCapturedAtAsync(
        Guid itemId,
        DateTimeOffset? capturedAt,
        bool resetToEmbedded,
        CancellationToken ct = default)
    {
        if (itemId == Guid.Empty)
        {
            throw new ArgumentException("Item ID is required.", nameof(itemId));
        }
        if (!resetToEmbedded && capturedAt is null)
        {
            throw new ArgumentException("A captured date is required unless the embedded date is being restored.", nameof(capturedAt));
        }
        return database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            var changed = connection.Execute("""
                UPDATE local_items SET
                    captured_at = CASE WHEN @ResetToEmbedded = 1 THEN embedded_captured_at ELSE @CapturedAt END,
                    captured_at_user_override = CASE WHEN @ResetToEmbedded = 1 THEN 0 ELSE 1 END,
                    updated_at = @now
                 WHERE id = @ItemId;
                """, new
            {
                ItemId = itemId,
                CapturedAt = capturedAt,
                ResetToEmbedded = resetToEmbedded ? 1 : 0,
                now = DateTimeOffset.UtcNow,
            }, transaction) > 0;
            if (changed)
            {
                RebuildSearchDocument(connection, transaction, itemId);
            }
            return changed;
        }, ct);
    }

    public Task<bool> UpdateLocationAsync(Guid itemId, LocalAssetLocationUpdate update, CancellationToken ct = default)
    {
        if (itemId == Guid.Empty)
        {
            throw new ArgumentException("Item ID is required.", nameof(itemId));
        }
        ArgumentNullException.ThrowIfNull(update);
        if (!update.ResetToEmbedded && (update.Latitude.HasValue != update.Longitude.HasValue))
        {
            throw new ArgumentException("Latitude and longitude must be supplied together.", nameof(update));
        }
        if (update.Latitude is < -90 or > 90)
        {
            throw new ArgumentOutOfRangeException(nameof(update.Latitude));
        }
        if (update.Longitude is < -180 or > 180)
        {
            throw new ArgumentOutOfRangeException(nameof(update.Longitude));
        }
        return database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            var changed = connection.Execute("""
                UPDATE local_item_metadata SET
                    latitude = CASE WHEN @ResetToEmbedded = 1 THEN embedded_latitude ELSE @Latitude END,
                    longitude = CASE WHEN @ResetToEmbedded = 1 THEN embedded_longitude ELSE @Longitude END,
                    location_name = CASE WHEN @ResetToEmbedded = 1 THEN NULL ELSE @Name END,
                    location_city = CASE WHEN @ResetToEmbedded = 1 THEN NULL ELSE @City END,
                    location_region = CASE WHEN @ResetToEmbedded = 1 THEN NULL ELSE @Region END,
                    location_country = CASE WHEN @ResetToEmbedded = 1 THEN NULL ELSE @Country END,
                    location_country_code = CASE WHEN @ResetToEmbedded = 1 THEN NULL ELSE @CountryCode END,
                    location_source = CASE WHEN @ResetToEmbedded = 1
                        THEN CASE WHEN embedded_latitude IS NOT NULL AND embedded_longitude IS NOT NULL THEN 'embedded' END
                        ELSE 'user' END,
                    location_user_override = CASE WHEN @ResetToEmbedded = 1 THEN 0 ELSE 1 END,
                    updated_at = @now
                 WHERE item_id = @ItemId;
                """, new
            {
                ItemId = itemId,
                update.Latitude,
                update.Longitude,
                Name = Clean(update.Name),
                City = Clean(update.City),
                Region = Clean(update.Region),
                Country = Clean(update.Country),
                CountryCode = Clean(update.CountryCode)?.ToUpperInvariant(),
                ResetToEmbedded = update.ResetToEmbedded ? 1 : 0,
                now = DateTimeOffset.UtcNow,
            }, transaction) > 0;
            if (changed)
            {
                RebuildSearchDocument(connection, transaction, itemId);
            }
            return changed;
        }, ct);
    }

    public Task<Guid> AddAnnotationAsync(
        Guid itemId,
        LocalAssetAnnotation annotation,
        CancellationToken ct = default)
    {
        if (itemId == Guid.Empty)
        {
            throw new ArgumentException("Item ID is required.", nameof(itemId));
        }

        ValidateAnnotation(annotation);
        return database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (connection.ExecuteScalar<long>(
                    "SELECT COUNT(*) FROM local_items WHERE id = @itemId;",
                    new { itemId }, transaction) == 0)
            {
                throw new InvalidOperationException($"Local item '{itemId:D}' does not exist.");
            }
            var id = Guid.NewGuid();
            connection.Execute("""
                INSERT INTO local_item_annotations
                    (id, item_id, annotation_kind, annotation_value, confidence, source,
                     model_name, model_version, provenance_json, created_at, reviewed_at)
                VALUES
                    (@id, @itemId, @Kind, @Value, @Confidence, @Source,
                     @ModelName, @ModelVersion, @ProvenanceJson, @now, @ReviewedAt);
                """, new
            {
                id,
                itemId,
                Kind = annotation.Kind.Trim(),
                Value = annotation.Value.Trim(),
                Source = annotation.Source.Trim(),
                annotation.Confidence,
                annotation.ModelName,
                annotation.ModelVersion,
                annotation.ProvenanceJson,
                now = DateTimeOffset.UtcNow,
                annotation.ReviewedAt,
            }, transaction);
            return id;
        }, ct);
    }

    private static List<LocalAssetDto> AttachSnippets(
        SqliteConnection connection,
        List<LocalAssetDto> items,
        string? searchExpression)
    {
        if (searchExpression is null || items.Count == 0)
        {
            return items;
        }

        // The highlighted words are marked with control characters so the Dashboard can draw them without
        // ever treating document text as markup.
        var parameters = new DynamicParameters();
        parameters.Add("SearchExpression", searchExpression);
        var idPredicate = string.Join(" OR ", items.Select((item, index) =>
        {
            parameters.Add($"ItemId{index}", GuidSql.ToBlob(item.Id), System.Data.DbType.Binary);
            return $"lsk.item_id = @ItemId{index}";
        }));
        var snippets = connection.Query<SnippetRow>($$"""
            SELECT lsk.item_id AS ItemId,
                   snippet(local_item_search, 7, char(1), char(2), char(8230), 18) AS Snippet
              FROM local_item_search lis
              JOIN local_item_search_keys lsk ON lsk.rowid = lis.rowid
             WHERE local_item_search MATCH @SearchExpression AND ({{idPredicate}});
            """, parameters).Where(row => !string.IsNullOrWhiteSpace(row.Snippet) && row.Snippet.Contains('\u0001'))
            .ToDictionary(row => row.ItemId, row => row.Snippet!);
        return items.Select(item => snippets.TryGetValue(item.Id, out var snippet)
            ? item with { Snippet = snippet.Length > 400 ? snippet[..400] : snippet }
            : item).ToList();
    }

    private sealed class SnippetRow
    {
        public Guid ItemId { get; init; }
        public string? Snippet { get; init; }
    }

    private static LocalAssetDto MapItem(SqliteConnection connection, ItemRow row, IReadOnlySet<Guid>? knownReadOnly = null)
    {
        var files = connection.Query<FileRow>("""
            SELECT lf.id AS Id, lif.role AS Role, lif.derivative_kind AS DerivativeKind,
                   lf.mime_type AS MimeType, lf.byte_size AS ByteSize,
                   COUNT(lfs.id) AS SourceCount, MIN(lfs.file_path) AS FileName
              FROM local_item_files lif
              JOIN local_files lf ON lf.id = lif.file_id
              LEFT JOIN local_file_sources lfs
                ON lfs.file_id = lf.id AND lfs.library_id = @libraryId
             WHERE lif.item_id = @itemId
             GROUP BY lf.id, lif.role
             ORDER BY lif.position, lif.role;
            """, new { itemId = row.Id, libraryId = row.LibraryId })
            .Select(file => new LocalAssetFileDto(
                file.Id,
                file.Role,
                file.DerivativeKind,
                file.MimeType,
                file.ByteSize,
                checked((int)file.SourceCount),
                string.IsNullOrWhiteSpace(file.FileName) ? null : Path.GetFileName(file.FileName)))
            .ToList();
        var tags = connection.Query<ItemTagRow>("""
            SELECT tl.item_id AS ItemId, tl.tag_id AS TagId, tg.name AS Tag, tg.colour AS Colour
              FROM local_item_tag_links tl
              JOIN tags tg ON tg.id = tl.tag_id
             WHERE tl.item_id = @itemId
             ORDER BY tg.name COLLATE NOCASE;
            """, new { itemId = row.Id })
            .Select(tag => new ViewCatalogueRefDto(tag.TagId, tag.Tag, tag.Colour)).ToList();
        var fieldValues = row.MediaKind == LocalAssetMediaKinds.Document
            ? connection.Query<FieldValueRow>("""
                SELECT fv.field_id AS FieldId, fd.name AS Name, fd.kind AS Kind, fv.text_value AS TextValue,
                       fv.number_value AS NumberValue, fv.date_value AS DateValue, fv.bool_value AS BoolValue
                  FROM doc_field_values fv
                  JOIN doc_field_definitions fd ON fd.id = fv.field_id
                 WHERE fv.item_id = @itemId
                 ORDER BY fd.name COLLATE NOCASE;
                """, new { itemId = row.Id })
                .Select(value => new ViewDocumentFieldValueDto(
                    value.FieldId, value.Name, value.Kind, value.TextValue, value.NumberValue,
                    DateOnly.TryParse(value.DateValue, System.Globalization.CultureInfo.InvariantCulture, out var date) ? date : null,
                    value.BoolValue is { } flag ? flag != 0 : null)).ToList()
            : null;
        var people = connection.Query<string>("""
            SELECT DISTINCT TRIM(annotation_value)
              FROM local_item_annotations
             WHERE item_id=@itemId AND TRIM(annotation_value) <> ''
               AND (annotation_kind IN ('person_name','named_person','face_name')
                    OR (annotation_kind IN ('person_identity','face_identity') AND reviewed_at IS NOT NULL))
             ORDER BY annotation_value COLLATE NOCASE;
            """, new { itemId = row.Id }).ToList();
        return MapItem(row, files, tags, people, fieldValues,
            knownReadOnly?.Contains(row.Id) ?? ReadOnlyItemIds(connection, [row.Id]).Count != 0);
    }

    private static List<LocalAssetDto> MapItems(SqliteConnection connection, IReadOnlyList<ItemRow> rows)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var parameters = new DynamicParameters();
        var itemPredicate = string.Join(" OR ", rows.Select((row, index) =>
        {
            parameters.Add($"ItemId{index}", GuidSql.ToBlob(row.Id), System.Data.DbType.Binary);
            return $"lif.item_id = @ItemId{index}";
        }));
        var files = connection.Query<ItemFileRow>($$"""
            SELECT lif.item_id AS ItemId, lf.id AS Id, lif.role AS Role,
                   lif.derivative_kind AS DerivativeKind, lf.mime_type AS MimeType,
                   lf.byte_size AS ByteSize, COUNT(lfs.id) AS SourceCount,
                   MIN(lfs.file_path) AS FileName
              FROM local_item_files lif
              JOIN local_items li ON li.id = lif.item_id
              JOIN local_files lf ON lf.id = lif.file_id
              LEFT JOIN local_file_sources lfs
                ON lfs.file_id = lf.id AND lfs.library_id = li.library_id
             WHERE ({{itemPredicate}})
             GROUP BY lif.item_id, lf.id, lif.role
             ORDER BY lif.item_id, lif.position, lif.role;
            """, parameters).ToLookup(file => file.ItemId);
        var tagPredicate = itemPredicate.Replace("lif.item_id", "lit.item_id", StringComparison.Ordinal);
        var tags = connection.Query<ItemTagRow>($$"""
            SELECT lit.item_id AS ItemId, lit.tag_id AS TagId, tg.name AS Tag, tg.colour AS Colour
              FROM local_item_tag_links lit
              JOIN tags tg ON tg.id = lit.tag_id
             WHERE ({{tagPredicate}})
             ORDER BY lit.item_id, tg.name COLLATE NOCASE;
            """, parameters).ToLookup(tag => tag.ItemId);
        var personPredicate = itemPredicate.Replace("lif.item_id", "lia.item_id", StringComparison.Ordinal);
        var people = connection.Query<ItemPersonRow>($$"""
            SELECT lia.item_id AS ItemId, TRIM(lia.annotation_value) AS Person
              FROM local_item_annotations lia
             WHERE ({{personPredicate}}) AND TRIM(lia.annotation_value) <> ''
               AND (lia.annotation_kind IN ('person_name','named_person','face_name')
                    OR (lia.annotation_kind IN ('person_identity','face_identity') AND lia.reviewed_at IS NOT NULL))
             GROUP BY lia.item_id, LOWER(TRIM(lia.annotation_value))
             ORDER BY lia.item_id, lia.annotation_value COLLATE NOCASE;
            """, parameters).ToLookup(person => person.ItemId);

        var readOnly = ReadOnlyItemIds(connection, rows.Select(row => row.Id).ToList());
        return rows.Select(row => MapItem(
            row,
            files[row.Id].Select(file => new LocalAssetFileDto(
                file.Id, file.Role, file.DerivativeKind, file.MimeType,
                file.ByteSize, checked((int)file.SourceCount),
                string.IsNullOrWhiteSpace(file.FileName) ? null : Path.GetFileName(file.FileName))).ToList(),
            tags[row.Id].Select(tag => new ViewCatalogueRefDto(tag.TagId, tag.Tag, tag.Colour)).ToList(),
            people[row.Id].Select(person => person.Person).ToList(),
            readOnly: readOnly.Contains(row.Id))).ToList();
    }

    private static LocalAssetDto MapItem(
        ItemRow row,
        IReadOnlyList<LocalAssetFileDto> files,
        IReadOnlyList<ViewCatalogueRefDto> tags,
        IReadOnlyList<string>? people = null,
        IReadOnlyList<ViewDocumentFieldValueDto>? fieldValues = null,
        bool readOnly = false) => new(
            row.Id,
            row.LibraryId,
            row.PersonalSpaceId,
            row.OwnerProfileId,
            row.MediaKind,
            row.Title,
            row.FileName,
            row.MimeType,
            row.CapturedAt,
            row.CreatedAt,
            row.Width,
            row.Height,
            row.DurationSeconds,
            row.PageCount,
            row.DeviceMake,
            row.DeviceModel,
            row.Latitude,
            row.Longitude,
            row.LocationName,
            row.Favorite != 0,
            row.Hidden != 0,
            row.ArchivedAt,
            row.TrashedAt,
            checked((int)row.SourceCount),
            files,
            tags.Select(tag => tag.Name).ToList(),
            $"/view/items/{row.Id:D}/thumbnail",
            $"/view/items/{row.Id:D}/content",
            row.ScopeKind,
            row.Description,
            row.LensModel,
            row.ExposureTime,
            row.Aperture,
            row.Iso,
            row.FocalLengthMm,
            row.VideoCodec,
            row.FrameRate,
            row.LocationCity,
            row.LocationRegion,
            row.LocationCountry,
            row.LocationCountryCode,
            row.LocationSource,
            row.LocationUserOverride != 0,
            row.EmbeddedLatitude,
            row.EmbeddedLongitude,
            row.EmbeddedCapturedAt,
            row.CapturedAtUserOverride != 0,
            people ?? [],
            DocumentInfo: MapDocumentInfo(row, tags, fieldValues),
            // Shared Library items and items in a linked (read-only) folder never go to Trash; whether the caller
            // owns the item is decided by the Engine connection point that sends it.
            CanTrash: row.ScopeKind == LocalAssetScopeKinds.Personal && !readOnly,
            ContentKind: row.ContentKind,
            AddedByProfileId: row.AddedByName is null ? null : row.AddedByProfileId,
            AddedByName: row.AddedByName,
            StackId: row.StackSize > 1 ? row.StackId : null,
            StackSize: row.StackSize,
            FileMissing: row.FileMissing != 0,
            PartMissing: row.PartMissing != 0,
            Rating: row.Rating,
            PhotoRange: row.RangeVersion is int version
                ? new PhotoRangeFacts(row.DynamicRange, row.RangeEncoding, row.GainMapType, version) : null);

    private static LocalAssetDocumentInfoDto? MapDocumentInfo(
        ItemRow row,
        IReadOnlyList<ViewCatalogueRefDto> tags,
        IReadOnlyList<ViewDocumentFieldValueDto>? fieldValues) =>
        row.MediaKind == LocalAssetMediaKinds.Document || row.TextSource is not null || row.HasText != 0
            ? new LocalAssetDocumentInfoDto(
                row.TextSource, row.TextTruncated != 0, row.TextEncrypted != 0, row.HasText != 0,
                DateOnly.TryParse(row.DocumentDate, System.Globalization.CultureInfo.InvariantCulture, out var documentDate)
                    ? documentDate : null,
                row.CorrespondentId is { } correspondentId && row.CorrespondentName is not null
                    ? new ViewCatalogueRefDto(correspondentId, row.CorrespondentName, row.CorrespondentColour) : null,
                row.DocumentTypeId is { } typeId && row.DocumentTypeName is not null
                    ? new ViewCatalogueRefDto(typeId, row.DocumentTypeName) : null,
                row.ArchiveNumber,
                row.Notes,
                row.FilingState ?? ViewDocumentFilingStates.Filed,
                tags,
                fieldValues,
                row.FilingState == ViewDocumentFilingStates.Inbox ? DocumentFilingRepository.ReadSuggestions(row.SuggestionsJson) : null)
            : null;

    private static void ReplaceTags(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid itemId,
        IReadOnlyCollection<string> tags,
        DateTimeOffset now) =>
        // No viewer here (ingest, imports, tests): names that are new join the global list with no creator.
        ViewCatalogueSql.ReplaceTagLinks(
            connection, transaction, itemId,
            ViewCatalogueSql.ResolveTagIds(connection, transaction, tags, null, now), now);

    /// <summary>
    /// Rebuilds one item's search words from everything searchable about it: the file, device and place, the words
    /// read from the document, its notes, and its tags, people, correspondent, type, archive number and text field
    /// values. Call after anything that changes any of them.
    /// </summary>
    public static void RebuildSearchDocument(
        System.Data.IDbConnection connection,
        System.Data.IDbTransaction transaction,
        Guid itemId)
    {
        var row = connection.QuerySingle<SearchDocumentRow>("""
            SELECT li.title AS Title, li.primary_file_name AS FileName,
                   li.primary_mime_type AS MimeType, li.media_kind AS MediaKind,
                   li.captured_at AS CapturedAt,
                   trim(COALESCE(lm.device_make, '') || ' ' || COALESCE(lm.device_model, '')) AS Device,
                   trim(COALESCE(lm.location_name, '') || ' ' || COALESCE(lm.location_city, '') || ' '
                        || COALESCE(lm.location_region, '') || ' ' || COALESCE(lm.location_country, '') || ' '
                        || COALESCE(lm.location_country_code, '')) AS Location,
                   trim(COALESCE(lm.description, '') || ' ' || COALESCE(lm.document_text, '')) AS DocumentText,
                   trim(COALESCE((SELECT group_concat(tg.name, ' ') FROM local_item_tag_links tl
                      JOIN tags tg ON tg.id = tl.tag_id WHERE tl.item_id = li.id), '') || ' '
                      || COALESCE((SELECT group_concat(vt.name, ' ') FROM vault_image_tags vit
                      JOIN vault_tags vt ON vt.id = vit.tag_id WHERE vit.item_id = li.id), '')) AS Tags,
                   (SELECT trim(COALESCE(dc.name, '') || ' ' || COALESCE(dt.name, '') || ' ' || COALESCE(dd.archive_number, ''))
                      FROM doc_item_details dd
                      LEFT JOIN doc_correspondents dc ON dc.id = dd.correspondent_id
                      LEFT JOIN doc_types dt ON dt.id = dd.doc_type_id
                     WHERE dd.item_id = li.id) AS Filing,
                   (SELECT dd.notes FROM doc_item_details dd WHERE dd.item_id = li.id) AS Notes,
                   (SELECT group_concat(fv.text_value, ' ') FROM doc_field_values fv
                     WHERE fv.item_id = li.id AND fv.text_value IS NOT NULL AND TRIM(fv.text_value) <> '') AS FieldText,
                   (SELECT group_concat(annotation_value, ' ') FROM local_item_annotations
                     WHERE item_id=li.id AND TRIM(annotation_value) <> ''
                       AND (annotation_kind IN ('person_name','named_person','face_name')
                            OR (annotation_kind IN ('person_identity','face_identity') AND reviewed_at IS NOT NULL))) AS People
              FROM local_items li
              LEFT JOIN local_item_metadata lm ON lm.item_id = li.id
             WHERE li.id = @itemId;
            """, new { itemId }, transaction);
        connection.Execute("""
            INSERT INTO local_item_search_keys (item_id)
            VALUES (@itemId)
            ON CONFLICT(item_id) DO NOTHING;
            """, new { itemId }, transaction);
        var searchRowId = connection.QuerySingle<long>(
            "SELECT rowid FROM local_item_search_keys WHERE item_id = @itemId;",
            new { itemId }, transaction);
        connection.Execute(
            "DELETE FROM local_item_search WHERE rowid = @searchRowId;",
            new { searchRowId }, transaction);
        connection.Execute("""
            INSERT INTO local_item_search
                (rowid, title, file_name, mime_type, media_kind, captured_at,
                 device, location, document_text, tags)
            VALUES
                (@searchRowId, @Title, @FileName, @MimeType, @MediaKind, @CapturedAt,
                 @Device, @Location, @DocumentText, @Tags);
            """, new
        {
            searchRowId,
            row.Title,
            row.FileName,
            row.MimeType,
            row.MediaKind,
            row.CapturedAt,
            row.Device,
            row.Location,
            DocumentText = string.Join(' ', new[] { row.DocumentText, row.Notes }.Where(value => !string.IsNullOrWhiteSpace(value))),
            Tags = string.Join(' ', new[] { row.Tags, row.People, row.Filing, row.FieldText }.Where(value => !string.IsNullOrWhiteSpace(value))),
        }, transaction);
    }

    /// <summary>
    /// The SQL for a document listing's organising conditions, with their values added to <paramref name="parameters"/>.
    /// Always a complete predicate (<c>1 = 1</c> when there is no filter) so it can be dropped into the item query.
    /// </summary>
    /// <summary>The ORDER BY for a Documents sort, or null for the usual order. Unknown names are refused.</summary>
    private static string? DocumentSortSql(string? sort)
    {
        const string title = "lower(COALESCE(NULLIF(trim(li.title), ''), li.primary_file_name, ''))";
        return string.IsNullOrWhiteSpace(sort)
            ? null
            : sort.Trim().ToLowerInvariant() switch
            {
                ViewDocumentSorts.DocumentType => $"(dt.name IS NULL) ASC, lower(dt.name) ASC, {title} ASC, li.id ASC",
                ViewDocumentSorts.DocumentTypeDescending => $"(dt.name IS NULL) ASC, lower(dt.name) DESC, {title} ASC, li.id ASC",
                ViewDocumentSorts.OldestAdded => "li.created_at ASC, li.id ASC",
                ViewDocumentSorts.OldestDocument => "COALESCE(dd.document_date, substr(COALESCE(li.captured_at, li.created_at), 1, 10)) ASC, li.id ASC",
                ViewDocumentSorts.TitleDescending => $"{title} DESC, li.id DESC",
                ViewDocumentSorts.CorrespondentDescending => $"(dc.name IS NULL) ASC, lower(dc.name) DESC, {title} ASC, li.id ASC",
                ViewDocumentSorts.Added => "li.created_at DESC, li.id DESC",
                ViewDocumentSorts.DocumentDate => "COALESCE(dd.document_date, substr(COALESCE(li.captured_at, li.created_at), 1, 10)) DESC, li.id DESC",
                ViewDocumentSorts.Title => $"{title} ASC, li.id ASC",
                ViewDocumentSorts.Correspondent => $"(dc.name IS NULL) ASC, lower(dc.name) ASC, {title} ASC, li.id ASC",
                _ => throw new ArgumentException($"Documents can be sorted by: {string.Join(", ", ViewDocumentSorts.All)}.", nameof(sort)),
            };
    }

    private static string BuildDocumentFilter(LocalAssetDocumentFilter? filter, DynamicParameters parameters)
    {
        if (filter is null)
        {
            return "1 = 1";
        }

        _ = DocumentSortSql(filter.Sort);
        var clauses = new List<string>();
        // Repeated values form one set per field. Existing callers of tag without anyTag retain all-tag matching.
        string[] BindIds(string key, IEnumerable<Guid> values) => values.Distinct().Select((id, i) =>
        {
            parameters.Add($"{key}{i}", GuidSql.ToBlob(id), System.Data.DbType.Binary);
            return $"@{key}{i}";
        }).ToArray();

        var tags = BindIds("DocTag", filter.TagIds ?? []);
        if (tags.Length > 0 && filter.AnyTag)
        {
            clauses.Add($"EXISTS (SELECT 1 FROM local_item_tag_links dtl WHERE dtl.item_id = li.id AND dtl.tag_id IN ({string.Join(",", tags)}))");
        }
        else
        {
            foreach (var tag in tags)
            {
                clauses.Add($"EXISTS (SELECT 1 FROM local_item_tag_links dtl WHERE dtl.item_id = li.id AND dtl.tag_id = {tag})");
            }
        }

        var correspondents = BindIds("DocCorrespondent", filter.CorrespondentIds ?? (filter.CorrespondentId is { } c ? [c] : []));
        if (correspondents.Length > 0)
        {
            clauses.Add($"EXISTS (SELECT 1 FROM doc_item_details dcd WHERE dcd.item_id = li.id AND dcd.correspondent_id IN ({string.Join(",", correspondents)}))");
        }

        var types = BindIds("DocType", filter.DocumentTypeIds ?? (filter.DocumentTypeId is { } t ? [t] : []));
        if (types.Length > 0)
        {
            clauses.Add($"EXISTS (SELECT 1 FROM doc_item_details dtd WHERE dtd.item_id = li.id AND dtd.doc_type_id IN ({string.Join(",", types)}))");
        }

        if (!string.IsNullOrWhiteSpace(filter.FilingState))
        {
            var state = filter.FilingState.Trim().ToLowerInvariant();
            if (state is not (ViewDocumentFilingStates.Inbox or ViewDocumentFilingStates.Filed))
            {
                throw new ArgumentException("Filing state must be inbox or filed.", nameof(filter));
            }

            parameters.Add("DocFiling", state);
            clauses.Add("COALESCE((SELECT dfd.filing_state FROM doc_item_details dfd WHERE dfd.item_id = li.id), 'filed') = @DocFiling");
        }

        const string documentDay = "COALESCE((SELECT ddd.document_date FROM doc_item_details ddd WHERE ddd.item_id = li.id), substr(COALESCE(li.captured_at, li.created_at), 1, 10))";
        if (filter.DateFrom is { } from)
        {
            parameters.Add("DocFrom", from.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            clauses.Add($"{documentDay} >= @DocFrom");
        }

        if (filter.DateTo is { } to)
        {
            parameters.Add("DocTo", to.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            clauses.Add($"{documentDay} <= @DocTo");
        }

        var fieldIndex = 0;
        foreach (var field in filter.Fields ?? [])
        {
            parameters.Add($"DocField{fieldIndex}", GuidSql.ToBlob(field.FieldId), System.Data.DbType.Binary);
            parameters.Add($"DocFieldValue{fieldIndex}", field.Value.Trim());
            parameters.Add($"DocFieldLike{fieldIndex}", "%" + ViewCatalogueSql.EscapeLike(field.Value.Trim()) + "%");
            clauses.Add($"""
                EXISTS (SELECT 1 FROM doc_field_values dfv
                          JOIN doc_field_definitions dfn ON dfn.id = dfv.field_id
                         WHERE dfv.item_id = li.id AND dfv.field_id = @DocField{fieldIndex}
                           AND CASE dfn.kind
                                 WHEN 'text' THEN dfv.text_value LIKE @DocFieldLike{fieldIndex} ESCAPE '~'
                                 WHEN 'choice' THEN dfv.text_value = @DocFieldValue{fieldIndex} COLLATE NOCASE
                                 WHEN 'number' THEN dfv.number_value = CAST(@DocFieldValue{fieldIndex} AS REAL)
                                 WHEN 'money' THEN dfv.number_value = CAST(@DocFieldValue{fieldIndex} AS REAL)
                                 WHEN 'date' THEN dfv.date_value = @DocFieldValue{fieldIndex}
                                 WHEN 'bool' THEN dfv.bool_value = CASE lower(@DocFieldValue{fieldIndex}) WHEN 'true' THEN 1 WHEN '1' THEN 1 WHEN 'yes' THEN 1 ELSE 0 END
                                 ELSE 0
                               END)
                """);
            fieldIndex++;
        }

        return clauses.Count == 0 ? "1 = 1" : string.Join(" AND ", clauses);
    }

    private static void ValidateQuery(LocalAssetQuery query)
    {
        if (query.LibraryId == Guid.Empty)
        {
            throw new ArgumentException("Library ID is required.", nameof(query));
        }

        if (query.Offset < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(query), "Offset cannot be negative.");
        }

        if (query.Limit is < 1 or > 500)
        {
            throw new ArgumentOutOfRangeException(nameof(query), "Limit must be between 1 and 500.");
        }

        if (query.HiddenOnly && !query.IncludeHidden)
        {
            throw new ArgumentException("Hidden-only queries must include hidden items.", nameof(query));
        }
        if (!Enum.IsDefined(query.Lifecycle))
        {
            throw new ArgumentOutOfRangeException(nameof(query), "Unsupported lifecycle filter.");
        }
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static void ValidateRegistration(LocalAssetRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        if (registration.LibraryId == Guid.Empty)
        {
            throw new ArgumentException("Library ID is required.", nameof(registration));
        }

        var scopeKind = NormalizeScopeKind(registration.ScopeKind);
        if (scopeKind == LocalAssetScopeKinds.Personal
            && (registration.PersonalSpaceId is not { } spaceId || spaceId == Guid.Empty
                || registration.OwnerProfileId is not { } ownerId || ownerId == Guid.Empty))
        {
            throw new ArgumentException("Personal items require non-empty Personal Space and owner profile IDs.", nameof(registration));
        }

        if (scopeKind == LocalAssetScopeKinds.Shared
            && (registration.PersonalSpaceId is not null || registration.OwnerProfileId is not null))
        {
            throw new ArgumentException("Shared items cannot carry personal ownership IDs.", nameof(registration));
        }

        NormalizeMediaKind(registration.MediaKind);
        if (registration.ContentKind is not null && !ViewContentKinds.IsValid(registration.ContentKind))
        {
            throw new ArgumentException("The View kind must be photos, personal_videos or documents.", nameof(registration));
        }
        if (registration.Files is null || registration.Files.Count == 0)
        {
            throw new ArgumentException("At least one physical file is required.", nameof(registration));
        }
        var primaryCount = registration.Files.Count(file =>
            string.Equals(file.Role, LocalAssetFileRoles.Primary, StringComparison.OrdinalIgnoreCase));
        if (primaryCount > 1)
        {
            throw new ArgumentException("A logical item can have only one primary file.", nameof(registration));
        }
        if (!registration.ExistingItemId.HasValue && primaryCount != 1)
        {
            throw new ArgumentException("A new logical item requires exactly one primary file.", nameof(registration));
        }
        if (registration.ExistingItemId.HasValue && registration.ExistingItemId.Value == Guid.Empty)
        {
            throw new ArgumentException("Existing item ID cannot be empty.", nameof(registration));
        }
        if (registration.Width < 0 || registration.Height < 0 || registration.DurationSeconds < 0 || registration.PageCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(registration), "Technical measurements cannot be negative.");
        }
        if (registration.Latitude is < -90 or > 90 || registration.Longitude is < -180 or > 180)
        {
            throw new ArgumentOutOfRangeException(nameof(registration), "GPS coordinates are outside their valid range.");
        }
        ValidateJson(registration.MetadataJson, nameof(registration.MetadataJson));
        foreach (var file in registration.Files)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(file.FilePath);
            ArgumentException.ThrowIfNullOrWhiteSpace(file.FileName);
            ArgumentException.ThrowIfNullOrWhiteSpace(file.MimeType);
            if (file.ByteSize < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(registration), "File size cannot be negative.");
            }

            NormalizeHash(file.ContentHash);
            NormalizeRole(file.Role);
            if (file.SourceId == Guid.Empty || file.DeviceId == Guid.Empty)
            {
                throw new ArgumentException("Source and device IDs cannot be empty.", nameof(registration));
            }

            if (string.Equals(file.Role, LocalAssetFileRoles.Derivative, StringComparison.OrdinalIgnoreCase)
                && string.IsNullOrWhiteSpace(file.DerivativeKind))
            {
                throw new ArgumentException("Derivative files require a derivative kind.", nameof(registration));
            }
        }
    }

    private static void ValidateAnnotation(LocalAssetAnnotation annotation)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        ArgumentException.ThrowIfNullOrWhiteSpace(annotation.Kind);
        ArgumentException.ThrowIfNullOrWhiteSpace(annotation.Value);
        ArgumentException.ThrowIfNullOrWhiteSpace(annotation.Source);
        if (annotation.Confidence is < 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(annotation), "Confidence must be between zero and one.");
        }
        ValidateJson(annotation.ProvenanceJson, nameof(annotation.ProvenanceJson));
    }

    private static void ValidateJson(string? value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        try
        {
            using var _ = JsonDocument.Parse(value);
        }
        catch (JsonException exception)
        {
            throw new ArgumentException("Value must contain valid JSON.", parameterName, exception);
        }
    }

    private static string NormalizeHash(string hash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hash);
        var normalized = hash.Trim().ToLowerInvariant();
        if (normalized.Length != 64 || normalized.Any(character => !Uri.IsHexDigit(character)))
        {
            throw new ArgumentException("Content hash must be a 64-character SHA-256 hexadecimal value.", nameof(hash));
        }
        return normalized;
    }

    private static string NormalizeMediaKind(string kind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        var normalized = kind.Trim().ToLowerInvariant();
        if (!LocalAssetMediaKinds.All.Contains(normalized))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), $"Unsupported local media kind '{kind}'.");
        }
        return normalized;
    }

    private static string NormalizeRole(string role)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        var normalized = role.Trim().ToLowerInvariant();
        if (!LocalAssetFileRoles.All.Contains(normalized))
        {
            throw new ArgumentOutOfRangeException(nameof(role), $"Unsupported local file role '{role}'.");
        }
        return normalized;
    }

    /// <summary>
    /// The one test that keeps Vault images and View items apart (Videos spec D44). A query without a Vault scope never returns a
    /// Vault image, even if it is handed a Vault library; a query with one returns only Vault images, optionally of one folder
    /// gallery or one hand-made Vault gallery.
    /// </summary>
    private static string VaultPredicate(LocalAssetVaultScope? vault, DynamicParameters parameters)
    {
        if (vault is null)
        {
            return "NOT EXISTS (SELECT 1 FROM vault_image_items vx WHERE vx.item_id = li.id)";
        }

        parameters.Add("VaultFolderId", vault.FolderId is { } folder ? GuidSql.ToBlob(folder) : null, System.Data.DbType.Binary);
        parameters.Add("VaultGalleryId", vault.GalleryId is { } gallery ? GuidSql.ToBlob(gallery) : null, System.Data.DbType.Binary);
        return """
            EXISTS (SELECT 1 FROM vault_image_items vx
                     WHERE vx.item_id = li.id
                       AND (@VaultFolderId IS NULL OR vx.folder_id = @VaultFolderId)
                       AND (@VaultGalleryId IS NULL OR EXISTS (
                            SELECT 1 FROM vault_gallery_items vgx
                             WHERE vgx.gallery_id = @VaultGalleryId AND vgx.item_id = vx.item_id)))
            """;
    }

    internal static string? BuildSearchExpression(string? search)
    {
        if (string.IsNullOrWhiteSpace(search))
        {
            return null;
        }

        var terms = search.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(term => term.Replace("\"", "\"\"", StringComparison.Ordinal))
            .Where(term => term.Length != 0)
            .Take(20)
            .Select(term => $"\"{term}\"*")
            .ToArray();
        return terms.Length == 0 ? null : string.Join(" AND ", terms);
    }

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string NormalizeScopeKind(string value) => value switch
    {
        LocalAssetScopeKinds.Personal => LocalAssetScopeKinds.Personal,
        LocalAssetScopeKinds.Shared => LocalAssetScopeKinds.Shared,
        // A Vault image is stored as a shared item with no owner; the Vault image library it sits in is what makes it Vault.
        LocalAssetScopeKinds.Vault => LocalAssetScopeKinds.Shared,
        _ => throw new ArgumentException("Local item scope must be personal or shared.", nameof(value)),
    };

    private static void ValidateSourceIdentity(
        System.Data.IDbConnection connection,
        System.Data.IDbTransaction transaction,
        LocalAssetRegistration registration,
        string scopeKind,
        bool isVault,
        LocalAssetFileRegistration file)
    {
        if (isVault)
        {
            // A Vault image has no View source or device: it is never part of a Personal Space, the Shared library or a source policy.
            if (file.SourceId is not null || file.DeviceId is not null)
            {
                throw new InvalidOperationException("A Vault image cannot belong to a View source or device.");
            }

            return;
        }

        if (file.SourceId.HasValue && connection.ExecuteScalar<long>("""
                SELECT COUNT(1) FROM view_sources
                 WHERE id=@SourceId AND scope_kind=@scopeKind AND library_id=@LibraryId
                   AND ((@scopeKind='shared' AND personal_space_id IS NULL)
                     OR personal_space_id=@PersonalSpaceId);
                """, new { file.SourceId, registration.PersonalSpaceId, registration.LibraryId, scopeKind }, transaction) == 0)
        {
            throw new InvalidOperationException("A file source must belong to the item's exact View scope.");
        }

        if (scopeKind == LocalAssetScopeKinds.Shared && file.SourceId is null)
        {
            throw new InvalidOperationException("Shared files require a verified server-owned View source.");
        }

        if (scopeKind == LocalAssetScopeKinds.Shared && file.DeviceId is not null)
        {
            throw new InvalidOperationException("Shared file observations cannot belong to a personal device.");
        }

        if (file.DeviceId.HasValue && connection.ExecuteScalar<long>("""
                SELECT COUNT(1) FROM view_devices
                 WHERE id = @DeviceId AND personal_space_id = @PersonalSpaceId;
                """, new { file.DeviceId, registration.PersonalSpaceId }, transaction) == 0)
        {
            throw new InvalidOperationException("A file device must belong to the asset's Personal Space.");
        }
    }
}
