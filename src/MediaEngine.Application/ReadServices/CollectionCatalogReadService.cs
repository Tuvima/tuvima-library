using System.Globalization;
using MediaEngine.Application.Artwork;
using MediaEngine.Application.Collections;
using MediaEngine.Application.Display;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Collections;
using MediaEngine.Domain;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.ReadServices;

namespace MediaEngine.Application.ReadServices;

public sealed record CollectionItemReadResult(bool Found, bool Forbidden, List<CollectionItemDto> Items);

/// <summary>One page of a collection's items for a paired app, with the number of items the profile may see in all.</summary>
public sealed record CollectionItemPageResult(bool Found, bool Forbidden, int TotalCount, List<CollectionItemDto> Items, bool IsPlaylist = false);

public sealed class CollectionCatalogReadService(
    ICollectionRepository collectionRepo,
    ISeriesManifestRepository manifestRepo,
    IPersonRepository personRepo,
    IArtworkPaletteService artworkPaletteService,
    ICollectionMediaLookupReadService mediaLookupReadService,
    IDatabaseConnection db,
    ILogger<CollectionCatalogReadService> logger,
    TimeProvider? timeProvider = null,
    ICollectionListRepository? listRepo = null,
    IPlaylistRepository? playlistRepo = null)
{
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;

    /// <summary>Today's date on this machine: the day the seasonal windows and the daily random sample are read against.</summary>
    private DateOnly Today => DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);

    /// <summary>
    /// The authored collections and playlists the profile can see. <paramref name="isAdministrator"/> decides what each one says the
    /// caller may do with it (<c>CanEdit</c>, <c>CanShare</c>): an administrator manages everything they manage, anyone else only
    /// what they own (Collections and lists D19).
    /// </summary>
    public async Task<List<ManagedCollectionDto>> GetManagedAsync(
        Profile? activeProfile,
        CancellationToken ct = default,
        IReadOnlySet<Guid>? allowedWorkIds = null,
        bool isAdministrator = false)
    {
        var collections = (await collectionRepo.GetManagedCollectionsAsync(ct).ConfigureAwait(false))
            .Where(collection => collection.IsEnabled
                && CollectionAccessPolicy.CanAccess(collection, activeProfile))
            .ToList();
        var materializedCounts = await collectionRepo.GetCollectionItemCountsAsync(
            collections
                .Where(collection => collection.Resolution != CollectionResolution.Query)
                .Select(collection => collection.Id),
            ct).ConfigureAwait(false);

        // The profile's own pins and the summed song lengths of the hand-picked lists, each read once for the whole list.
        IReadOnlySet<Guid> pinnedIds = playlistRepo is null || activeProfile is null
            ? new HashSet<Guid>()
            : await playlistRepo.GetPinnedCollectionIdsAsync(activeProfile.Id, ct).ConfigureAwait(false);
        IReadOnlyDictionary<Guid, double> totalDurations = playlistRepo is null
            ? new Dictionary<Guid, double>()
            : await playlistRepo.GetTotalDurationSecondsAsync(
                collections
                    .Where(collection => collection.Resolution != CollectionResolution.Query)
                    .Select(collection => collection.Id)
                    .ToList(),
                ct).ConfigureAwait(false);

        var results = new List<ManagedCollectionDto>(collections.Count);
        foreach (var collection in collections)
        {
            if (!HasSupportedRuleDefinition(collection))
            {
                logger.LogWarning(
                    "Skipping collection {CollectionId} ({CollectionName}) because its rule definition is unsupported.",
                    collection.Id,
                    collection.DisplayName);
                continue;
            }

            var collectionWorkIds = allowedWorkIds is null
                ? []
                : (await GetCollectionWorkIdsAsync(collection, ct, activeProfile?.Id).ConfigureAwait(false))
                    .Where(allowedWorkIds.Contains)
                    .Distinct()
                    .ToList();
            var count = allowedWorkIds is not null
                ? collectionWorkIds.Count
                : collection.Resolution == CollectionResolution.Query
                    ? (await GetCollectionWorkIdsAsync(collection, ct, activeProfile?.Id).ConfigureAwait(false)).Count
                    : GetManagedCollectionItemCount(collection, materializedCounts, []);
            results.Add(ManagedCollectionMapper.FromDomain(
                collection,
                CollectionOptionsPolicy.CapCount(collection, count),
                activeProfile,
                isAdministrator,
                today: Today,
                isPinned: playlistRepo is null || activeProfile is null ? null : pinnedIds.Contains(collection.Id),
                totalDurationSeconds: totalDurations.TryGetValue(collection.Id, out var seconds) ? seconds : null));
        }

        return results;
    }

    public Task<IReadOnlyList<Guid>> GetDisplayWorkIdsAsync(
        IEnumerable<Guid> sourceWorkIds,
        CancellationToken ct = default) =>
        GetCollectionCatalogDisplayWorkIdsAsync(sourceWorkIds, ct);

    public async Task<Guid> ResolveMembershipWorkIdAsync(Guid sourceWorkId, CancellationToken ct = default)
    {
        // A song is a playlist member as itself. Collapsing it to its album would put an album (which no profile "sees" as a work of
        // its own) into the playlist and the Engine would refuse the song as outside the caller's libraries.
        using (var conn = db.CreateConnection())
        {
            var isSong = await CollectionCatalogReadRepository.CountSongsAsync(conn, sourceWorkId, ct).ConfigureAwait(false);
            if (isSong > 0)
            {
                return sourceWorkId;
            }
        }

        var displayIds = await GetCollectionCatalogDisplayWorkIdsAsync([sourceWorkId], ct).ConfigureAwait(false);
        return displayIds.Count == 0 ? sourceWorkId : displayIds[0];
    }

    public async Task<List<CollectionManagementCatalogDto>> GetCatalogAsync(
        Profile? activeProfile,
        CancellationToken ct = default,
        IReadOnlySet<Guid>? allowedWorkIds = null,
        bool listSingleFilmSeries = false,
        bool includeHidden = false)
    {
        var preferences = await new MediaEngine.Storage.CollectionPresentationRepository(db).ReadAsync(ct);
        var collections = await GetAccessibleCollectionsAsync(activeProfile, ct).ConfigureAwait(false);
        var allowedMemberIds = await ExpandAllowedMembersAsync(allowedWorkIds, ct).ConfigureAwait(false);
        var candidates = new List<CollectionManagementCatalogCandidate>();
        var today = Today;
        // Where each list collection came from (the source line on its tile). Read once for the whole page.
        // Which works the profile can open, found once for the whole page. Asking per collection ran the same
        // ownership walk hundreds of times, which made the catalog grow faster than the library (5.4 s at 4,000 works).
        var ownedWorkIds = await LoadOwnedWorkIdsWithAncestorsAsync(ct).ConfigureAwait(false);
        var listSources = listRepo is null
            ? new Dictionary<Guid, CollectionListSource>()
            : (await listRepo.GetAllSourcesAsync(ct).ConfigureAwait(false)).ToDictionary(source => source.CollectionId);
        foreach (var collection in collections)
        {
            // Outside its seasonal window a collection is left out of the Collections page and the lanes; the
            // editor's list (GetManagedAsync) still has it, with a "Hidden until" note.
            if (!CollectionOptionsPolicy.IsInSeason(collection, today))
            {
                continue;
            }

            if (!HasSupportedRuleDefinition(collection))
            {
                logger.LogWarning(
                    "Skipping collection {CollectionId} ({CollectionName}) because its rule definition is unsupported.",
                    collection.Id,
                    collection.DisplayName);
                continue;
            }

            var classification = ClassifyCollectionForCatalog(collection);
            var sourceWorkIds = await GetCollectionCatalogSourceWorkIdsAsync(collection, collections, ct, activeProfile?.Id).ConfigureAwait(false);
            // Only members the profile may see count; TV, comic and music members are then collapsed to their display
            // root, so an owned episode keeps its show tile, but a restricted episode never lends its show to the count.
            if (allowedMemberIds is not null)
            {
                sourceWorkIds = sourceWorkIds.Where(allowedMemberIds.Contains).ToList();
            }

            var workIds = await GetOwnedCollectionCatalogDisplayWorkIdsAsync(sourceWorkIds, ct, ownedWorkIds).ConfigureAwait(false);
            if (allowedMemberIds is not null)
            {
                // A series parent expands to every book or film below it; only the ones the profile may see stay.
                workIds = workIds.Where(allowedMemberIds.Contains).ToList();
            }

            // "At most N" and random order decide which members the collection shows today, so the tile's count
            // and artwork agree with the collection's own page; a minimum the person chose then hides a short one.
            workIds = CollectionOptionsPolicy.Arrange(collection, workIds, id => id, today).ToList();
            if (!CollectionOptionsPolicy.MeetsMinimum(collection, workIds.Count, CollectionSurface.CollectionsPage))
            {
                continue;
            }

            var itemCount = workIds.Count;
            var mediaCounts = await GetCollectionMediaCountsAsync(workIds, ct).ConfigureAwait(false);
            var hasKnownSeriesManifest = await HasKnownSeriesManifestAsync(collection, ct).ConfigureAwait(false);
            if (!ShouldIncludeInManagementCatalog(
                    collection,
                    classification,
                    mediaCounts,
                    hasKnownSeriesManifest,
                    collections,
                    listSingleFilmSeries))
            {
                continue;
            }

            candidates.Add(new CollectionManagementCatalogCandidate(
                collection,
                classification,
                GetCollectionCatalogAggregation(collection, collections),
                workIds,
                itemCount,
                mediaCounts));
        }

        var dtos = new List<CollectionManagementCatalogDto>();
        foreach (var group in candidates.GroupBy(candidate => candidate.Grouping?.Key ?? candidate.Collection.Id.ToString("D"), StringComparer.OrdinalIgnoreCase))
        {
            var entries = group.ToList();
            if (!ShouldIncludeCatalogGroup(entries))
            {
                continue;
            }

            var representative = SelectCatalogRepresentative(entries);
            var workIds = entries
                .SelectMany(entry => entry.WorkIds)
                .Distinct()
                .ToList();
            var mediaCounts = await GetCollectionMediaCountsAsync(workIds, ct).ConfigureAwait(false);
            if (IsGeneratedTvShowContainer(representative.Collection, mediaCounts))
            {
                continue;
            }

            var artworkItems = await GetCollectionArtworkItemsAsync(workIds, 12, allowedMemberIds, ct).ConfigureAwait(false);
            var person = await ResolveCatalogPersonAsync(
                entries.Select(entry => entry.Collection),
                ct).ConfigureAwait(false);
            var artworkPalette = await artworkPaletteService.GeneratePaletteAsync(
                artworkItems
                    .Select(item => new ArtworkPaletteSource
                    {
                        Id = item.WorkId.ToString("D"),
                        ImageUrl = item.CoverUrl ?? string.Empty,
                        LocalPath = item.LocalImagePath,
                        MediaType = TryParseMediaType(item.MediaType),
                        Shape = TryParseArtworkShape(item.ArtworkShape),
                    })
                    .ToList(),
                new ArtworkPaletteOptions
                {
                    StableSeed = representative.Collection.Id.ToString("D"),
                    MaxImagesToAnalyze = 5,
                },
                ct).ConfigureAwait(false);

            // A rollup may choose a different representative after a scan. Persist against the relationship.
            var key = representative.Grouping?.Key is { } relationship
                ? $"rollup:{relationship}" : $"collection:{representative.Collection.Id:D}";
            var choice = preferences.GetValueOrDefault(key);
            if (choice?.Hidden == true && !includeHidden)
            {
                continue;
            }

            var sourceName = entries.Count > 1 ? representative.Grouping?.Label ?? representative.Collection.DisplayName : representative.Collection.DisplayName;
            var dto = ManagedCollectionMapper.ToCatalog(
                representative.Collection,
                workIds.Count,
                activeProfile,
                representative.Classification,
                mediaCounts,
                artworkItems,
                artworkPalette,
                choice?.DisplayName ?? sourceName,
                person,
                groupType: ClassifyGroupType(
                    representative.Collection,
                    representative.Classification,
                    mediaCounts,
                    entries.Count > 1 || IsBroadRollupKey(representative.Grouping?.Key)),
                universeQid: ResolveUniverseQid(representative.Collection),
                sourceInfo: BuildSourceInfo(representative.Collection, collections, listSources, activeProfile));
            dto.PresentationKey = key;
            dto.Hidden = choice?.Hidden == true;
            dto.SourceName = sourceName;
            dtos.Add(dto);
        }

        return dtos
            .OrderBy(dto => dto.Family == "System" ? 0 : dto.Family == "Global" ? 1 : dto.Family == "User" ? 2 : 3)
            .ThenByDescending(dto => dto.IsFeatured)
            .ThenBy(dto => dto.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<Dictionary<Guid, MediaEngine.Storage.CollectionPresentationRepository.Choice>> GetPresentationChoicesAsync(
        Profile? profile, CancellationToken ct)
    {
        var choices = await new MediaEngine.Storage.CollectionPresentationRepository(db).ReadAsync(ct);
        var result = new Dictionary<Guid, MediaEngine.Storage.CollectionPresentationRepository.Choice>();
        if (choices.Count == 0)
        {
            return result;
        }

        var visible = await GetAccessibleCollectionsAsync(profile, ct);
        foreach (var collection in visible)
        {
            var key = GetCollectionCatalogAggregation(collection, visible)?.Key is { } relationship
                ? $"rollup:{relationship}" : $"collection:{collection.Id:D}";
            if (choices.TryGetValue(key, out var choice))
            {
                result[collection.Id] = choice;
            }
        }
        return result;
    }

    public async Task<string?> GetDisplayNameOverrideAsync(Guid id, Profile? profile, CancellationToken ct)
    {
        var choices = await new MediaEngine.Storage.CollectionPresentationRepository(db).ReadAsync(ct);
        if (choices.Count == 0)
        {
            return null;
        }

        var visible = await GetAccessibleCollectionsAsync(profile, ct);
        var collection = visible.FirstOrDefault(c => c.Id == id);
        if (collection is null)
        {
            return null;
        }

        var key = GetCollectionCatalogAggregation(collection, visible)?.Key is { } relationship
            ? $"rollup:{relationship}" : $"collection:{id:D}";
        return choices.GetValueOrDefault(key)?.DisplayName;
    }

    public async Task<CollectionManagementCatalogDto?> GetSummaryAsync(
        Guid collectionId,
        Profile? activeProfile,
        CancellationToken ct = default,
        IReadOnlySet<Guid>? allowedWorkIds = null)
    {
        var catalog = await GetCatalogAsync(activeProfile, ct, allowedWorkIds, listSingleFilmSeries: true).ConfigureAwait(false);
        return catalog.FirstOrDefault(collection => collection.Id == collectionId);
    }

    public async Task<CollectionItemReadResult> GetItemsAsync(
        Guid collectionId,
        Profile? activeProfile,
        int limit,
        CancellationToken ct = default,
        IReadOnlySet<Guid>? allowedWorkIds = null)
    {
        var collection = await collectionRepo.GetByIdAsync(collectionId, ct).ConfigureAwait(false);
        if (collection is null)
        {
            return new CollectionItemReadResult(false, false, []);
        }

        if (!CollectionAccessPolicy.CanAccess(collection, activeProfile))
        {
            return new CollectionItemReadResult(true, true, []);
        }

        var take = Math.Max(1, limit);
        var allowedMemberIds = await ExpandAllowedMembersAsync(allowedWorkIds, ct).ConfigureAwait(false);
        var dtos = await ResolveRootItemsAsync(collection, activeProfile, allowedMemberIds, take, ct).ConfigureAwait(false);
        dtos = dtos.Take(take).ToList();

        return new CollectionItemReadResult(true, false, dtos);
    }

    /// <summary>The most items of one collection a paged read looks at.</summary>
    public const int MaxPagedItems = 5000;

    /// <summary>
    /// One page of a collection's items for a paired app. The collection must be one the catalogue would list for the
    /// profile (enabled, openable by the profile, a supported rule), or one of the profile's own playlists; anything else is
    /// reported as forbidden so the caller answers it like an unknown collection. The ordered ids are resolved once and only the
    /// page's items are then looked up, except for generated series, whose order comes from the lookup itself and are
    /// resolved whole. Returns up to <paramref name="limit"/> + 1 items so the caller can tell whether more follow.
    /// </summary>
    public async Task<CollectionItemPageResult> GetItemPageAsync(
        Guid collectionId,
        Profile? activeProfile,
        int offset,
        int limit,
        IReadOnlySet<Guid> allowedWorkIds,
        CancellationToken ct = default)
    {
        var collection = await collectionRepo.GetByIdAsync(collectionId, ct).ConfigureAwait(false);
        if (collection is null)
        {
            return new CollectionItemPageResult(false, false, 0, []);
        }

        // A playlist is read for its owner only: the paired profile's own list, the same rule as the playlist list route. The
        // Collections catalogue never lists one, so every other collection keeps its catalogue rules (a season window applies).
        // The older Smart and PlaylistFolder types are playlists the list route never returns, so they are not served here.
        var isPlaylist = IsServedPlaylist(collection);
        if (!collection.IsEnabled
            || !CollectionAccessPolicy.CanAccess(collection, activeProfile)
            || !HasSupportedRuleDefinition(collection)
            || (IsPlaylistCatalogCollection(collection) && !isPlaylist)
            || (isPlaylist && (activeProfile is null || collection.ProfileId != activeProfile.Id))
            || (!isPlaylist && !CollectionOptionsPolicy.IsInSeason(collection, Today)))
        {
            return new CollectionItemPageResult(true, true, 0, [], isPlaylist);
        }

        var take = limit + 1;
        var allowedMemberIds = await ExpandAllowedMembersAsync(allowedWorkIds, ct).ConfigureAwait(false);
        if (collection.PositionsJson is not null || PairFormats(collection))
        {
            var arranged = await ResolveRootItemsAsync(collection, activeProfile, allowedMemberIds, MaxPagedItems, ct).ConfigureAwait(false);
            return new CollectionItemPageResult(true, false, arranged.Count, arranged.Skip(offset).Take(take).ToList(), isPlaylist);
        }

        var rootMembers = await GetRootMembersAsync(collection, activeProfile, allowedMemberIds, MaxPagedItems, ct).ConfigureAwait(false);
        if (rootMembers.RootIds is not { } rootIds)
        {
            // Hand-picked: the members are already owned, allowed and unique per root, so only the page is looked up.
            var page = await mediaLookupReadService.ResolveItemsAsync(
                collection.Id, rootMembers.Items.Skip(offset).Take(take).ToList(), ct, allowedMemberIds, isPlaylist).ConfigureAwait(false);
            return new CollectionItemPageResult(true, false, rootMembers.Items.Count, await WithSongDetailsAsync(page, isPlaylist, offset, ct).ConfigureAwait(false), isPlaylist);
        }

        if (!rootMembers.PreserveOrder)
        {
            // The order of a generated series comes from the lookup itself, so the whole set is resolved.
            var all = await ResolveCollectionWorkIdsToItemsAsync(
                collection.Id, rootIds.Take(MaxPagedItems).ToList(), preserveRequestedOrder: false, UsesSeriesOrdering(collection), allowedMemberIds, ct).ConfigureAwait(false);
            return new CollectionItemPageResult(true, false, all.Count, await WithSongDetailsAsync(all.Skip(offset).Take(take).ToList(), isPlaylist, offset, ct).ConfigureAwait(false), isPlaylist);
        }

        var queryIds = rootIds.Take(MaxPagedItems).ToList();
        var resolved = await ResolveCollectionWorkIdsToItemsAsync(
            collection.Id, queryIds.Skip(offset).Take(take).ToList(), preserveRequestedOrder: true, UsesSeriesOrdering(collection), allowedMemberIds, ct).ConfigureAwait(false);
        // The lookup numbers items from zero within the ids it was given; keep the position within the whole list.
        foreach (var item in resolved)
        {
            item.SortOrder += offset;
        }

        return new CollectionItemPageResult(true, false, queryIds.Count, await WithSongDetailsAsync(resolved, isPlaylist, offset, ct).ConfigureAwait(false), isPlaylist);
    }

    /// <summary>
    /// Whether the id is a playlist the list route returns (type Playlist, hand-made or smart). The item route asks first so a
    /// playlist page can use its own default and largest page size: a long playlist has to be paged through in a few reads.
    /// </summary>
    public async Task<bool> IsPlaylistAsync(Guid collectionId, CancellationToken ct = default) =>
        await collectionRepo.GetByIdAsync(collectionId, ct).ConfigureAwait(false) is { } collection
        && IsServedPlaylist(collection);

    // The Dashboard's Listen page (and so the paired-app list route) lists the Playlist type only; a smart playlist is a
    // Playlist whose members come from a rule. The older Smart and PlaylistFolder types are never listed, so never served.
    private static bool IsServedPlaylist(Collection collection) => collection.CollectionType is CollectionType.Playlist;

    /// <summary>
    /// What a phone needs to play a song from a playlist page and show its row: the album and the stored length, read the way
    /// the Dashboard's Listen catalogue reads them (the song's own value, then its album's, then its file's). Only a playlist's
    /// items are filled; any other collection's items keep their shape. A value that is not there stays out of the answer.
    /// A playlist page is also numbered here: <c>sort_order</c> is the item's position in the whole visible list, counted from
    /// zero (<paramref name="offset"/> plus its place on the page), whatever the stored numbers are (a saved playlist counts
    /// from one, and an item the profile may not see leaves a gap). A row that stands for a whole album or show (a smart
    /// playlist shows songs as their album) has no single file or length, so it carries neither.
    /// </summary>
    private async Task<List<CollectionItemDto>> WithSongDetailsAsync(List<CollectionItemDto> items, bool isPlaylist, int offset, CancellationToken ct)
    {
        if (!isPlaylist)
        {
            // The file address is a playlist song's own field: another collection's item is opened from its details page.
            foreach (var item in items)
            {
                item.AssetId = null;
            }

            return items;
        }

        if (items.Count == 0)
        {
            return items;
        }

        var entityIds = items
            .SelectMany(item => item.AssetId is { } assetId ? new[] { item.WorkId, assetId } : new[] { item.WorkId })
            .Distinct()
            .ToList();
        var values = new List<SongValueRow>();
        var parents = new Dictionary<Guid, Guid>();
        var containers = new HashSet<Guid>();
        using var conn = db.CreateConnection();
        foreach (var chunk in entityIds.Chunk(MaxSqlIdsPerQuery))
        {
            values.AddRange(await CollectionCatalogReadRepository.QuerySongValuesAsync(conn, chunk, ct).ConfigureAwait(false));
            foreach (var row in await CollectionCatalogReadRepository.QuerySongParentsAsync(conn, chunk, ct).ConfigureAwait(false))
            {
                if (row.ParentWorkId is { } parentId)
                {
                    parents[row.WorkId] = parentId;
                }

                if (string.Equals(row.WorkKind, "parent", StringComparison.OrdinalIgnoreCase))
                {
                    containers.Add(row.WorkId);
                }
            }
        }

        // The album work's own value is read too: a song often keeps the album name only on its album.
        var missingParents = parents.Values.Where(parent => !entityIds.Contains(parent)).Distinct().ToList();
        foreach (var chunk in missingParents.Chunk(MaxSqlIdsPerQuery))
        {
            values.AddRange(await CollectionCatalogReadRepository.QueryAlbumValuesAsync(conn, chunk, ct).ConfigureAwait(false));
        }

        var byEntity = values.ToLookup(row => row.EntityId);
        string? ValueOf(Guid? entity, params string[] keys) => entity is null
            ? null
            : byEntity[entity.Value]
                .Where(row => keys.Contains(row.Key) && !string.IsNullOrWhiteSpace(row.Value))
                .OrderBy(row => Array.IndexOf(keys, row.Key))
                .Select(row => row.Value!.Trim())
                .FirstOrDefault();
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            item.SortOrder = offset + index;
            Guid? albumWork = parents.TryGetValue(item.WorkId, out var parent) ? parent : null;
            if (containers.Contains(item.WorkId))
            {
                // The lookup's representative file of a whole album or show is an arbitrary track, so none is sent.
                item.AssetId = null;
                item.Album = ValueOf(item.WorkId, "album");
                item.DurationSeconds = null;
                continue;
            }

            item.Album = ValueOf(item.WorkId, "album") ?? ValueOf(albumWork, "album") ?? ValueOf(item.AssetId, "album");
            var length = ValueOf(item.WorkId, "duration_sec", "duration_seconds") ?? ValueOf(item.AssetId, "duration_sec", "duration_seconds");
            item.DurationSeconds = double.TryParse(length, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds > 0
                ? seconds
                : null;
        }

        return items;
    }

    private static bool PairFormats(Collection collection) =>
        collection.CollectionType is CollectionType.Custom or CollectionType.Smart
        && collection.Resolution == CollectionResolution.Query && !string.IsNullOrWhiteSpace(collection.RuleJson);

    /// <summary>
    /// The one read behind every collection item list: members the caller may see resolve to their display roots (a
    /// show, a comic series or an album rather than each episode, issue or track) and are listed once each in the
    /// collection's order. A restricted member never lends its root to the list. The catalogue count uses the same
    /// member authorisation and root resolution for TV, comic and music members, so those counts and lists agree; a
    /// series of books counts each owned book in the catalogue but is listed as its one series tile, and the
    /// catalogue also counts members of nested child collections that a hand-picked list does not hold.
    /// </summary>
    private async Task<List<CollectionItemDto>> ResolveRootItemsAsync(
        Collection collection,
        Profile? activeProfile,
        IReadOnlySet<Guid>? allowedMemberIds,
        int take,
        CancellationToken ct)
    {
        // Apply positions before taking the preview so a title moved from the end can lead the first page.
        if (collection.PositionsJson is not null || PairFormats(collection))
        {
            take = Math.Max(take, MaxPagedItems);
        }

        var rootMembers = await GetRootMembersAsync(collection, activeProfile, allowedMemberIds, take, ct).ConfigureAwait(false);
        var resolved = rootMembers.RootIds is { } rootIds
            ? await ResolveCollectionWorkIdsToItemsAsync(
                collection.Id,
                rootMembers.PreserveOrder ? rootIds.Take(take).ToList() : rootIds,
                rootMembers.PreserveOrder,
                UsesSeriesOrdering(collection),
                allowedMemberIds,
                ct).ConfigureAwait(false)
            : await mediaLookupReadService.ResolveItemsAsync(
                collection.Id, rootMembers.Items.Take(take).ToList(), ct, allowedMemberIds, IsPlaylistCatalogCollection(collection)).ConfigureAwait(false);

        if (collection.PositionsJson is null && !PairFormats(collection))
        {
            return resolved;
        }

        var saved = collection.PositionsJson is { } json ? System.Text.Json.JsonSerializer.Deserialize<Guid[][]>(json) : null;
        var byId = resolved.DistinctBy(item => item.WorkId).ToDictionary(item => item.WorkId);
        Dictionary<Guid, string?> identities = [];
        if (PairFormats(collection))
        {
            using var connection = db.CreateConnection();
            identities = CollectionCatalogReadRepository.FormatIdentities(connection,
                byId.Values.Where(i => TryParseMediaType(i.MediaType) is MediaType.Books or MediaType.Audiobooks).Select(i => i.WorkId), ct);
        }
        var positions = CollectionPositions.ArrangeFormats(resolved.OrderBy(item => item.SortOrder)
            .Select(item => (item.WorkId, identities.GetValueOrDefault(item.WorkId), item.MediaType)), saved);
        var ordered = new List<CollectionItemDto>();
        for (var index = 0; index < positions.Count; index++)
        {
            foreach (var workId in positions[index])
            {
                var item = byId[workId];
                item.CollectionPosition = index + 1;
                item.SortOrder = ordered.Count;
                ordered.Add(item);
            }
        }
        return ordered;
    }

    private sealed record CollectionRootMembers(
        IReadOnlyList<Guid>? RootIds,
        bool PreserveOrder,
        IReadOnlyList<CollectionItem> Items);

    /// <summary>
    /// The members a collection lists, before they are looked up. Generated and rule-built collections give their
    /// display root ids (owned, unique, in member order). A hand-picked collection gives one item row per root (the
    /// first), so each keeps its own id and position and a page can be looked up without the rest. In every case a
    /// member is checked for ownership and for the caller's authorisation as itself, before it is collapsed to a root.
    /// </summary>
    private async Task<CollectionRootMembers> GetRootMembersAsync(
        Collection collection,
        Profile? activeProfile,
        IReadOnlySet<Guid>? allowedMemberIds,
        int take,
        CancellationToken ct)
    {
        if (IsGeneratedSeriesCollection(collection))
        {
            var sourceIds = await GetAggregatedCollectionWorkIdsAsync(collection.Id, activeProfile, ct).ConfigureAwait(false);
            var rootIds = await CollapseToOwnedRootsAsync(sourceIds, allowedMemberIds, ct).ConfigureAwait(false);
            return new CollectionRootMembers(rootIds, PreserveOrder: false, []);
        }

        if (collection.Resolution == CollectionResolution.Materialized)
        {
            IReadOnlyList<CollectionItem> items = await collectionRepo.GetCollectionItemsAsync(
                collection.Id,
                Math.Max(take, MaxPagedItems),
                ct).ConfigureAwait(false);
            var members = items
                .Where(item => allowedMemberIds is null || allowedMemberIds.Contains(item.WorkId))
                .ToList();
            var ownedIds = await GetOwnedSourceWorkIdsAsync(members.Select(item => item.WorkId), ct).ConfigureAwait(false);
            members = members.Where(item => ownedIds.Contains(item.WorkId)).ToList();
            var foldedRoots = await GetFoldedItemRootsAsync(members.Select(item => item.WorkId), IsPlaylistCatalogCollection(collection), ct).ConfigureAwait(false);
            var seenRoots = new HashSet<Guid>();
            var onePerRoot = members
                .Where(item => seenRoots.Add(foldedRoots.GetValueOrDefault(item.WorkId, item.WorkId)))
                .ToList();
            return new CollectionRootMembers(
                null,
                PreserveOrder: true,
                CollectionOptionsPolicy.Arrange(collection, onePerRoot, item => item.WorkId, Today));
        }

        var queryIds = await GetCollectionWorkIdsAsync(collection, ct, activeProfile?.Id).ConfigureAwait(false);
        var queryRootIds = await CollapseToOwnedRootsAsync(queryIds, allowedMemberIds, ct).ConfigureAwait(false);
        return new CollectionRootMembers(
            CollectionOptionsPolicy.Arrange(collection, queryRootIds, id => id, Today),
            PreserveOrder: true,
            []);
    }

    /// <summary>Keeps the members the caller may see, then collapses them to owned, unique display roots in order.</summary>
    private async Task<List<Guid>> CollapseToOwnedRootsAsync(
        IEnumerable<Guid> sourceWorkIds,
        IReadOnlySet<Guid>? allowedMemberIds,
        CancellationToken ct)
    {
        var members = sourceWorkIds
            .Distinct()
            .Where(workId => allowedMemberIds is null || allowedMemberIds.Contains(workId))
            .ToList();
        return (await GetOwnedCollectionCatalogDisplayWorkIdsAsync(members, ct).ConfigureAwait(false))
            .Distinct()
            .Where(workId => allowedMemberIds is null || allowedMemberIds.Contains(workId))
            .ToList();
    }

    /// <summary>
    /// A member is authorised when the work is itself in the caller's projection, or is a show, season, comic series,
    /// album or book series that holds a work in it. The projection lists episodes, issues, tracks and books but never
    /// their parents, and a restricted sibling does not become authorised just because another child of the same parent
    /// is. The same set also limits the display ids a member expands to, because a book or movie series parent expands
    /// to every owned work below it, not to a root.
    /// </summary>
    private async Task<IReadOnlySet<Guid>?> ExpandAllowedMembersAsync(
        IReadOnlySet<Guid>? allowedWorkIds,
        CancellationToken ct)
    {
        if (allowedWorkIds is null)
        {
            return null;
        }

        var expanded = new HashSet<Guid>(allowedWorkIds);
        if (allowedWorkIds.Count == 0)
        {
            return expanded;
        }

        using var conn = db.CreateConnection();
        foreach (var chunk in allowedWorkIds.Chunk(MaxSqlIdsPerQuery))
        {
            var rows = await CollectionCatalogReadRepository.QueryWorksWithAncestorsAsync(conn, chunk, ct).ConfigureAwait(false);
            expanded.UnionWith(rows.Select(row => row.WorkId));
        }

        return expanded;
    }

    /// <summary>
    /// Maps hand-picked members to the root the media lookup folds them into: any child to its parent or grandparent,
    /// and a nested parent to its top. Keep in step with the <c>display_work</c> rule in
    /// <c>CollectionMediaLookupReadService.ResolveItemsAsync</c>.
    /// </summary>
    private async Task<Dictionary<Guid, Guid>> GetFoldedItemRootsAsync(
        IEnumerable<Guid> workIds,
        bool songsAreMembers,
        CancellationToken ct)
    {
        var ids = workIds.Distinct().ToList();
        var roots = new Dictionary<Guid, Guid>();
        if (ids.Count == 0)
        {
            return roots;
        }

        using var conn = db.CreateConnection();
        foreach (var chunk in ids.Chunk(MaxSqlIdsPerQuery))
        {
            var rows = await CollectionCatalogReadRepository.QueryFoldedRootsAsync(conn, chunk, songsAreMembers, ct).ConfigureAwait(false);
            foreach (var row in rows)
            {
                roots[row.SourceWorkId ?? row.WorkId] = row.WorkId;
            }
        }

        return roots;
    }

    /// <summary>
    /// The members that are owned: the work itself or something below it has a visible file, including a file that
    /// covers it together with other works (the combined episode file), exactly as the display projection counts it.
    /// </summary>
    private async Task<HashSet<Guid>> GetOwnedSourceWorkIdsAsync(
        IEnumerable<Guid> workIds,
        CancellationToken ct)
    {
        var ids = workIds.Distinct().ToList();
        var owned = new HashSet<Guid>();
        if (ids.Count == 0)
        {
            return owned;
        }

        using var conn = db.CreateConnection();
        foreach (var chunk in ids.Chunk(MaxSqlIdsPerQuery))
        {
            var rows = await CollectionCatalogReadRepository.QueryOwnedRootsAsync(conn, chunk, ct).ConfigureAwait(false);
            owned.UnionWith(rows.Select(row => row.WorkId));
        }

        return owned;
    }

    /// <summary>
    /// Every work that is, or has below it, a visible, Ready, non-Vault owned file: the same answer
    /// <see cref="GetOwnedSourceWorkIdsAsync"/> gives per id, for the whole library in two statements.
    /// </summary>
    private async Task<HashSet<Guid>> LoadOwnedWorkIdsWithAncestorsAsync(CancellationToken ct)
    {
        using var conn = db.CreateConnection();
        var ownedLeaves = await CollectionCatalogReadRepository.QueryOwnedLeafWorkIdsAsync(conn, ct).ConfigureAwait(false);
        var parents = await CollectionCatalogReadRepository.QueryWorkParentsAsync(conn, ct).ConfigureAwait(false);

        var owned = new HashSet<Guid>();
        foreach (var leaf in ownedLeaves)
        {
            // Walk up until a work already marked: its ancestors are marked too.
            for (Guid? current = leaf; current is { } id && owned.Add(id); current = parents.TryGetValue(id, out var parent) ? parent : null)
            {
            }
        }

        return owned;
    }

    /// <summary>The most ids sent to the data store in one statement, well under its parameter limit.</summary>
    private const int MaxSqlIdsPerQuery = 5000;

    private async Task<List<Collection>> GetAccessibleCollectionsAsync(Profile? activeProfile, CancellationToken ct)
    {
        var collections = await collectionRepo.GetAllAsync(ct).ConfigureAwait(false);
        return collections
            .Where(collection => collection.IsEnabled
                && CollectionAccessPolicy.CanAccess(collection, activeProfile))
            .ToList();
    }

    private static int GetManagedCollectionItemCount(
        Collection collection,
        IReadOnlyDictionary<Guid, int> curatedCountByCollection,
        IReadOnlyList<Guid> workIds)
    {
        if (collection.Resolution != CollectionResolution.Query
            && curatedCountByCollection.TryGetValue(collection.Id, out var count))
        {
            return Math.Max(count, workIds.Count);
        }

        return workIds.Count;
    }

    /// <summary>
    /// How a curated collection fills up and where it came from, for the source line on its tile (Collections and lists spec 4g).
    /// A list's counts and unmatched titles are left off for a Kids profile: what a list holds that the library does not is not theirs to see.
    /// </summary>
    internal static CollectionCatalogSourceInfo BuildSourceInfo(
        Collection collection,
        IReadOnlyList<Collection> accessibleCollections,
        IReadOnlyDictionary<Guid, CollectionListSource> listSources,
        Profile? activeProfile)
    {
        if (collection.CollectionType == CollectionType.Set)
        {
            return new CollectionCatalogSourceInfo(
                CollectionFillKinds.Set,
                ChildCollectionCount: accessibleCollections.Count(candidate => candidate.ParentCollectionId == collection.Id));
        }

        if (listSources.TryGetValue(collection.Id, out var source))
        {
            return new CollectionCatalogSourceInfo(
                CollectionFillKinds.List,
                activeProfile?.IsKidsProfile == true
                    ? null
                    : new CollectionCatalogListSourceDto
                    {
                        SourceKind = source.SourceKind,
                        SourceLabel = source.SourceLabel,
                        LastRefreshedAt = source.LastRefreshedAt,
                        Refresh = source.Refresh,
                        EntryCount = source.EntryCount,
                        OwnedCount = source.MatchedCount,
                        UnmatchedCount = source.UnmatchedCount,
                    });
        }

        if (!CollectionAccessPolicy.IsManagedCollectionType(collection.CollectionType)
            || collection.CollectionType is CollectionType.Playlist or CollectionType.PlaylistFolder)
        {
            return new CollectionCatalogSourceInfo(CollectionFillKinds.Automatic);
        }

        if (collection.ParentCollectionId is { } parentId
            && accessibleCollections.FirstOrDefault(candidate => candidate.Id == parentId && candidate.CollectionType == CollectionType.Set) is { } set)
        {
            return new CollectionCatalogSourceInfo(CollectionFillKinds.Pack, SetId: set.Id, SetName: set.DisplayName);
        }

        // The catalog reads collections without their resolution, so a collection is "hand-picked" when it is marked manual and has no
        // rule definition, and "rules" otherwise.
        return new CollectionCatalogSourceInfo(
            collection.MembershipMode == ContainerMembershipMode.Manual && string.IsNullOrWhiteSpace(collection.RuleJson)
                ? CollectionFillKinds.HandPicked
                : CollectionFillKinds.Rules);
    }

    private static CollectionCatalogClassification ClassifyCollectionForCatalog(Collection collection)
    {
        var systemKey = GetSystemCollectionKey(collection);
        if (systemKey is not null)
        {
            return new CollectionCatalogClassification("System", CollectionTypeNames.System, systemKey, true, SystemLaneForKey(systemKey));
        }

        var family = collection.Scope == CollectionScope.Library
            ? "Global"
            : "User";
        return new CollectionCatalogClassification(
            family,
            collection.CollectionType.ToStorageValue(),
            null,
            false);
    }

    private static string? GetSystemCollectionKey(Collection collection)
    {
        var normalizedName = (collection.DisplayName ?? string.Empty).Trim();
        if (normalizedName.Length == 0)
        {
            return null;
        }

        return collection.CollectionType == CollectionType.System
            ? normalizedName.ToLowerInvariant().Replace(' ', '-')
            : null;
    }

    private static string? SystemLaneForKey(string systemKey) => systemKey switch
    {
        "favorites" or "listening-queue" => "Listen",
        "watchlist" or "currently-watching" => "Watch",
        "reading-list" => "Read",
        _ => null,
    };

    private async Task<bool> HasKnownSeriesManifestAsync(Collection collection, CancellationToken ct)
    {
        if (!IsGeneratedSeriesCollection(collection))
        {
            return false;
        }

        var manifest = await manifestRepo.GetViewByCollectionIdAsync(collection.Id, ct).ConfigureAwait(false);
        return manifest?.TotalCount > 1;
    }

    private static bool ShouldIncludeInManagementCatalog(
        Collection collection,
        CollectionCatalogClassification classification,
        CollectionMediaCounts mediaCounts,
        bool hasKnownSeriesManifest,
        IReadOnlyList<Collection> accessibleCollections,
        bool listSingleFilmSeries)
    {
        if (IsPlaylistCatalogCollection(collection))
        {
            return false;
        }

        // A set is one tile that opens a page listing its collections, whatever it holds in all.
        if (collection.CollectionType == CollectionType.Set)
        {
            return true;
        }

        if (classification.IsSystem || string.Equals(classification.Family, "User", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (CollectionAccessPolicy.IsManagedCollectionType(collection.CollectionType))
        {
            return true;
        }

        var generatedAggregation = IsGeneratedSeriesCollection(collection)
            ? GetCollectionCatalogAggregation(collection, accessibleCollections)
            : null;
        if (IsGeneratedSeriesCollection(collection) && generatedAggregation is null)
        {
            return false;
        }

        // A film Series stays hidden until two of its films are owned: the single film shows on its own, whatever the
        // Series says it contains (decision 228A). Other kinds keep showing a Series whose manifest lists several.
        // Opening one by its own link (the summary read) still works; only the lists leave it out.
        if (!listSingleFilmSeries
            && IsGeneratedSeriesCollection(collection)
            && collection.CollectionType != CollectionType.Universe
            && collection.ParentCollectionId is null
            && mediaCounts.TotalCount > 0
            && mediaCounts.MovieCount == mediaCounts.TotalCount
            && mediaCounts.TotalCount < 2)
        {
            return false;
        }

        if (generatedAggregation?.Key.StartsWith("parent:", StringComparison.OrdinalIgnoreCase) == true)
        {
            return mediaCounts.TotalCount > 0;
        }

        return mediaCounts.TotalCount >= 2 || hasKnownSeriesManifest;
    }

    private static bool IsPlaylistCatalogCollection(Collection collection)
        => collection.CollectionType is CollectionType.Playlist
            or CollectionType.PlaylistFolder
            or CollectionType.Smart;

    private static CollectionManagementCatalogCandidate SelectCatalogRepresentative(
        IReadOnlyList<CollectionManagementCatalogCandidate> entries)
        => entries
            .OrderByDescending(entry => entry.MediaCounts.TotalCount)
            .ThenByDescending(entry => entry.ItemCount)
            .ThenBy(entry => entry.Collection.DisplayName, StringComparer.OrdinalIgnoreCase)
            .First();

    private async Task<CollectionCatalogPersonDto?> ResolveCatalogPersonAsync(
        IEnumerable<Collection> collections,
        CancellationToken ct)
    {
        var references = collections
            .SelectMany(GetCatalogPersonReferences)
            .DistinctBy(reference => $"{reference.LookupKind}:{reference.LookupValue}", StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (references.Count == 0)
        {
            return null;
        }

        var peopleByQid = (await personRepo.FindByQidsAsync(
                references
                    .Where(reference => string.Equals(reference.LookupKind, "qid", StringComparison.OrdinalIgnoreCase))
                    .Select(reference => reference.LookupValue),
                ct).ConfigureAwait(false))
            .Where(person => !string.IsNullOrWhiteSpace(person.WikidataQid))
            .ToDictionary(person => person.WikidataQid!, StringComparer.OrdinalIgnoreCase);
        var peopleByName = (await personRepo.FindByNamesAsync(
                references
                    .Where(reference => !string.Equals(reference.LookupKind, "qid", StringComparison.OrdinalIgnoreCase))
                    .Select(reference => reference.LookupValue),
                ct).ConfigureAwait(false))
            .ToDictionary(person => person.Name, StringComparer.OrdinalIgnoreCase);

        var resolved = new List<(Person Person, CatalogPersonReference Reference)>();
        foreach (var reference in references)
        {
            var person = string.Equals(reference.LookupKind, "qid", StringComparison.OrdinalIgnoreCase)
                ? peopleByQid.GetValueOrDefault(reference.LookupValue)
                : peopleByName.GetValueOrDefault(reference.LookupValue);
            if (person is null)
            {
                return null;
            }

            resolved.Add((person, reference));
        }

        var people = resolved
            .Select(result => result.Person)
            .DistinctBy(person => person.Id)
            .ToList();
        if (people.Count != 1)
        {
            return null;
        }

        var selected = people[0];
        var roles = resolved
            .Select(result => result.Reference.Role)
            .Concat(selected.Roles)
            .Where(role => !string.IsNullOrWhiteSpace(role))
            .Select(role => NormalizePersonRole(role!))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new CollectionCatalogPersonDto
        {
            Id = selected.Id,
            Name = selected.Name,
            HeadshotUrl = ApiImageUrls.BuildPersonHeadshotUrl(
                selected.Id,
                selected.LocalHeadshotPath,
                selected.HeadshotUrl),
            Roles = roles,
        };
    }

    private static IEnumerable<CatalogPersonReference> GetCatalogPersonReferences(Collection collection)
    {
        var foundExplicitReference = false;
        foreach (var rule in CollectionRuleEvaluator.ParseDefinition(collection.RuleJson).AllConditions)
        {
            var field = rule.Field.Trim().ToLowerInvariant();
            if (!IsExactPersonRule(rule, field))
            {
                continue;
            }

            var values = rule.GetEffectiveValues()
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (values.Count != 1)
            {
                continue;
            }

            foundExplicitReference = true;
            yield return field == "person_qid"
                ? new CatalogPersonReference("qid", values[0], null)
                : new CatalogPersonReference("name", values[0], PersonRoleForRuleField(field));
        }

        if (!foundExplicitReference
            && !string.IsNullOrWhiteSpace(collection.DisplayName)
            && TryGetPersonCollectionRole(collection.CollectionType.ToStorageValue(), out var collectionRole))
        {
            var personName = RemoveCollectionSuffix(collection.DisplayName);
            if (!string.IsNullOrWhiteSpace(personName))
            {
                yield return new CatalogPersonReference("name", personName, collectionRole);
            }
        }
    }

    private static bool IsExactPersonRule(CollectionRulePredicate rule, string field)
        => (string.Equals(rule.Op, "eq", StringComparison.OrdinalIgnoreCase)
            || string.Equals(rule.Op, "in", StringComparison.OrdinalIgnoreCase))
            && (field == "person_qid" || PersonRoleForRuleField(field) is not null);

    private static string? PersonRoleForRuleField(string field) => field switch
    {
        "author" => "Author",
        "artist" => "Artist",
        "director" => "Director",
        "actor" => "Actor",
        "narrator" => "Narrator",
        "composer" => "Composer",
        "illustrator" => "Illustrator",
        "performer" => "Performer",
        "creator" => "Creator",
        "writer" => "Writer",
        _ => null,
    };

    private static bool TryGetPersonCollectionRole(string collectionType, out string? role)
    {
        role = collectionType.Trim().ToLowerInvariant() switch
        {
            "author" => "Author",
            "artist" => "Artist",
            "director" => "Director",
            "actor" => "Actor",
            "narrator" => "Narrator",
            "composer" => "Composer",
            "illustrator" => "Illustrator",
            "performer" => "Performer",
            "creator" => "Creator",
            "writer" => "Writer",
            "person" => null,
            _ => string.Empty,
        };
        return role != string.Empty;
    }

    private static string RemoveCollectionSuffix(string name)
    {
        const string suffix = " collection";
        var trimmed = name.Trim();
        return trimmed.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            ? trimmed[..^suffix.Length].Trim()
            : trimmed;
    }

    private static string NormalizePersonRole(string role)
    {
        var trimmed = role.Trim();
        return trimmed.Length == 0
            ? trimmed
            : char.ToUpperInvariant(trimmed[0]) + trimmed[1..];
    }

    private sealed record CatalogPersonReference(string LookupKind, string LookupValue, string? Role);

    private static CollectionCatalogAggregation? GetCollectionCatalogAggregation(
        Collection collection,
        IReadOnlyList<Collection>? accessibleCollections = null)
    {
        if (!IsGeneratedSeriesCollection(collection))
        {
            return null;
        }

        // Broad, trusted relationships must win over a lane-local parent or series.
        // For example, Batman comics and Batman films commonly meet through a
        // shared based_on identity even though each lane also has its own series
        // hierarchy. Choosing the hierarchy first split that cross-media rollup.
        if (TryGetRelationshipAggregation(collection, "fictional_universe", out var aggregation)
            || TryGetRelationshipAggregation(collection, "franchise", out aggregation)
            || TryGetRelationshipAggregation(collection, "based_on", out aggregation))
        {
            return aggregation;
        }

        if (accessibleCollections is not null
            && TryGetStructuralParentAggregation(collection, accessibleCollections, out var structuralAggregation))
        {
            return structuralAggregation;
        }

        return TryGetRelationshipAggregation(collection, "series", out aggregation)
            ? aggregation
            : null;
    }

    private static bool TryGetStructuralParentAggregation(
        Collection collection,
        IReadOnlyList<Collection> accessibleCollections,
        out CollectionCatalogAggregation aggregation)
    {
        var byId = accessibleCollections.ToDictionary(candidate => candidate.Id);
        var root = collection;
        var visited = new HashSet<Guid>();
        while (root.ParentCollectionId is Guid parentId
               && visited.Add(root.Id)
               && byId.TryGetValue(parentId, out var parent)
               && IsGeneratedSeriesCollection(parent))
        {
            root = parent;
        }

        var hasGeneratedChildren = accessibleCollections.Any(candidate =>
            candidate.ParentCollectionId == root.Id
            && IsGeneratedSeriesCollection(candidate));
        if (!hasGeneratedChildren)
        {
            aggregation = default!;
            return false;
        }

        aggregation = new CollectionCatalogAggregation(
            $"parent:{root.Id:D}",
            root.DisplayName);
        return true;
    }

    private static bool ShouldIncludeCatalogGroup(IReadOnlyList<CollectionManagementCatalogCandidate> entries)
    {
        var generatedEntries = entries
            .Where(entry => IsGeneratedSeriesCollection(entry.Collection))
            .ToList();

        if (generatedEntries.Count == 0)
        {
            return true;
        }

        var generatedCollectionCount = generatedEntries
            .Where(entry => entry.Collection.Works.Count > 0)
            .Select(entry => entry.Collection.Id)
            .Distinct()
            .Count();
        if (generatedCollectionCount >= 2)
        {
            return true;
        }

        // A single structural series can still be a truthful cross-media
        // collection when the library owns at least two distinct titles across
        // lanes (for example, Harry Potter books plus an audiobook edition).
        return generatedEntries.Any(entry =>
            entry.MediaCounts.IsCrossMedia
            && CountDistinctOwnedTitles(entry) >= 2);
    }

    private static int CountDistinctOwnedTitles(CollectionManagementCatalogCandidate entry)
    {
        var ownedWorkIds = entry.WorkIds.ToHashSet();
        return CollectionResponseFormatting.CountDistinctWorkTitles(
            entry.Collection.Works.Where(work => ownedWorkIds.Contains(work.Id)));
    }

    private static bool TryGetRelationshipAggregation(
        Collection collection,
        string relationshipType,
        out CollectionCatalogAggregation aggregation)
    {
        var relationship = collection.Relationships
            .FirstOrDefault(candidate => string.Equals(candidate.RelType, relationshipType, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(candidate.RelQid));
        if (relationship is null)
        {
            aggregation = default!;
            return false;
        }

        aggregation = new CollectionCatalogAggregation(
            $"{relationshipType}:{NormalizeCatalogQid(relationship.RelQid)}",
            StringHelpers.FirstNonBlank(relationship.RelLabel, collection.DisplayName));
        return true;
    }

    private static string NormalizeCatalogQid(string qid)
    {
        var value = qid.Contains('/') ? qid.Split('/')[^1] : qid;
        if (value.Contains("::", StringComparison.Ordinal))
        {
            value = value.Split("::", 2)[0];
        }

        return value.Trim();
    }

    private static string? ToNullableText(object? value) =>
        value switch
        {
            null => null,
            string text when string.IsNullOrWhiteSpace(text) => null,
            string text => text,
            byte[] bytes => System.Text.Encoding.UTF8.GetString(bytes),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture),
        };

    // A key such as "parent:...", "franchise:Q..." or "fictional_universe:Q..." joins several shelves; a bare "series:" key does not.
    private static bool IsBroadRollupKey(string? key) =>
        key is not null && !key.StartsWith("series:", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Names the group the way people see it: a TV show is a show, a book or movie sequence is a series, a rollup
    /// across shelves or a rule-built group is a collection, and a hand-picked or system list is a list.
    /// </summary>
    private static string ClassifyGroupType(
        Collection collection,
        CollectionCatalogClassification classification,
        CollectionMediaCounts mediaCounts,
        bool isBroadRollup)
    {
        if (classification.IsSystem)
        {
            return CollectionGroupTypes.List;
        }

        if (CollectionAccessPolicy.IsManagedCollectionType(collection.CollectionType))
        {
            return collection.CollectionType is CollectionType.Playlist or CollectionType.PlaylistFolder
                   || collection.MembershipMode == ContainerMembershipMode.Manual
                ? CollectionGroupTypes.List
                : CollectionGroupTypes.Collection;
        }

        if (!IsGeneratedSeriesCollection(collection))
        {
            return CollectionGroupTypes.Collection;
        }

        if (isBroadRollup || collection.CollectionType == CollectionType.Universe)
        {
            return CollectionGroupTypes.Collection;
        }

        return mediaCounts.TvCount > 0 && mediaCounts.TvCount == mediaCounts.TotalCount
            ? CollectionGroupTypes.Show
            : CollectionGroupTypes.Series;
    }

    // A root Universe with a well-formed Wikidata QID: the same identity /api/v1/universe/{qid} resolves. Everything
    // else (series, shows, lists, malformed QIDs) has none. The native routes confirm the profile can open it.
    private static string? ResolveUniverseQid(Collection collection) =>
        collection.CollectionType == CollectionType.Universe && collection.ParentCollectionId is null
            ? UniverseClientReadService.NormalizeQid(collection.WikidataQid)
            : null;

    private static bool IsGeneratedSeriesCollection(Collection collection)
        => collection.CollectionType is CollectionType.Universe
            or CollectionType.Series
            or CollectionType.ContentGroup;

    private static bool IsGeneratedTvShowContainer(Collection collection, CollectionMediaCounts mediaCounts)
        => IsGeneratedSeriesCollection(collection)
            && mediaCounts.TvCount > 0
            && mediaCounts.WatchCount == mediaCounts.TvCount
            && mediaCounts.ListenCount == 0
            && mediaCounts.ReadCount == 0
            && mediaCounts.OtherCount == 0;

    private async Task<CollectionMediaCounts> GetCollectionMediaCountsAsync(
        IReadOnlyList<Guid> workIds,
        CancellationToken ct)
    {
        if (workIds.Count == 0)
        {
            return new CollectionMediaCounts(0, 0, 0, 0);
        }

        using var conn = db.CreateConnection();
        var rows = new List<CollectionMediaMetadataRow>();
        foreach (var chunk in workIds.Chunk(MaxSqlIdsPerQuery))
        {
            rows.AddRange(await CollectionCatalogReadRepository.QueryMediaMetadataAsync(conn, chunk, ct).ConfigureAwait(false));
        }

        var watch = 0;
        var listen = 0;
        var read = 0;
        var other = 0;
        var tv = 0;
        var movies = 0;
        var books = 0;
        var comics = 0;
        var music = 0;
        var audiobooks = 0;
        var years = new List<int>();
        foreach (var row in rows)
        {
            if (string.Equals(row.MediaType, "TV", StringComparison.OrdinalIgnoreCase))
            {
                tv++;
            }
            else if (string.Equals(row.MediaType, "Movies", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(row.MediaType, "Movie", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(row.MediaType, "Video", StringComparison.OrdinalIgnoreCase))
            {
                movies++;
            }
            else if (string.Equals(row.MediaType, "Audiobooks", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(row.MediaType, "Audiobook", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(row.MediaType, "M4B", StringComparison.OrdinalIgnoreCase))
            {
                audiobooks++;
            }
            else if (string.Equals(row.MediaType, "Music", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(row.MediaType, "Song", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(row.MediaType, "Album", StringComparison.OrdinalIgnoreCase))
            {
                music++;
            }
            else if (string.Equals(row.MediaType, "Comics", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(row.MediaType, "Comic", StringComparison.OrdinalIgnoreCase))
            {
                comics++;
            }
            else if (string.Equals(row.MediaType, "Books", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(row.MediaType, "Book", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(row.MediaType, "EPUB", StringComparison.OrdinalIgnoreCase))
            {
                books++;
            }

            if (IsWatchMediaType(row.MediaType))
            {
                watch++;
            }
            else if (IsListenMediaType(row.MediaType))
            {
                listen++;
            }
            else if (IsReadMediaType(row.MediaType))
            {
                read++;
            }
            else
            {
                other++;
            }

            if (ParseCatalogYear(row.Year) is { } year)
            {
                years.Add(year);
            }
        }

        return new CollectionMediaCounts(
            watch,
            listen,
            read,
            other,
            tv,
            movies,
            books,
            comics,
            music,
            audiobooks,
            years.Count > 0 ? years.Min() : null,
            years.Count > 0 ? years.Max() : null);
    }

    private static int? ParseCatalogYear(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        var prefixLength = Math.Min(4, trimmed.Length);
        return int.TryParse(trimmed.AsSpan(0, prefixLength), NumberStyles.None, CultureInfo.InvariantCulture, out var year)
               && year is >= 1000 and <= 9999
            ? year
            : null;
    }

    private async Task<IReadOnlyList<Guid>> GetCollectionWorkIdsAsync(Collection collection, CancellationToken ct, Guid? viewerProfileId = null)
    {
        if (collection.Resolution == CollectionResolution.Query
            && !string.IsNullOrWhiteSpace(collection.RuleJson))
        {
            var definition = CollectionRuleEvaluator.ParseDefinition(collection.RuleJson);
            if (definition.AllConditions.Count == 0)
            {
                return [];
            }

            var evaluator = new CollectionRuleEvaluator(db);
            return evaluator.Evaluate(
                definition,
                collection.SortField,
                collection.SortDirection.ToStorageValue(),
                0,
                secondarySortField: collection.SecondarySortField,
                secondarySortDirection: collection.SecondarySortDirection?.ToStorageValue(),
                viewerProfileId: viewerProfileId);
        }

        var items = await collectionRepo.GetCollectionItemsAsync(collection.Id, 5000, ct).ConfigureAwait(false);
        if (items.Count > 0)
        {
            return items.Select(item => item.WorkId).Distinct().ToList();
        }

        var collectionWithWorks = await collectionRepo.GetCollectionWithWorksAsync(collection.Id, ct).ConfigureAwait(false);
        return collectionWithWorks?.Works.Select(work => work.Id).Distinct().ToList() ?? [];
    }

    private async Task<IReadOnlyList<Guid>> GetAggregatedCollectionWorkIdsAsync(
        Guid collectionId,
        Profile? activeProfile,
        CancellationToken ct)
    {
        // Grouping uses relationships and ancestry. Loading every work and its canonical values here
        // made opening a single generated collection proportional to the size of the entire library.
        var accessibleCollections = (await collectionRepo.GetMembershipDefinitionsAsync(ct).ConfigureAwait(false))
            .Where(collection => collection.IsEnabled && CollectionAccessPolicy.CanAccess(collection, activeProfile))
            .ToList();
        var target = accessibleCollections.FirstOrDefault(collection => collection.Id == collectionId);
        if (target is null)
        {
            return [];
        }

        var targetGrouping = GetCollectionCatalogAggregation(target, accessibleCollections);
        var siblingCollections = targetGrouping is null
            ? new List<Collection> { target }
            : accessibleCollections
                .Where(collection => IsGeneratedSeriesCollection(collection)
                    && string.Equals(
                        GetCollectionCatalogAggregation(collection, accessibleCollections)?.Key,
                        targetGrouping.Key,
                        StringComparison.OrdinalIgnoreCase))
                // Preserve the requested collection's own positions before folding in siblings.
                // Collections created together can share a timestamp, so creation order alone is insufficient.
                .OrderByDescending(collection => collection.Id == target.Id)
                .ToList();

        var workIds = new List<Guid>();
        foreach (var collection in ExpandWithChildCollections(siblingCollections, accessibleCollections))
        {
            workIds.AddRange(await GetCollectionWorkIdsAsync(collection, ct, activeProfile?.Id).ConfigureAwait(false));
        }

        return workIds;
    }

    private async Task<IReadOnlyList<Guid>> GetCollectionCatalogSourceWorkIdsAsync(
        Collection collection,
        IReadOnlyList<Collection> accessibleCollections,
        CancellationToken ct,
        Guid? viewerProfileId = null)
    {
        var workIds = new List<Guid>();
        foreach (var sourceCollection in ExpandWithChildCollections([collection], accessibleCollections))
        {
            workIds.AddRange(await GetCollectionWorkIdsAsync(sourceCollection, ct, viewerProfileId).ConfigureAwait(false));
        }

        return workIds.Distinct().ToList();
    }

    private static IReadOnlyList<Collection> ExpandWithChildCollections(
        IReadOnlyList<Collection> collections,
        IReadOnlyList<Collection> accessibleCollections)
    {
        var result = new List<Collection>();
        var queue = new Queue<Collection>(collections);
        var seen = new HashSet<Guid>();
        while (queue.Count > 0)
        {
            var collection = queue.Dequeue();
            if (!seen.Add(collection.Id))
            {
                continue;
            }

            result.Add(collection);
            foreach (var child in accessibleCollections.Where(candidate => candidate.ParentCollectionId == collection.Id))
            {
                queue.Enqueue(child);
            }
        }

        return result;
    }

    private async Task<IReadOnlyList<Guid>> GetCollectionCatalogDisplayWorkIdsAsync(
        IEnumerable<Guid> sourceWorkIds,
        CancellationToken ct)
    {
        var workIds = sourceWorkIds.Distinct().ToList();
        if (workIds.Count == 0)
        {
            return [];
        }

        // The ids go in as one JSON list. A detail page of a show, album or series passes every work the profile may see,
        // and binding them one parameter each took about 0.4 s at 4,000 works (B29).
        using var conn = db.CreateConnection();
        var rows = await CollectionCatalogReadRepository.QueryDisplayRootsAsync(conn, workIds, ct).ConfigureAwait(false);

        var rowsBySource = rows
            .GroupBy(row => row.SourceWorkId ?? row.WorkId)
            .ToDictionary(group => group.Key, group => group.Select(row => row.WorkId).ToList());
        return workIds
            .SelectMany(workId => rowsBySource.GetValueOrDefault(workId) ?? [])
            .Distinct()
            .ToList();
    }

    private async Task<IReadOnlyList<Guid>> GetOwnedCollectionCatalogDisplayWorkIdsAsync(
        IEnumerable<Guid> sourceWorkIds,
        CancellationToken ct,
        IReadOnlySet<Guid>? knownOwned = null)
    {
        var displayWorkIds = await GetCollectionCatalogDisplayWorkIdsAsync(sourceWorkIds, ct).ConfigureAwait(false);
        if (displayWorkIds.Count == 0)
        {
            return [];
        }

        IReadOnlySet<Guid> ownedIds = knownOwned ?? await GetOwnedSourceWorkIdsAsync(displayWorkIds, ct).ConfigureAwait(false);
        return displayWorkIds.Where(ownedIds.Contains).ToList();
    }

    /// <summary>
    /// The Series ordering (manifest ordinal, the work's own decimal position, date, title, with "Also in this world"
    /// last) applies to a Series shelf only. A generated Universe list keeps the order it always had.
    /// </summary>
    private static bool UsesSeriesOrdering(Collection collection)
        => collection.CollectionType is CollectionType.ContentGroup or CollectionType.Series;

    /// <param name="workIds">Display root ids that are already owned and allowed; they are not expanded again.</param>
    /// <param name="seriesOrdering">True for a Series shelf; false keeps a generated Universe list in its previous order.</param>
    /// <param name="allowedMemberIds">Limits the file that stands in for each root; null leaves every work eligible.</param>
    private async Task<List<CollectionItemDto>> ResolveCollectionWorkIdsToItemsAsync(
        Guid collectionId,
        IReadOnlyList<Guid> workIds,
        bool preserveRequestedOrder,
        bool seriesOrdering,
        IReadOnlySet<Guid>? allowedMemberIds,
        CancellationToken ct)
    {
        var displayWorkIds = workIds.Distinct().ToList();
        if (displayWorkIds.Count == 0)
        {
            return [];
        }

        using var conn = db.CreateConnection();
        var rows = new List<GeneratedCollectionItemRow>();
        foreach (var chunk in displayWorkIds.Chunk(MaxSqlIdsPerQuery))
        {
            rows.AddRange(await CollectionCatalogReadRepository.QueryGeneratedItemsAsync(conn, collectionId, chunk, allowedMemberIds, ct).ConfigureAwait(false));
        }

        var requestedPosition = displayWorkIds
            .Select((workId, index) => (workId, index))
            .ToDictionary(entry => entry.workId, entry => entry.index);
        List<GeneratedCollectionItemRow> selectedRows;
        if (seriesOrdering)
        {
            // One row per work: the manifest row that is not an expansion of a collection, then the strongest scope.
            selectedRows = rows
                .GroupBy(row => row.WorkId)
                .Select(group => group
                    .OrderBy(row => row.IsExpandedFromCollection)
                    .ThenBy(row => SeriesPlacementRule.ScopeRank(row.MembershipScope))
                    .First())
                .OrderBy(row => requestedPosition.GetValueOrDefault(row.WorkId, int.MaxValue))
                .ToList();

            // A generated Series list uses the one Series ordering (manifest ordinal, the work's own decimal position,
            // publication date, title) with "Also in this world" members after the Series run; an explicit list keeps
            // the order it was given. The sort is stable, so equal members keep the order they were requested in.
            if (!preserveRequestedOrder)
            {
                selectedRows = SeriesOrdering.Order(selectedRows, row => row.ToOrderInput());
            }
        }
        else
        {
            // A generated Universe list is outside the Series ordering: whole-number position, then the order the
            // collection holds its members in, exactly as before.
            var legacyRows = rows
                .GroupBy(row => row.WorkId)
                .Select(group => group.OrderBy(row => row.LegacySortOrder).ThenBy(row => row.Title, StringComparer.OrdinalIgnoreCase).First());
            selectedRows = (preserveRequestedOrder
                    ? legacyRows.OrderBy(row => requestedPosition.GetValueOrDefault(row.WorkId, int.MaxValue))
                    : legacyRows.OrderBy(row => row.LegacySortOrder).ThenBy(row => requestedPosition.GetValueOrDefault(row.WorkId, int.MaxValue)))
                .ToList();
        }

        return selectedRows
            .Select((row, index) => new CollectionItemDto
            {
                Id = DeterministicCollectionItemId(collectionId, row.WorkId),
                WorkId = row.WorkId,
                Title = row.Title,
                Creator = ToNullableText(row.Creator),
                MediaType = row.MediaType,
                CoverUrl = ResolveCollectionItemCoverUrl(row),
                SortOrder = seriesOrdering || preserveRequestedOrder ? index : row.LegacySortOrder,
                DetailRoute = BuildCollectionItemDetailRoute(row),
                AssetId = row.MediaAssetId,
                MembershipScope = string.IsNullOrWhiteSpace(row.MembershipScope)
                    ? SeriesMembershipScopeNames.MainSequence
                    : row.MembershipScope,
                PositionLabel = seriesOrdering ? row.ToPositionLabel() : null,
            }).ToList();
    }

    private static string? ResolveCollectionItemCoverUrl(GeneratedCollectionItemRow row)
    {
        if (!string.IsNullOrWhiteSpace(row.CoverUrl))
        {
            return row.CoverUrl;
        }

        var isTvParent = string.Equals(row.WorkKind, "parent", StringComparison.OrdinalIgnoreCase)
            && row.MediaType.Contains("TV", StringComparison.OrdinalIgnoreCase);
        return !isTvParent && row.MediaAssetId is { } assetId
            ? $"/stream/{assetId:D}/cover"
            : null;
    }

    private static bool HasSupportedRuleDefinition(Collection collection)
    {
        if (string.IsNullOrWhiteSpace(collection.RuleJson))
        {
            return true;
        }

        try
        {
            _ = CollectionRuleEvaluator.ParseDefinition(collection.RuleJson);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string BuildCollectionItemDetailRoute(GeneratedCollectionItemRow row)
    {
        var mediaType = row.MediaType.Trim();
        var isParent = string.Equals(row.WorkKind, "parent", StringComparison.OrdinalIgnoreCase);
        if (mediaType.Contains("TV", StringComparison.OrdinalIgnoreCase))
        {
            return $"/details/tvshow/{row.WorkId:D}?context=watch";
        }

        if (isParent
            && row.StructuralCollectionId.HasValue
            && mediaType.Contains("comic", StringComparison.OrdinalIgnoreCase))
        {
            return $"/details/comicseries/{row.StructuralCollectionId.Value:D}?context=comics";
        }

        var context = IsWatchMediaType(mediaType)
            ? "watch"
            : IsListenMediaType(mediaType)
                ? "listen"
                : "read";
        return $"/details/work/{row.WorkId:D}?context={context}";
    }

    /// <summary>
    /// Intentionally NOT migrated to <see cref="MediaEngine.Domain.Services.Hashing.DeterministicGuid(string)"/>.
    /// That helper hashes a UTF-8 encoded string; this method hashes the raw concatenated
    /// GUID bytes of <paramref name="collectionId"/> and <paramref name="workId"/> directly.
    /// The two are different algorithms that produce different output for the same logical
    /// inputs, and this method's output is persisted/compared as a stored identifier, so
    /// switching it would change previously generated IDs.
    /// </summary>
    private static Guid DeterministicCollectionItemId(Guid collectionId, Guid workId)
    {
        var bytes = collectionId.ToByteArray().Concat(workId.ToByteArray()).ToArray();
        return new Guid(System.Security.Cryptography.MD5.HashData(bytes));
    }

    private async Task<IReadOnlyList<CollectionArtworkItemDto>> GetCollectionArtworkItemsAsync(
        IReadOnlyList<Guid> displayWorkIds,
        int limit,
        IReadOnlySet<Guid>? allowedMemberIds,
        CancellationToken ct)
    {
        // The ids are already owned and allowed display roots; expanding them again would bring back restricted children.
        var workIds = displayWorkIds
            .Distinct()
            .Take(Math.Clamp(limit, 1, 8))
            .ToList();
        if (workIds.Count == 0)
        {
            return [];
        }

        using var conn = db.CreateConnection();
        var rows = await CollectionCatalogReadRepository.QueryArtworkItemsAsync(conn, workIds, allowedMemberIds, ct).ConfigureAwait(false);

        var rowById = rows
            .GroupBy(row => row.WorkId)
            .ToDictionary(grouping => grouping.Key, grouping => grouping.First());

        var artworkItems = workIds
            .Where(rowById.ContainsKey)
            .Select(id =>
            {
                var row = rowById[id];
                return new CollectionArtworkItemDto
                {
                    WorkId = id,
                    Title = string.IsNullOrWhiteSpace(row.Title) ? "Untitled" : row.Title,
                    MediaType = row.MediaType ?? "Unknown",
                    CoverUrl = row.CoverAssetId is { } coverAssetId
                        ? $"/stream/artwork/{coverAssetId:D}"
                        : !string.IsNullOrWhiteSpace(row.CoverUrl)
                            ? row.CoverUrl
                            : row.MediaAssetId is { } mediaAssetId
                                ? $"/stream/{mediaAssetId:D}/cover"
                                : null,
                    Description = row.Description,
                    Facts = DisplayFactBuilder.Build(
                        DisplayMediaRules.NormalizeDisplayKind(row.MediaType ?? string.Empty),
                        row.Title ?? string.Empty,
                        year: row.Year,
                        author: row.Author,
                        artist: row.Artist,
                        contentRating: row.ContentRating,
                        runtime: row.Runtime,
                        duration: row.Duration,
                        pageCount: row.PageCount,
                        starRating: row.Rating),
                    PrimaryColor = row.PrimaryColor,
                    SecondaryColor = row.SecondaryColor,
                    AccentColor = row.AccentColor,
                    ArtworkShape = ArtworkShapeFor(row.ArtworkType, row.MediaType),
                    LocalImagePath = row.LocalImagePath,
                };
            })
            .ToList();

        return SelectCollectionArtworkItems(artworkItems, maximum: DisplayCardBuilder.GroupPreviewItemLimit);
    }

    private static bool IsWatchMediaType(string? mediaType) =>
        string.Equals(mediaType, "Movies", StringComparison.OrdinalIgnoreCase)
        || string.Equals(mediaType, "Movie", StringComparison.OrdinalIgnoreCase)
        || string.Equals(mediaType, "TV", StringComparison.OrdinalIgnoreCase)
        || string.Equals(mediaType, "Video", StringComparison.OrdinalIgnoreCase);

    private static bool IsListenMediaType(string? mediaType) =>
        string.Equals(mediaType, "Music", StringComparison.OrdinalIgnoreCase)
        || string.Equals(mediaType, "Audio", StringComparison.OrdinalIgnoreCase)
        || string.Equals(mediaType, "Audiobooks", StringComparison.OrdinalIgnoreCase)
        || string.Equals(mediaType, "Audiobook", StringComparison.OrdinalIgnoreCase);

    private static bool IsReadMediaType(string? mediaType) =>
        string.Equals(mediaType, "Books", StringComparison.OrdinalIgnoreCase)
        || string.Equals(mediaType, "Book", StringComparison.OrdinalIgnoreCase)
        || string.Equals(mediaType, "Comics", StringComparison.OrdinalIgnoreCase)
        || string.Equals(mediaType, "Comic", StringComparison.OrdinalIgnoreCase);

    private static string ArtworkShapeFor(string? artworkType, string? mediaType)
    {
        if (artworkType?.Contains("Square", StringComparison.OrdinalIgnoreCase) == true)
        {
            return "square";
        }

        if (artworkType?.Contains("Background", StringComparison.OrdinalIgnoreCase) == true
            || artworkType?.Contains("Banner", StringComparison.OrdinalIgnoreCase) == true
            || artworkType?.Contains("Still", StringComparison.OrdinalIgnoreCase) == true)
        {
            return "wide";
        }

        if (IsReadMediaType(mediaType) || IsWatchMediaType(mediaType))
        {
            return "portrait";
        }

        return "square";
    }

    private static IReadOnlyList<CollectionArtworkItemDto> SelectCollectionArtworkItems(
        IReadOnlyList<CollectionArtworkItemDto> items,
        int maximum)
    {
        var available = items
            .Where(item => !string.IsNullOrWhiteSpace(item.CoverUrl))
            .DistinctBy(item => item.WorkId)
            .DistinctBy(item => item.CoverUrl, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (available.Count <= maximum)
        {
            return available;
        }

        // Collections first communicate their cross-media breadth, then fill any
        // remaining slots in the collection's stable display order.
        return available
            .GroupBy(item => DisplayMediaRules.NormalizeDisplayKind(item.MediaType), StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .Concat(available)
            .DistinctBy(item => item.WorkId)
            .Take(maximum)
            .ToList();
    }

    // Widens slightly versus the old hand-rolled alias set: MediaTypeParser's shared alias
    // table also recognizes "ebook"/"epub" (-> Books) and "tv show"/"tv shows" (-> TV), which
    // this method's previous local switch did not. Nullability is preserved deliberately (via
    // TryParse rather than Parse) since callers here rely on null meaning "unparseable".
    private static MediaType? TryParseMediaType(string? mediaType) =>
        MediaTypeParser.TryParse(mediaType, out var parsed) ? parsed : null;

    private static ArtworkShape? TryParseArtworkShape(string? shape) => shape?.Trim().ToLowerInvariant() switch
    {
        "square" => ArtworkShape.Square,
        "portrait" => ArtworkShape.Portrait,
        "wide" or "landscape" => ArtworkShape.Wide,
        _ => null,
    };

    private sealed record CollectionCatalogAggregation(string Key, string? Label);

    private sealed record CollectionManagementCatalogCandidate(
        Collection Collection,
        CollectionCatalogClassification Classification,
        CollectionCatalogAggregation? Grouping,
        IReadOnlyList<Guid> WorkIds,
        int ItemCount,
        CollectionMediaCounts MediaCounts);
}
