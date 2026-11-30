using System.Globalization;
using System.Text;
using System.Text.Json;
using MediaEngine.Api.Services.EditSession;
using MediaEngine.Application.ReadModels;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Artwork;
using MediaEngine.Domain;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.ReadServices;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Api.Services.ReadServices;

public sealed class MediaEditorNavigationReadService(
    IDatabaseConnection db,
    ISearchService searchService,
    IHierarchyAlignmentService hierarchyAlignment,
    IExternalLookupGuard? lookupGuard = null) : IMediaEditorNavigationReadService, IMediaEditorMembershipReadService
{
    public async Task<MediaEditorNavigatorEnvelope?> GetNavigatorAsync(Guid entityId, CancellationToken ct, bool structureOnly = false) =>
        await BuildMediaEditorNavigatorCoreAsync(entityId, db, ct, structureOnly);

    public async Task<IReadOnlyList<MembershipSuggestionEnvelope>> GetSuggestionsAsync(
        Guid entityId,
        string field,
        string? query,
        string? source,
        Guid? parentEntityId,
        string? parentValue,
        CancellationToken ct) =>
        await BuildMembershipSuggestionsAsync(entityId, field, query, source, parentEntityId, parentValue, db, searchService, lookupGuard, ct);

    public async Task<MembershipPreviewEnvelope?> PreviewAsync(Guid entityId, MembershipPreviewRequest request, CancellationToken ct) =>
        await hierarchyAlignment.PreviewAsync(entityId, request, ct);

    public async Task<MembershipPreviewEnvelope?> ApplyAsync(Guid entityId, MembershipPreviewRequest request, CancellationToken ct) =>
        await hierarchyAlignment.ApplyAsync(entityId, request, ct);

    private static async Task<EditorLaunchContext?> ResolveEditorLaunchContextAsync(
        Guid entityId,
        IDatabaseConnection db,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        using var conn = db.CreateConnection();

        var workRow = MediaEditorNavigationReadRepository.FindLaunchWork(conn, entityId);

        if (workRow is not null)
        {
            var workId = workRow.WorkId;
            var representativeAsset = GetRepresentativeAssetForWorkTree(conn, workId);
            return new EditorLaunchContext(
                entityId,
                "Work",
                workId,
                workRow.ParentWorkId,
                workRow.RootWorkId ?? workId,
                string.IsNullOrWhiteSpace(workRow.MediaType) ? "Books" : workRow.MediaType,
                string.IsNullOrWhiteSpace(workRow.WorkKind) ? "standalone" : workRow.WorkKind,
                representativeAsset?.AssetId,
                representativeAsset?.FilePath,
                representativeAsset?.WritebackStatus);
        }

        var collectionRow = MediaEditorNavigationReadRepository.FindLaunchCollection(conn, entityId);

        if (collectionRow is not null)
        {
            var collectionWorkId = collectionRow.WorkId;
            var representativeAsset = GetRepresentativeAssetForWorkTree(conn, collectionWorkId);
            return new EditorLaunchContext(
                entityId,
                "Collection",
                collectionWorkId,
                collectionRow.ParentWorkId,
                collectionRow.RootWorkId ?? collectionWorkId,
                string.IsNullOrWhiteSpace(collectionRow.MediaType) ? "Books" : collectionRow.MediaType,
                string.IsNullOrWhiteSpace(collectionRow.WorkKind) ? "standalone" : collectionRow.WorkKind,
                representativeAsset?.AssetId,
                representativeAsset?.FilePath,
                representativeAsset?.WritebackStatus);
        }

        var assetRow = MediaEditorNavigationReadRepository.FindLaunchAsset(conn, entityId);

        if (assetRow is null)
        {
            return null;
        }

        var assetWorkId = assetRow.WorkId;
        return new EditorLaunchContext(
            entityId,
            "MediaAsset",
            assetWorkId,
            assetRow.ParentWorkId,
            assetRow.RootWorkId ?? assetWorkId,
            string.IsNullOrWhiteSpace(assetRow.MediaType) ? "Books" : assetRow.MediaType,
            string.IsNullOrWhiteSpace(assetRow.WorkKind) ? "standalone" : assetRow.WorkKind,
            assetRow.AssetId,
            assetRow.FilePath,
            assetRow.WritebackStatus);
    }

    private static EditorAssetSample? GetRepresentativeAssetForWorkTree(
        System.Data.IDbConnection conn,
        Guid workId) =>
        MediaEditorNavigationReadRepository.GetRepresentativeAssetForWorkTree(conn, workId);

    private static string NormalizeEditorMediaType(string? mediaType) =>
        (mediaType ?? string.Empty).Trim() switch
        {
            "Book" => "Books",
            "Comic" => "Comics",
            "" => "Books",
            var value => value,
        };

    private sealed record EditorLaunchContext(
        Guid LaunchEntityId,
        string LaunchEntityKind,
        Guid WorkId,
        Guid? ParentWorkId,
        Guid RootWorkId,
        string MediaType,
        string WorkKind,
        Guid? RepresentativeAssetId,
        string? RepresentativeMediaFilePath,
        string? RepresentativeWritebackStatus);

    private static async Task<MediaEditorNavigatorEnvelope?> BuildMediaEditorNavigatorCoreAsync(
        Guid entityId,
        IDatabaseConnection db,
        CancellationToken ct,
        bool structureOnly = false)
    {
        var launch = await ResolveEditorLaunchContextAsync(entityId, db, ct);
        if (launch is null)
        {
            return null;
        }

        var mediaType = NormalizeEditorMediaType(launch.MediaType);
        var rootWorkId = launch.RootWorkId == Guid.Empty ? launch.WorkId : launch.RootWorkId;

        using var conn = db.CreateConnection();
        var treeRows = QueryNavigatorTree(conn, rootWorkId);
        if (treeRows.Count == 0)
        {
            return null;
        }

        var enabled = IsSeriesAwareNavigatorEnabled(mediaType, launch, treeRows);
        if (!enabled)
        {
            return new MediaEditorNavigatorEnvelope(
                Enabled: false,
                MediaType: mediaType,
                ContainerEntityId: launch.WorkId,
                SelectedEntityId: launch.WorkId,
                ContainerLabel: GetNavigatorContainerLabel(mediaType),
                ContainerTitle: string.Empty,
                ContainerSubtitle: null,
                Nodes: []);
        }

        if (structureOnly)
        {
            // The family tree pages the files in itself (owned-children), so only the root and the parents (seasons, albums, series) are read here.
            treeRows = treeRows
                .Where(row => row.Depth == 0 || string.Equals(row.WorkKind, "parent", StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        var valueMap = QueryNavigatorValues(conn, treeRows);
        var descendantOwnedCounts = ComputeNavigatorOwnedCounts(treeRows, valueMap);
        var orderedRows = OrderNavigatorRows(treeRows, valueMap);
        var matched = QueryNavigatorMatchedIds(conn, treeRows);
        var parentOf = treeRows.ToDictionary(row => row.WorkId, row => row.ParentWorkId);
        var nodes = orderedRows
            .Select(row => BuildNavigatorNodeEnvelope(mediaType, row, valueMap, descendantOwnedCounts))
            .Select(node => WithMatchState(mediaType, node, parentOf, matched))
            .ToList();

        var rootNode = nodes.FirstOrDefault(node => node.IsRoot)
            ?? nodes.FirstOrDefault();

        return new MediaEditorNavigatorEnvelope(
            Enabled: true,
            MediaType: mediaType,
            ContainerEntityId: rootWorkId,
            SelectedEntityId: launch.WorkId,
            ContainerLabel: GetNavigatorContainerLabel(mediaType),
            ContainerTitle: rootNode?.Title ?? string.Empty,
            ContainerSubtitle: rootNode?.Subtitle,
            Nodes: nodes);
    }

    // The works in the tree that carry an identity of their own (the family dropdown's mark: any key of EditorMatchRule.IdentityKeys). A fact about
    // a file (a film's or book's id, an episode's id) is stored on the file's media asset, not on the Work, so a file-level work also counts the ids
    // of its first file. The rule for what counts, where it is read and which file is first is EditorMatchRule / EditorFirstFileRule, the same one
    // the Match tab's read uses; a container (a show, a season, an album) is never read from the file under it.
    private static HashSet<Guid> QueryNavigatorMatchedIds(SqliteConnection conn, IReadOnlyList<NavigatorTreeRow> rows)
    {
        var hexes = rows.Select(row => row.WorkId.ToString("N")).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (hexes.Length == 0)
        {
            return [];
        }

        var matched = MediaEditorNavigationReadRepository.QueryWorksWithIdentityValue(conn, hexes, EditorMatchRule.IdentityKeys);

        var fileHexes = rows
            .Where(row => !EditorMatchRule.IsContainer(row.WorkKind) && !matched.Contains(row.WorkId))
            .Select(row => row.WorkId.ToString("N"))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (fileHexes.Length == 0)
        {
            return matched;
        }

        foreach (var workId in MediaEditorNavigationReadRepository.QueryWorksWhoseFirstFileHoldsIdentityValue(
            conn, fileHexes, EditorMatchRule.IdentityKeys, EditorFirstFileRule.FirstAssetIdOfWork("e.work_id")))
        {
            matched.Add(workId);
        }

        return matched;
    }

    // A node is matched when it, or the show / album / series it sits under, carries a provider identity (a season rarely has its own).
    private static MediaEditorNavigatorNodeEnvelope WithMatchState(
        string mediaType,
        MediaEditorNavigatorNodeEnvelope node,
        IReadOnlyDictionary<Guid, Guid?> parentOf,
        HashSet<Guid> matched)
    {
        // A series of videos and its sections are never "not matched": videos have no provider record, and a video's own mark is its series.
        if (string.Equals(mediaType, "Videos", StringComparison.Ordinal))
        {
            return node;
        }

        Guid? current = node.NodeId;
        var guard = 0;
        while (current is { } id && guard++ < 8)
        {
            if (matched.Contains(id))
            {
                return node;
            }

            current = parentOf.GetValueOrDefault(id);
        }

        return node with
        {
            MatchState = "unmatched",
            MatchReason = MediaEditorOwnedChildReadService.BuildMatchReason("unmatched", mediaType, "1", 1),
        };
    }

    private static async Task<IReadOnlyList<MembershipSuggestionEnvelope>> BuildMembershipSuggestionsAsync(
        Guid entityId,
        string field,
        string? query,
        string? source,
        Guid? parentEntityId,
        string? parentValue,
        IDatabaseConnection db,
        ISearchService searchService,
        IExternalLookupGuard? lookupGuard,
        CancellationToken ct)
    {
        var launch = await ResolveEditorLaunchContextAsync(entityId, db, ct);
        if (launch is null)
        {
            return [];
        }

        var mediaType = NormalizeEditorMediaType(launch.MediaType);
        var normalizedField = (field ?? string.Empty).Trim().ToLowerInvariant();
        var normalizedSource = string.IsNullOrWhiteSpace(source) ? "local" : source.Trim().ToLowerInvariant();
        var normalizedQuery = (query ?? string.Empty).Trim();

        // An item in a library that never looks anything up (a plain kind) is offered local suggestions only, never a provider search.
        if (normalizedSource == "retail"
            && lookupGuard is not null
            && (await lookupGuard.BlocksEntityAsync(entityId, ct) || await lookupGuard.BlocksEntityAsync(launch.WorkId, ct)))
        {
            normalizedSource = "local";
        }

        using var conn = db.CreateConnection();
        if (normalizedSource == "retail" && mediaType is "TV" or "Music" or "Comics")
        {
            return await BuildRetailMembershipSuggestionsAsync(mediaType, normalizedField, normalizedQuery, parentValue, searchService, ct);
        }

        return normalizedField switch
        {
            "show" when mediaType == "TV" => QueryTvShowSuggestions(conn, normalizedQuery),

            "season" when mediaType == "TV" && parentEntityId.HasValue => QuerySeasonSuggestions(conn, parentEntityId.Value, normalizedQuery),

            "artist" when mediaType == "Music" => QueryDistinctTextSuggestions(
                conn,
                mediaType,
                normalizedQuery,
                titleKey: "artist",
                subtitleKeys: ["album", "year"],
                suggestionKind: "artist"),

            "album" when mediaType == "Music" => QueryParentSuggestions(
                conn,
                mediaType,
                normalizedQuery,
                suggestionKind: "album",
                titleSelector: row => StringHelpers.FirstNonBlankOr(string.Empty, row.WorkAlbum, row.WorkTitle, FormatParentKeyFallback(row.ParentKey)),
                subtitleSelector: row => BuildDelimitedLabel(StringHelpers.FirstNonBlankOr(string.Empty, row.WorkArtist), StringHelpers.FirstNonBlankOr(string.Empty, row.WorkYear)),
                additionalFilter: row => string.IsNullOrWhiteSpace(parentValue)
                    || (!string.IsNullOrWhiteSpace(row.WorkArtist)
                        && row.WorkArtist.Contains(parentValue, StringComparison.OrdinalIgnoreCase))),

            "series" when mediaType is "Books" or "Audiobooks" or "Comics" => QueryParentSuggestions(
                conn,
                mediaType,
                normalizedQuery,
                suggestionKind: "series",
                titleSelector: row => StringHelpers.FirstNonBlankOr(string.Empty, row.WorkSeries, row.WorkTitle, FormatParentKeyFallback(row.ParentKey)),
                subtitleSelector: row => BuildDelimitedLabel(row.WorkAuthor, row.WorkYear)),
            _ => [],
        };
    }

    private static IReadOnlyList<NavigatorTreeRow> QueryNavigatorTree(SqliteConnection conn, Guid rootWorkId) =>
        MediaEditorNavigationReadRepository.QueryNavigatorTree(conn, rootWorkId);

    private static IReadOnlyList<NavigatorValueRow> QueryNavigatorParentValues(SqliteConnection conn, string mediaType) =>
        MediaEditorNavigationReadRepository.QueryNavigatorParentValues(conn, mediaType);

    private static string? GetParentSuggestionValue(NavigatorValueRow row, string key) => key switch
    {
        "show_name" => row.WorkShowName,
        "album" => row.WorkAlbum,
        "artist" => row.WorkArtist,
        "series" => row.WorkSeries,
        "author" => row.WorkAuthor,
        "year" => row.WorkYear,
        "title" => row.WorkTitle,
        _ => null,
    };

    private static string? FormatParentKeyFallback(string? parentKey) =>
        string.IsNullOrWhiteSpace(parentKey)
            ? null
            : CultureInfo.CurrentCulture.TextInfo.ToTitleCase(parentKey.Replace('|', ' '));

    private static string BuildDelimitedLabel(params string?[] values) => string.Join(" • ", values
        .Where(value => !string.IsNullOrWhiteSpace(value))
        .Select(value => value!.Trim())
        .Distinct(StringComparer.OrdinalIgnoreCase));

    private static int? ToInt(long? value) =>
        value.HasValue && value.Value is >= int.MinValue and <= int.MaxValue ? (int)value.Value : null;

    private static int? ParseNavigatorOrdinal(string? raw, int? fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }
        var digits = new string(raw.Trim().TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out var parsed) ? parsed : fallback;
    }

    private static Dictionary<Guid, NavigatorValueRow> QueryNavigatorValues(
        SqliteConnection conn,
        IReadOnlyList<NavigatorTreeRow> rows)
    {
        var workIdHexes = rows
            .Select(row => row.WorkId.ToString("N"))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (workIdHexes.Length == 0)
        {
            return [];
        }

        return MediaEditorNavigationReadRepository.QueryNavigatorValues(conn, workIdHexes);
    }

    private static bool IsSeriesAwareNavigatorEnabled(
        string mediaType,
        EditorLaunchContext launch,
        IReadOnlyList<NavigatorTreeRow> rows) =>
        mediaType switch
        {
            "TV" or "Music" => true,
            "Movies" => true,
            "Books" or "Audiobooks" or "Comics" or "Videos" => rows.Count > 1,
            _ => false,
        };

    private static IReadOnlyDictionary<Guid, int> ComputeNavigatorOwnedCounts(
        IReadOnlyList<NavigatorTreeRow> rows,
        IReadOnlyDictionary<Guid, NavigatorValueRow> valueMap)
    {
        var childrenByParent = rows
            .Where(row => row.ParentWorkId.HasValue)
            .GroupBy(row => row.ParentWorkId!.Value)
            .ToDictionary(group => group.Key, group => group.Select(row => row.WorkId).ToList());
        var rowMap = rows.ToDictionary(row => row.WorkId);
        var cache = new Dictionary<Guid, int>();

        int CountOwned(Guid workId)
        {
            if (cache.TryGetValue(workId, out var cached))
            {
                return cached;
            }

            var row = rowMap[workId];
            var isParent = string.Equals(row.WorkKind, "parent", StringComparison.OrdinalIgnoreCase);
            int count;
            if (!isParent)
            {
                count = IsOwnedNavigatorLeaf(row, valueMap) ? 1 : 0;
            }
            else
            {
                count = childrenByParent.TryGetValue(workId, out var children)
                    ? children.Sum(CountOwned)
                    : 0;
            }

            cache[workId] = count;
            return count;
        }

        foreach (var row in rows)
        {
            CountOwned(row.WorkId);
        }

        return cache;
    }

    private static IReadOnlyList<NavigatorTreeRow> OrderNavigatorRows(
        IReadOnlyList<NavigatorTreeRow> rows,
        IReadOnlyDictionary<Guid, NavigatorValueRow> valueMap) =>
        rows.OrderBy(row => row.Depth)
            .ThenBy(row => row.ParentWorkId)
            .ThenBy(row => row.Ordinal ?? int.MaxValue)
            .ThenBy(row =>
            {
                if (!valueMap.TryGetValue(row.WorkId, out var value))
                {
                    return row.WorkId.ToString("D");
                }

                return StringHelpers.FirstNonBlankOr(string.Empty,
                    GetDisplayOverrideValue(value, "title"),
                    value.AssetEpisodeTitle,
                    value.AssetTitle,
                    GetDisplayOverrideValue(value, "title"),
                    value.WorkTitle,
                    value.WorkShowName,
                    value.WorkAlbum,
                    value.WorkSeries,
                    value.WorkAuthor,
                    row.WorkId.ToString("D"));
            }, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static MediaEditorNavigatorNodeEnvelope BuildNavigatorNodeEnvelope(
        string mediaType,
        NavigatorTreeRow row,
        IReadOnlyDictionary<Guid, NavigatorValueRow> valueMap,
        IReadOnlyDictionary<Guid, int> descendantOwnedCounts)
    {
        valueMap.TryGetValue(row.WorkId, out var value);
        var nodeKind = ResolveNavigatorNodeKind(mediaType, row);
        var scopeId = ResolveNavigatorScopeId(mediaType, nodeKind);
        var title = ResolveNavigatorTitle(mediaType, row, value);
        var subtitle = ResolveNavigatorSubtitle(mediaType, row, value, descendantOwnedCounts.TryGetValue(row.WorkId, out var ownedCount) ? ownedCount : 0);
        var ordinalLabel = ResolveNavigatorOrdinalLabel(mediaType, row, value);
        var isParent = string.Equals(row.WorkKind, "parent", StringComparison.OrdinalIgnoreCase);
        var quarantineCount = descendantOwnedCounts.TryGetValue(row.WorkId, out var count) ? count : 0;
        var isOwned = isParent ? quarantineCount > 0 : IsOwnedNavigatorLeaf(row, valueMap);
        var primaryAssetId = !isParent && isOwned ? value?.AssetId : null;
        var compactOrdinalLabel = ResolveCompactNavigatorOrdinalLabel(mediaType, row, value);
        var technicalBadges = primaryAssetId.HasValue ? BuildNavigatorTechnicalBadges(mediaType, value) : [];
        var isClickable = primaryAssetId.HasValue && isOwned && !isParent;
        var canSelectAsEditorTarget = (row.Depth == 0 || isParent)
            ? isOwned || row.Depth == 0
            : isClickable;

        return new MediaEditorNavigatorNodeEnvelope(
            NodeId: row.WorkId,
            ParentNodeId: row.ParentWorkId,
            EntityId: row.WorkId,
            ScopeId: scopeId,
            NodeKind: nodeKind,
            Label: GetNavigatorNodeLabel(nodeKind, row, value),
            Title: title,
            Subtitle: subtitle,
            OrdinalLabel: ordinalLabel,
            Depth: (int)row.Depth,
            IsRoot: row.Depth == 0,
            IsLeaf: !isParent,
            IsOwned: isOwned,
            PrimaryAssetId: primaryAssetId,
            CompactOrdinalLabel: compactOrdinalLabel,
            TechnicalBadges: technicalBadges,
            IsClickable: isClickable,
            CanSelectAsEditorTarget: canSelectAsEditorTarget,
            CanQuarantine: quarantineCount > 0,
            QuarantineCount: quarantineCount,
            // An episode shows the one picture rule the episode list uses: its stored still (a frame from the video included), then the provider's.
            ArtworkUrl: nodeKind == "episode"
                ? EffectiveArtworkResolver.ResolveEpisodePicture(
                    value?.ArtworkId is Guid episodeStillId ? $"/stream/artwork/{episodeStillId:D}" : null,
                    value?.ProviderStillUrl)
                : value?.ArtworkId is Guid artworkId ? $"/stream/artwork/{artworkId:D}" : null,
            ArtworkShape: nodeKind == "episode" ? "wide" : mediaType == "Music" ? "square" : value?.ArtworkShape?.ToLowerInvariant() ?? "portrait");
    }

    private static string ResolveNavigatorNodeKind(string mediaType, NavigatorTreeRow row) =>
        mediaType switch
        {
            "TV" when row.Depth == 0 => "series",
            "TV" when string.Equals(row.WorkKind, "parent", StringComparison.OrdinalIgnoreCase) => "season",
            "TV" => "episode",
            "Movies" when string.Equals(row.WorkKind, "parent", StringComparison.OrdinalIgnoreCase) => "film_series",
            "Movies" => "movie",
            "Music" when string.Equals(row.WorkKind, "parent", StringComparison.OrdinalIgnoreCase) => "album",
            "Music" => "track",
            "Comics" when string.Equals(row.WorkKind, "parent", StringComparison.OrdinalIgnoreCase) => "series",
            "Comics" => "issue",
            "Audiobooks" when string.Equals(row.WorkKind, "parent", StringComparison.OrdinalIgnoreCase) => "series",
            "Audiobooks" => "audiobook",
            "Books" when string.Equals(row.WorkKind, "parent", StringComparison.OrdinalIgnoreCase) => "series",
            "Books" => "book",
            _ => "work",
        };

    private static bool IsOwnedNavigatorLeaf(
        NavigatorTreeRow row,
        IReadOnlyDictionary<Guid, NavigatorValueRow> valueMap)
    {
        if (string.Equals(row.WorkKind, "parent", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return row.IsCatalogOnly == 0
               && !string.Equals(row.Ownership, "Unowned", StringComparison.OrdinalIgnoreCase)
               && !string.Equals(row.Ownership, "Missing", StringComparison.OrdinalIgnoreCase)
               && valueMap.TryGetValue(row.WorkId, out var value)
               && value.AssetId.HasValue;
    }

    private static string ResolveNavigatorScopeId(string mediaType, string nodeKind) =>
        nodeKind switch
        {
            "series" => "series",
            "film_series" => "series",
            "season" => "season",
            "episode" => "episode",
            "movie" => "work",
            "album" => "album",
            "track" => "track",
            "issue" or "book" or "audiobook" when mediaType is "Comics" or "Books" or "Audiobooks" => "volume_issue",
            _ => "work",
        };

    private static string GetNavigatorContainerLabel(string mediaType) =>
        mediaType switch
        {
            "TV" => "Series",
            "Music" => "Album",
            "Movies" => "Movie",
            "Comics" or "Books" or "Audiobooks" => "Series",
            _ => "Item",
        };

    private static string GetNavigatorNodeLabel(string nodeKind, NavigatorTreeRow row, NavigatorValueRow? value) =>
        nodeKind switch
        {
            "series" => "Series",
            "film_series" => "Film Series",
            "season" => ResolveNavigatorOrdinalLabel("TV", row, value) ?? "Season",
            "episode" => ResolveNavigatorOrdinalLabel("TV", row, value) ?? "Episode",
            "movie" => "Movie",
            "album" => "Album",
            "track" => ResolveNavigatorOrdinalLabel("Music", row, value) ?? "Track",
            "issue" => ResolveNavigatorOrdinalLabel("Comics", row, value) ?? "Issue",
            "book" => ResolveNavigatorOrdinalLabel("Books", row, value) ?? "Book",
            "audiobook" => ResolveNavigatorOrdinalLabel("Audiobooks", row, value) ?? "Audiobook",
            _ => "Item",
        };

    private static string ResolveNavigatorTitle(string mediaType, NavigatorTreeRow row, NavigatorValueRow? value) =>
        mediaType switch
        {
            "TV" when row.Depth == 0 => StringHelpers.FirstNonBlankOr(string.Empty, GetDisplayOverrideValue(value, "title"), value?.WorkShowName, value?.WorkTitle, FormatParentKeyFallback(row.ParentKey), "Series"),
            "TV" when string.Equals(row.WorkKind, "parent", StringComparison.OrdinalIgnoreCase) =>
                $"Season {ParseNavigatorOrdinal(value?.AssetSeasonNumber ?? value?.WorkSeasonNumber, ToInt(row.Ordinal))?.ToString(CultureInfo.InvariantCulture) ?? "?"}",
            "TV" => StringHelpers.FirstNonBlankOr(string.Empty, GetDisplayOverrideValue(value, "title"), value?.AssetEpisodeTitle, value?.AssetTitle, value?.WorkTitle, $"Episode {row.Ordinal?.ToString(CultureInfo.InvariantCulture) ?? "?"}"),
            "Movies" when string.Equals(row.WorkKind, "parent", StringComparison.OrdinalIgnoreCase) =>
                StringHelpers.FirstNonBlankOr(string.Empty, GetDisplayOverrideValue(value, "title"), value?.WorkSeries, value?.WorkTitle, FormatParentKeyFallback(row.ParentKey), "Film Series"),
            "Movies" => StringHelpers.FirstNonBlankOr(string.Empty, GetDisplayOverrideValue(value, "title"), value?.AssetTitle, value?.WorkTitle, "Movie"),
            "Music" when string.Equals(row.WorkKind, "parent", StringComparison.OrdinalIgnoreCase) =>
                StringHelpers.FirstNonBlankOr(string.Empty, GetDisplayOverrideValue(value, "title"), value?.WorkAlbum, value?.WorkTitle, FormatParentKeyFallback(row.ParentKey), "Album"),
            "Music" => StringHelpers.FirstNonBlankOr(string.Empty, GetDisplayOverrideValue(value, "title"), value?.AssetTitle, value?.WorkTitle, $"Track {row.Ordinal?.ToString(CultureInfo.InvariantCulture) ?? "?"}"),
            "Comics" when string.Equals(row.WorkKind, "parent", StringComparison.OrdinalIgnoreCase) =>
                StringHelpers.FirstNonBlankOr(string.Empty, GetDisplayOverrideValue(value, "title"), value?.WorkSeries, value?.WorkTitle, FormatParentKeyFallback(row.ParentKey), "Series"),
            "Comics" => StringHelpers.FirstNonBlankOr(string.Empty, GetDisplayOverrideValue(value, "issue_title", "title"), value?.AssetIssueTitle, value?.WorkIssueTitle, value?.AssetTitle, value?.WorkTitle, $"Issue {row.Ordinal?.ToString(CultureInfo.InvariantCulture) ?? "?"}"),
            "Books" or "Audiobooks" when string.Equals(row.WorkKind, "parent", StringComparison.OrdinalIgnoreCase) =>
                StringHelpers.FirstNonBlankOr(string.Empty, GetDisplayOverrideValue(value, "title"), value?.WorkSeries, value?.WorkTitle, FormatParentKeyFallback(row.ParentKey), "Series"),
            _ => StringHelpers.FirstNonBlankOr(string.Empty, GetDisplayOverrideValue(value, "title"), value?.AssetTitle, value?.WorkTitle, "Item"),
        };

    private static string? GetDisplayOverrideValue(NavigatorValueRow? value, params string[] keys)
    {
        if (value is null || string.IsNullOrWhiteSpace(value.WorkDisplayOverridesJson))
        {
            return null;
        }

        try
        {
            var overrides = JsonSerializer.Deserialize<Dictionary<string, string>>(value.WorkDisplayOverridesJson);
            if (overrides is null)
            {
                return null;
            }

            foreach (var key in keys)
            {
                if (overrides.TryGetValue(key, out var overrideValue) && !string.IsNullOrWhiteSpace(overrideValue))
                {
                    return overrideValue.Trim();
                }
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return null;
    }

    private static string? ResolveNavigatorSubtitle(string mediaType, NavigatorTreeRow row, NavigatorValueRow? value, int ownedCount)
    {
        if (mediaType == "TV" && string.Equals(row.WorkKind, "parent", StringComparison.OrdinalIgnoreCase) && row.Depth > 0)
        {
            return ownedCount == 1 ? "1 episode" : $"{ownedCount} episodes";
        }

        if (row.Depth == 0)
        {
            return mediaType switch
            {
                "TV" => BuildDelimitedLabel(StringHelpers.FirstNonBlankOr(string.Empty, value?.WorkYear), StringHelpers.FirstNonBlankOr(string.Empty, value?.WorkNetwork)),
                "Music" => BuildDelimitedLabel(StringHelpers.FirstNonBlankOr(string.Empty, value?.WorkArtist), StringHelpers.FirstNonBlankOr(string.Empty, value?.WorkYear)),
                "Comics" or "Books" or "Audiobooks" => BuildDelimitedLabel(StringHelpers.FirstNonBlankOr(string.Empty, value?.WorkAuthor), StringHelpers.FirstNonBlankOr(string.Empty, value?.WorkYear)),
                _ => value?.WorkYear,
            };
        }

        return mediaType switch
        {
            "TV" => value?.WorkYear,
            "Music" => value?.WorkArtist,
            "Books" or "Audiobooks" => value?.WorkAuthor,
            "Comics" => StringHelpers.FirstNonBlankOr(string.Empty, value?.AssetVolume, value?.WorkYear),
            _ => null,
        };
    }

    private static string? ResolveNavigatorOrdinalLabel(string mediaType, NavigatorTreeRow row, NavigatorValueRow? value)
    {
        var ordinal = ParseNavigatorOrdinal(
            mediaType switch
            {
                "TV" when string.Equals(row.WorkKind, "parent", StringComparison.OrdinalIgnoreCase) => value?.AssetSeasonNumber ?? value?.WorkSeasonNumber,
                "TV" => value?.AssetEpisodeNumber,
                "Music" => value?.AssetTrackNumber,
                "Comics" => value?.AssetIssueNumber ?? value?.AssetSeriesPosition,
                "Books" or "Audiobooks" => value?.AssetSeriesPosition,
                _ => null,
            },
            ToInt(row.Ordinal));

        if (ordinal is null)
        {
            return null;
        }

        return mediaType switch
        {
            "TV" when string.Equals(row.WorkKind, "parent", StringComparison.OrdinalIgnoreCase) => $"Season {ordinal}",
            "TV" => $"Episode {ordinal}",
            "Music" => $"Track {ordinal}",
            "Comics" => $"Issue {ordinal}",
            "Books" or "Audiobooks" => $"Book {ordinal}",
            _ => ordinal.Value.ToString(CultureInfo.InvariantCulture),
        };
    }

    private static string? ResolveCompactNavigatorOrdinalLabel(string mediaType, NavigatorTreeRow row, NavigatorValueRow? value)
    {
        var ordinal = ParseNavigatorOrdinal(
            mediaType switch
            {
                "TV" when string.Equals(row.WorkKind, "parent", StringComparison.OrdinalIgnoreCase) => value?.AssetSeasonNumber ?? value?.WorkSeasonNumber,
                "TV" => value?.AssetEpisodeNumber,
                "Music" => value?.AssetTrackNumber,
                _ => null,
            },
            ToInt(row.Ordinal));

        if (ordinal is null)
        {
            return null;
        }

        return mediaType switch
        {
            "TV" when string.Equals(row.WorkKind, "parent", StringComparison.OrdinalIgnoreCase) => $"S{ordinal.Value:00}",
            "TV" => $"E{ordinal.Value:00}",
            "Music" when ParseNavigatorOrdinal(value?.AssetDiscNumber ?? value?.WorkDiscNumber, null) is { } disc => $"D{disc} T{ordinal.Value:00}",
            "Music" => $"T{ordinal.Value:00}",
            _ => ordinal.Value.ToString(CultureInfo.InvariantCulture),
        };
    }

    private static IReadOnlyList<string> BuildNavigatorTechnicalBadges(string mediaType, NavigatorValueRow? value)
    {
        if (value is null)
        {
            return [];
        }

        var badges = new List<string>();
        if (mediaType == "TV")
        {
            AddIfPresent(badges, FormatResolutionBadge(value.AssetVideoWidth, value.AssetVideoHeight));
            AddIfPresent(badges, StringHelpers.FirstNonBlankOr(string.Empty, value.InspectionContainer, value.AssetContainer, Path.GetExtension(value.AssetFilePath)?.TrimStart('.'), value.AssetFormatLabel)?.ToUpperInvariant());
            if (badges.Count < 2)
            {
                AddIfPresent(badges, value.AssetVideoCodec?.ToUpperInvariant());
            }

            AddIfPresent(badges, FormatFileSizeBadge(StringHelpers.FirstNonBlankOr(string.Empty, value.InspectionFileSize, value.AssetFileSizeBytes)));
        }
        else if (mediaType == "Music")
        {
            AddIfPresent(badges, StringHelpers.FirstNonBlankOr(string.Empty, value.AssetAudioCodec, value.InspectionContainer, value.AssetContainer, Path.GetExtension(value.AssetFilePath)?.TrimStart('.'), value.AssetFormatLabel)?.ToUpperInvariant());
            AddIfPresent(badges, FormatBitrateBadge(value.AssetBitrateKbps));
            if (badges.Count < 2)
            {
                AddIfPresent(badges, FormatSampleRateBadge(value.AssetSampleRate));
            }

            AddIfPresent(badges, FormatFileSizeBadge(StringHelpers.FirstNonBlankOr(string.Empty, value.InspectionFileSize, value.AssetFileSizeBytes)));
        }

        return badges
            .Where(badge => !string.IsNullOrWhiteSpace(badge))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(3)
            .ToList();
    }

    private static void AddIfPresent(List<string> values, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            values.Add(value.Trim());
        }
    }

    private static string? FormatResolutionBadge(string? widthValue, string? heightValue)
    {
        if (!int.TryParse(widthValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var width)
            || !int.TryParse(heightValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var height)
            || width <= 0
            || height <= 0)
        {
            return null;
        }

        return height switch
        {
            >= 2160 => "4K",
            >= 1440 => "1440p",
            >= 1080 => "1080p",
            >= 720 => "720p",
            _ => $"{height}p",
        };
    }

    private static string? FormatFileSizeBadge(string? value)
    {
        if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bytes) || bytes <= 0)
        {
            return null;
        }

        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var size = (double)bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return unit <= 1
            ? $"{size:F0} {units[unit]}"
            : $"{size:F1} {units[unit]}";
    }

    private static string? FormatBitrateBadge(string? value)
    {
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bitrate) || bitrate <= 0)
        {
            return null;
        }

        return $"{bitrate} kbps";
    }

    private static string? FormatSampleRateBadge(string? value)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var sampleRate) || sampleRate <= 0)
        {
            return null;
        }

        var khz = sampleRate >= 1000 ? sampleRate / 1000 : sampleRate;
        return $"{khz:0.#} kHz";
    }

    private static IReadOnlyList<MembershipSuggestionEnvelope> QueryParentSuggestions(
        SqliteConnection conn,
        string mediaType,
        string query,
        string suggestionKind,
        Func<NavigatorValueRow, string> titleSelector,
        Func<NavigatorValueRow, string?> subtitleSelector,
        Func<NavigatorValueRow, bool>? additionalFilter = null)
    {
        var rows = QueryNavigatorParentValues(conn, mediaType);
        return rows
            .Where(row =>
            {
                var title = titleSelector(row);
                return !string.IsNullOrWhiteSpace(title)
                       && (string.IsNullOrWhiteSpace(query) || title.Contains(query, StringComparison.OrdinalIgnoreCase))
                       && (additionalFilter?.Invoke(row) ?? true);
            })
            .OrderBy(row => titleSelector(row), StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .Select(row => new MembershipSuggestionEnvelope(
                row.WorkId,
                "local",
                true,
                suggestionKind,
                titleSelector(row),
                subtitleSelector(row),
                null,
                null,
                null,
                null,
                row.ArtworkId is { } artId
                    ? $"/api/v1/display/artwork/assets/{artId:D}/content?size=s" : null))
            .ToList();
    }

    private static IReadOnlyList<MembershipSuggestionEnvelope> QueryTvShowSuggestions(
        SqliteConnection conn, string query)
    {
        var shows = QueryParentSuggestions(conn, "TV", query, "show",
            row => StringHelpers.FirstNonBlankOr(string.Empty, row.WorkShowName, row.WorkTitle, FormatParentKeyFallback(row.ParentKey)),
            row => StringHelpers.FirstNonBlankOr(string.Empty, row.WorkYear, row.WorkNetwork));
        return shows.Select(show =>
        {
            var tvdbId = MediaEditorNavigationReadRepository.FindTvdbIdFromBridge(conn, show.EntityId, BridgeIdKeys.TvdbId)
                ?? MediaEditorNavigationReadRepository.FindTvdbIdFromCanonicalValue(conn, show.EntityId, BridgeIdKeys.TvdbId);
            return string.IsNullOrWhiteSpace(tvdbId) ? show : show with
            {
                ProviderName = "tvdb",
                ProviderItemId = tvdbId,
                ExternalIdKey = BridgeIdKeys.TvdbId,
                ExternalIdValue = tvdbId,
            };
        }).ToList();
    }

    private static IReadOnlyList<MembershipSuggestionEnvelope> QuerySeasonSuggestions(
        SqliteConnection conn,
        Guid showEntityId,
        string query)
    {
        var rows = MediaEditorNavigationReadRepository.QuerySeasonRows(conn, showEntityId);

        return rows
            .Select(row =>
            {
                var label = $"Season {row.Ordinal?.ToString(CultureInfo.InvariantCulture) ?? "?"}";
                var artworkId = MediaEditorNavigationReadRepository.FindPrimaryArtworkAssetId(conn, row.WorkId);
                return new MembershipSuggestionEnvelope(row.WorkId, "local", true, "season", label,
                    null, null, null, null, null,
                    artworkId is { } artId
                        ? $"/api/v1/display/artwork/assets/{artId:D}/content?size=s" : null);
            })
            .Where(row => string.IsNullOrWhiteSpace(query) || row.Label.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Take(12)
            .ToList();
    }

    private static IReadOnlyList<MembershipSuggestionEnvelope> QueryDistinctTextSuggestions(
        SqliteConnection conn,
        string mediaType,
        string query,
        string titleKey,
        string[] subtitleKeys,
        string suggestionKind)
    {
        var rows = QueryNavigatorParentValues(conn, mediaType);
        IEnumerable<NavigatorValueRow> filtered = rows.Where(row =>
        {
            var value = GetParentSuggestionValue(row, titleKey);
            return !string.IsNullOrWhiteSpace(value)
                   && (string.IsNullOrWhiteSpace(query) || value.Contains(query, StringComparison.OrdinalIgnoreCase));
        });

        return filtered
            .GroupBy(row => GetParentSuggestionValue(row, titleKey)!, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var representative = group.First();
                var subtitle = subtitleKeys
                    .Select(keyName => GetParentSuggestionValue(representative, keyName))
                    .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
                return new MembershipSuggestionEnvelope(representative.WorkId, "local", true, suggestionKind, group.Key, subtitle, null, null, null, null);
            })
            .OrderBy(row => row.Label, StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .ToList();
    }

    private static async Task<IReadOnlyList<MembershipSuggestionEnvelope>> BuildRetailMembershipSuggestionsAsync(
        string mediaType,
        string field,
        string query,
        string? parentValue,
        ISearchService searchService,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        if (mediaType == "TV" && field != "show")
        {
            return [];
        }

        if (mediaType == "Music" && field != "album")
        {
            return [];
        }

        if (mediaType == "Comics" && field != "series")
        {
            return [];
        }

        var searchFields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (mediaType == "Music" && !string.IsNullOrWhiteSpace(parentValue))
        {
            searchFields["artist"] = parentValue.Trim();
        }

        if (mediaType == "Comics")
        {
            // Comic Vine exposes a run as a volume. Request its volume strategy
            // explicitly so an issue-level retail result cannot be offered as a
            // series target for this issue.
            searchFields["series"] = query;
            searchFields["container_search"] = "true";
        }

        var result = await searchService.SearchRetailAsync(
            new SearchRetailRequest(
                Query: query,
                MediaType: mediaType,
                MaxCandidates: 8,
                SearchFields: searchFields.Count == 0 ? null : searchFields),
            ct);

        return result.Candidates
            .Where(candidate => !string.IsNullOrWhiteSpace(candidate.Title))
            .Where(candidate => mediaType != "TV"
                || string.Equals(candidate.ProviderName, "tvdb", StringComparison.OrdinalIgnoreCase))
            .Select(candidate =>
            {
                var (externalIdKey, externalIdValue) = ResolveRetailExternalId(candidate);
                var subtitle = mediaType switch
                {
                    "TV" => BuildDelimitedLabel(candidate.Year, candidate.Description),
                    "Music" => BuildDelimitedLabel(candidate.Author, candidate.Year, candidate.ProviderName),
                    "Comics" => BuildDelimitedLabel(candidate.Author, candidate.Year, candidate.ProviderName),
                    _ => BuildDelimitedLabel(candidate.Author, candidate.Year),
                };

                return new MembershipSuggestionEnvelope(
                    EntityId: null,
                    Source: "retail",
                    LocalExisting: false,
                    Kind: mediaType switch
                    {
                        "TV" => "show",
                        "Music" => "album",
                        "Comics" => "series",
                        _ => "series",
                    },
                    Label: candidate.Title,
                    Subtitle: subtitle,
                    ProviderName: candidate.ProviderName,
                    ProviderItemId: candidate.ProviderItemId,
                    ExternalIdKey: externalIdKey,
                    ExternalIdValue: externalIdValue,
                    ImageUrl: candidate.CoverUrl);
            })
            .Take(8)
            .ToList();
    }

    private static (string? Key, string? Value) ResolveRetailExternalId(RetailCandidate candidate)
    {
        if (!string.IsNullOrWhiteSpace(candidate.ProviderItemId))
        {
            if (string.Equals(candidate.ProviderName, "tvdb", StringComparison.OrdinalIgnoreCase))
            {
                return (BridgeIdKeys.TvdbId, candidate.ProviderItemId);
            }
            if (string.Equals(candidate.ProviderName, "tmdb", StringComparison.OrdinalIgnoreCase))
            {
                return (BridgeIdKeys.TmdbId, candidate.ProviderItemId);
            }

            if (string.Equals(candidate.ProviderName, "musicbrainz", StringComparison.OrdinalIgnoreCase))
            {
                return (BridgeIdKeys.MusicBrainzReleaseGroupId, candidate.ProviderItemId);
            }

            if (string.Equals(candidate.ProviderName, "apple_music", StringComparison.OrdinalIgnoreCase))
            {
                return (BridgeIdKeys.AppleMusicCollectionId, candidate.ProviderItemId);
            }

            if (string.Equals(candidate.ProviderName, "comicvine", StringComparison.OrdinalIgnoreCase))
            {
                return (BridgeIdKeys.ComicVineVolumeId, candidate.ProviderItemId);
            }
        }

        return (null, null);
    }
}
