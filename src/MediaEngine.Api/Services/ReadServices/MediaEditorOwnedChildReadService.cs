using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediaEngine.Api.Services.EditSession;
using MediaEngine.Application.ReadModels;
using MediaEngine.Application.Services;
using MediaEngine.Domain;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.ReadServices;

namespace MediaEngine.Api.Services.ReadServices;

/// <summary>
/// Reads physical, owned children beneath an editor target. This intentionally
/// does not use provider search or provider catalogue membership: a row always
/// represents an asset currently in the local library.
/// </summary>
public sealed class MediaEditorOwnedChildReadService(IDatabaseConnection db) : IMediaEditorOwnedChildReadService
{
    private const int DefaultPageSize = 50;
    private const int MaximumPageSize = 100;
    private static readonly string[] IdentityCanonicalKeys =
    [
        .. BridgeIdKeys.All.OrderBy(key => key, StringComparer.Ordinal),
        MetadataFieldConstants.IdentityRevision,
        MetadataFieldConstants.IdentityProvider,
        MetadataFieldConstants.IdentityProviderItemId,
        MetadataFieldConstants.WikidataQidScope,
        MetadataFieldConstants.SeasonNumber,
        MetadataFieldConstants.EpisodeNumber,
        MetadataFieldConstants.TrackNumber,
        MetadataFieldConstants.DiscNumber,
        MetadataFieldConstants.IssueNumber,
        // These legacy canonical placement keys have no shared constants yet.
        "volume_number", "part_number"
    ];

    public Task<IReadOnlyDictionary<Guid, string>> GetSelectionRevisionsForAssetsAsync(
        Guid parentEntityId, IReadOnlyList<Guid> assetIds, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (assetIds.Count == 0 || assetIds.Count > 1000 || assetIds.Contains(Guid.Empty))
        {
            return Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
        }

        return db.ExecuteReadAsync<IReadOnlyDictionary<Guid, string>>((connection, transaction, token) =>
        {
            var parentWorkId = ResolveParentWorkId(connection, parentEntityId, transaction);
            if (parentWorkId is null)
            {
                return new Dictionary<Guid, string>();
            }
            var rows = new List<OwnedChildRow>(assetIds.Count);
            foreach (var batch in assetIds.Distinct().Chunk(400))
            {
                ct.ThrowIfCancellationRequested();
                rows.AddRange(MediaEditorOwnedChildReadRepository.QueryRowsForAssets(connection, transaction, batch, ct));
            }
            var revisions = GetSelectionRevisions(connection, rows, ct, transaction);
            return revisions;
        }, ct);
    }

    public async Task<IReadOnlyList<MediaEditorAssetAccessSegment>> GetAccessSegmentsAsync(Guid parentEntityId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = db.CreateConnection();
        var parentWorkId = ResolveParentWorkId(connection, parentEntityId);
        if (parentWorkId is null)
        {
            return [];
        }
        return await MediaEditorOwnedChildReadRepository.QueryAccessSegmentsAsync<MediaEditorAssetAccessSegment>(connection, parentWorkId.Value, ct);
    }

    public Task<MediaEditorOwnedChildSearchEnvelope?> SearchAsync(
        Guid parentEntityId,
        string? query,
        int page,
        int pageSize,
        int? season,
        int? disc,
        int? volume,
        string? matchStatus,
        string? fileStatus,
        CancellationToken ct,
        IReadOnlyList<string>? allowedSegments = null,
        bool directOnly = false)
    {
        ct.ThrowIfCancellationRequested();
        page = Math.Max(1, page);
        pageSize = pageSize <= 0 ? DefaultPageSize : Math.Min(pageSize, MaximumPageSize);

        return db.ExecuteReadAsync<MediaEditorOwnedChildSearchEnvelope?>((connection, transaction, token) =>
        {
            var parentWorkId = ResolveParentWorkId(connection, parentEntityId, transaction);

            if (parentWorkId is not { } resolvedParentWorkId || resolvedParentWorkId == Guid.Empty)
            {
                return null;
            }

            var rootWorkId = MediaEditorOwnedChildReadRepository.ResolveRootWorkId(connection, transaction, resolvedParentWorkId) ?? resolvedParentWorkId;

            var normalizedQuery = (query ?? string.Empty).Trim();
            var normalizedMatchStatus = NormalizeFilter(matchStatus, "matched", "unmatched");
            var normalizedFileStatus = string.IsNullOrWhiteSpace(fileStatus) ? null : fileStatus.Trim();
            var searchQuery = new OwnedChildQuery(
                resolvedParentWorkId,
                rootWorkId,
                normalizedQuery,
                season,
                disc,
                volume,
                normalizedMatchStatus,
                normalizedFileStatus,
                allowedSegments is not null ? 1 : 0,
                allowedSegments?.Count > 0 ? allowedSegments : ["<none>"],
                directOnly ? 1 : 0,
                EditorMatchRule.IdentityKeys,
                pageSize,
                (page - 1) * pageSize);

            var totalCount = MediaEditorOwnedChildReadRepository.CountOwnedChildren(connection, transaction, searchQuery);
            var rows = MediaEditorOwnedChildReadRepository.QueryOwnedChildRows(connection, transaction, searchQuery, ct);
            var selectionRevisions = GetSelectionRevisions(connection, rows, ct, transaction);
            var items = rows.Select(row => new MediaEditorOwnedChildEnvelope(
                row.AssetId,
                row.WorkId,
                row.ParentWorkId,
                row.RootWorkId,
                string.IsNullOrWhiteSpace(row.MatchedTitle) ? GetFileName(row.SourceFilePath) : row.MatchedTitle,
                row.MatchedTitle,
                row.MatchedNumber,
                GetFileName(row.SourceFilePath),
                row.SourceFilePath,
                row.MatchState,
                row.FileState,
                row.SeasonNumber,
                row.DiscNumber,
                row.VolumeNumber,
                row.EditionId,
                row.EditionLabel,
                row.EditionAssetCount,
                row.WorkEditionCount,
                !row.HasEditionMetadata && !row.HasEditionArtwork
                    && !HasMeaningfulEditionLabel(row.EditionLabel),
                row.WorkId,
                row.HasEditionArtwork ? row.EditionId
                    : row.MediaType == "Music" ? row.RootWorkId : row.WorkId,
                row.HasEditionMetadata ? row.EditionId : row.WorkId,
                "asset",
                row.EditionReleaseId,
                row.ParentWorkId,
                selectionRevisions[row.AssetId],
                BuildMatchReason(row),
                row.FileSizeBytes > 0 ? row.FileSizeBytes : null)).ToList();

            return new MediaEditorOwnedChildSearchEnvelope(
                parentEntityId, page, pageSize, totalCount, items);
        }, ct);
    }

    public Task<MediaEditorOwnedChildSelectionSnapshotEnvelope?> SnapshotMatchingAsync(
        Guid parentEntityId,
        string? query,
        int? season,
        int? disc,
        int? volume,
        string? matchStatus,
        string? fileStatus,
        CancellationToken ct,
        IReadOnlyList<string> allowedSegments)
    {
        ct.ThrowIfCancellationRequested();
        return db.ExecuteReadAsync<MediaEditorOwnedChildSelectionSnapshotEnvelope?>((connection, transaction, token) =>
        {
            var parentWorkId = ResolveParentWorkId(connection, parentEntityId, transaction);
            if (parentWorkId is not { } resolvedParentWorkId || resolvedParentWorkId == Guid.Empty)
            {
                return null;
            }

            var rootWorkId = MediaEditorOwnedChildReadRepository.ResolveRootWorkId(connection, transaction, resolvedParentWorkId) ?? resolvedParentWorkId;
            var snapshotQuery = new OwnedChildQuery(
                resolvedParentWorkId,
                rootWorkId,
                (query ?? string.Empty).Trim(),
                season,
                disc,
                volume,
                NormalizeFilter(matchStatus, "matched", "unmatched"),
                string.IsNullOrWhiteSpace(fileStatus) ? null : fileStatus.Trim(),
                1,
                allowedSegments.Count > 0 ? allowedSegments : ["<none>"],
                0,
                EditorMatchRule.IdentityKeys,
                1001,
                0);
            var rows = MediaEditorOwnedChildReadRepository.QueryOwnedChildRows(connection, transaction, snapshotQuery, ct);
            if (rows.Count > 1000)
            {
                return new(parentEntityId, true, []);
            }

            var revisions = GetSelectionRevisions(connection, rows, ct, transaction);
            var items = rows.Select(row => new MediaEditorOwnedChildSelectionItemEnvelope(
                row.AssetId, revisions[row.AssetId], row.LibraryId, row.MediaType)).ToList();
            return new(parentEntityId, false, items);
        }, ct);
    }

    private static Guid? ResolveParentWorkId(System.Data.IDbConnection connection, Guid parentEntityId,
        System.Data.IDbTransaction? transaction = null) =>
        MediaEditorOwnedChildReadRepository.ResolveParentWorkId(connection, parentEntityId, transaction);

    private static string? NormalizeFilter(string? value, params string[] allowed) =>
        allowed.Contains(value?.Trim() ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            ? value!.Trim().ToLowerInvariant()
            : null;

    private static string GetFileName(string path)
    {
        var normalized = path.Replace('\\', '/');
        var separatorIndex = normalized.LastIndexOf('/');
        return separatorIndex >= 0 ? normalized[(separatorIndex + 1)..] : normalized;
    }

    private static bool HasMeaningfulEditionLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return false;
        }
        var value = label.Trim().ToLowerInvariant();
        return new[] { "edition", "release", "cut", "version", "printing", "variant",
            "remaster", "narrat", "translation", "illustrated", "deluxe", "anniversary" }
            .Any(value.Contains);
    }

    private static IReadOnlyDictionary<Guid, string> GetSelectionRevisions(
        System.Data.IDbConnection connection, IReadOnlyList<OwnedChildRow> rows, CancellationToken ct,
        System.Data.IDbTransaction? transaction = null)
    {
        var entityIds = rows.SelectMany(row => new Guid?[]
            { row.AssetId, row.EditionId, row.WorkId, row.ParentWorkId, row.RootWorkId })
            .Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToArray();
        var identities = new Dictionary<Guid, List<IdentityPiece>>();
        foreach (var batch in entityIds.Chunk(400))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var identity in MediaEditorOwnedChildReadRepository.QueryIdentityPieces(connection, transaction, batch, IdentityCanonicalKeys, ct))
            {
                if (!identities.TryGetValue(identity.EntityId, out var pieces))
                {
                    identities[identity.EntityId] = pieces = [];
                }
                pieces.Add(identity);
            }
        }

        return rows.ToDictionary(row => row.AssetId, row =>
        {
            var relatedIds = new Guid?[]
                { row.AssetId, row.EditionId, row.WorkId, row.ParentWorkId, row.RootWorkId };
            var identityState = relatedIds.Where(id => id.HasValue).Select(id => id!.Value)
                .Distinct().SelectMany(id => identities.GetValueOrDefault(id) ?? [])
                .OrderBy(piece => piece.EntityId)
                .ThenBy(piece => piece.Kind, StringComparer.Ordinal)
                .ThenBy(piece => piece.IdentityKey, StringComparer.Ordinal)
                .ThenBy(piece => piece.IdentityValue, StringComparer.Ordinal)
                .ToArray();
            // Only membership and identity facts enter this digest. Paths, file status,
            // codec data, and display artwork may change without invalidating selection.
            var snapshot = JsonSerializer.Serialize(new
            {
                version = 1,
                row.AssetId,
                row.EditionId,
                row.WorkId,
                row.ParentWorkId,
                row.RootWorkId,
                row.LibraryId,
                row.MediaType,
                row.WorkKind,
                row.WorkOrdinal,
                row.WorkOrdinalSort,
                row.WorkWikidataQid,
                row.EditionWikidataQid,
                identityState
            });
            return "v1:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot))).ToLowerInvariant();
        });
    }

    /// <summary>
    /// The plain-words reason an owned file is not matched (the editor's family tree shows it beside the amber "not matched" mark);
    /// null when it is matched. Built only from what this row already holds, so it names what to look at, not a guess.
    /// </summary>
    internal static string? BuildMatchReason(string matchState, string mediaType, string? matchedNumber, int? seasonNumber)
    {
        if (string.Equals(matchState, "matched", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return mediaType switch
        {
            "TV" when seasonNumber is null || string.IsNullOrWhiteSpace(matchedNumber)
                => "The file name has no season and episode number, and no show on a provider matches it yet.",
            "TV" => "No show, season or episode on a provider matches this file yet.",
            "Music" => "No album or song on a provider matches this file yet.",
            "Books" or "Audiobooks" or "Comics" => "No book or issue on a provider matches this file yet.",
            "Videos" => "This video is not in a series.",
            _ => "No provider matches this file yet.",
        };
    }

    private static string? BuildMatchReason(OwnedChildRow row) =>
        BuildMatchReason(row.MatchState, row.MediaType, row.MatchedNumber, row.SeasonNumber);
}
