using System.Text.RegularExpressions;
using MediaEngine.Application.Collections;
using MediaEngine.Application.Display;
using MediaEngine.Contracts.Collections;
using MediaEngine.Contracts.Details;
using MediaEngine.Contracts.Display;
using MediaEngine.Contracts.Universe;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Services;
using MediaEngine.Storage;
using MediaEngine.Storage.Display;
using ManifestItem = MediaEngine.Domain.Entities.SeriesManifestItemRecord;

namespace MediaEngine.Application.ReadServices;

/// <summary>
/// Builds the Universe detail a paired native app reads: the member Series (and TV shows) of one Universe as display
/// shelves. A Universe is a Collection of type Universe with no parent whose Wikidata QID is the rollup identity; its
/// member shelves are the Collections below it. Cards come from the same authorised display projection as
/// <c>/api/v1/display</c>, so the profile's content limit, libraries and features are already applied: an item the
/// profile may not see never becomes a card and is never counted. Only structure is read here; no graph edges,
/// entities or lore. The detail also carries hero totals, "Also in this world" rows per Series, and the read-only Cast and
/// Adaptations lists, every one limited to what the profile may see.
/// </summary>
public sealed partial class UniverseClientReadService(
    ICollectionRepository collections,
    IDisplayProjectionReadService display,
    DisplayCardBuilder cards,
    UniverseConnectionsReadService connections,
    ISeriesManifestRepository? manifests = null,
    UniverseLinkCache? linkCache = null,
    ICanonicalValueArrayRepository? arrays = null,
    CollectionDisplayOverrideRepository? displayOverrides = null,
    INarrativeRootRepository? roots = null)
{
    /// <summary>Cards listed on each member shelf; <c>item_count</c> still reports the whole shelf.</summary>
    public const int MaxShelfItems = 24;

    private const int MaxDepth = 4;

    [GeneratedRegex("^Q[0-9]{1,15}$", RegexOptions.CultureInvariant)]
    private static partial Regex QidPattern();

    /// <summary>Returns the trimmed QID when it is well formed (<c>Q</c> and digits), otherwise null.</summary>
    public static string? NormalizeQid(string? qid)
    {
        var trimmed = qid?.Trim();
        return trimmed is not null && QidPattern().IsMatch(trimmed) ? trimmed : null;
    }

    /// <summary>
    /// Returns null when the QID is malformed, names no Universe, the profile may not open it, or none of its shelves
    /// holds an item the profile may see. The caller answers all of those the same way.
    /// </summary>
    public async Task<UniverseClientDetailDto?> LoadAsync(string qid, Profile? profile, CancellationToken ct = default) =>
        (await BuildAsync(qid, profile, includeStandalone: false, includeCharacters: false, ct).ConfigureAwait(false))?.Detail;

    /// <summary>The Wikidata work items the requesting profile may see (the one visibility set every Universe read uses).</summary>
    internal Task<IReadOnlySet<string>> LoadVisibleWorkQidsAsync(CancellationToken ct) =>
        connections.LoadVisibleWorkQidsAsync(ct);

    /// <summary>A Universe's detail, plus the visible works that belong directly to the Universe and to no Series.</summary>
    internal sealed record UniverseBuild(
        UniverseClientDetailDto Detail,
        Guid UniverseId,
        IReadOnlyList<DisplayWorkRow> AllRows,
        IReadOnlyList<DisplayWorkRow> StandaloneRows,
        UniverseConnectionsDto Connections);

    /// <summary>
    /// The Universe detail <see cref="LoadAsync"/> returns (its shelves, totals and lists count Series members only), and,
    /// when <paramref name="includeStandalone"/> is set, the standalone works too. Without them the answer is the helper-app
    /// answer exactly: null when no Series shelf has a visible item. With them, a Universe whose only visible works are
    /// standalone is still a Universe (empty shelves, the standalone rows returned beside the detail). The detail's Cast and
    /// Adaptations are the plain rows of <see cref="UniverseBuild.Connections"/>, which also lists the Universe's characters
    /// when <paramref name="includeCharacters"/> is set; every row there carries its source.
    /// </summary>
    internal async Task<UniverseBuild?> BuildAsync(
        string qid,
        Profile? profile,
        bool includeStandalone,
        bool includeCharacters,
        CancellationToken ct)
    {
        var normalized = qid.Trim();
        var scope = await ResolveVisibleUniverseAsync(normalized, profile, includeStandalone, ct).ConfigureAwait(false);
        if (scope is null)
        {
            return null;
        }

        var (universe, members) = scope.Value;
        var memberIds = members.Select(member => member.Id).ToHashSet();
        var allRows = await display.LoadWorksAsync(ct).ConfigureAwait(false);
        var standaloneRows = includeStandalone ? StandaloneRowsOf(universe, memberIds, allRows) : [];
        var rowsByCollection = allRows
            .Where(row => row.CollectionId is { } id && memberIds.Contains(id))
            .GroupBy(row => row.CollectionId!.Value)
            .ToDictionary(group => group.Key, group => group.ToList());

        // One read for every member shelf's manifest rows, not one per shelf.
        var placementsByShelf = await SeriesShelfSplit.LoadPlacementsAsync(manifests, members.Select(member => member.Id).ToList(), ct).ConfigureAwait(false);
        var seriesPairs = await SeriesShelfSplit.LoadSeriesPairsAsync(arrays, rowsByCollection.Values.SelectMany(rows => rows).ToList(), ct).ConfigureAwait(false);

        var shelves = new List<UniverseMemberShelfDto>();
        var mediaTypes = new List<string>();
        foreach (var member in members)
        {
            if (!rowsByCollection.TryGetValue(member.Id, out var rows))
            {
                continue;
            }

            var memberCards = BuildCards(
                rows,
                placementsByShelf.TryGetValue(member.Id, out var placements)
                    ? placements
                    : new Dictionary<Guid, ManifestItem>(),
                member.WikidataQid,
                seriesPairs);
            if (memberCards.Run.Count == 0 && memberCards.Also.Count == 0)
            {
                continue;
            }

            foreach (var kind in memberCards.Kinds)
            {
                if (!mediaTypes.Contains(kind, StringComparer.Ordinal))
                {
                    mediaTypes.Add(kind);
                }
            }

            var isShow = rows.All(row => DisplayMediaRules.NormalizeDisplayKind(row.MediaType) == "TV");
            var title = FictionalEntity.ReadableLabel(member.DisplayName) ?? "Series";
            shelves.Add(new UniverseMemberShelfDto
            {
                CollectionId = member.Id,
                GroupType = isShow ? CollectionGroupTypes.Show : CollectionGroupTypes.Series,
                ItemCount = memberCards.Run.Count,
                Shelf = new DisplayShelfDto(
                    member.Id.ToString("D"),
                    title,
                    ItemsLabel(memberCards.Run.Count),
                    memberCards.Run.Take(MaxShelfItems).ToList(),
                    $"/api/v1/display/groups/{member.Id:D}"),
                AlsoInThisWorldCount = memberCards.Also.Count,
                AlsoInThisWorld = memberCards.Also.Count == 0
                    ? null
                    : new DisplayShelfDto(
                        $"{member.Id:D}:also-in-this-world",
                        "Also in this world",
                        ItemsLabel(memberCards.Also.Count),
                        memberCards.Also.Take(MaxShelfItems).ToList(),
                        null),
            });
        }

        if (shelves.Count == 0 && standaloneRows.Count == 0)
        {
            return null;
        }

        var visibleWorkQids = await connections.LoadVisibleWorkQidsAsync(ct).ConfigureAwait(false);
        // The Universe's own Works (its Series members and its standalone works) anchor the adaptation edges between Works.
        var story = await connections.LoadStoryAsync(ct).ConfigureAwait(false);
        var universeWorkQids = story.QidsOf(rowsByCollection.Values.SelectMany(memberRows => memberRows)
            .Concat(standaloneRows));
        var universeConnections = await connections.GetConnectionsAsync(
            normalized, visibleWorkQids, includeCharacters, profile, universeWorkQids, ct).ConfigureAwait(false);

        // A local name or description the universal editor stored (spec D17a) shows in place of the canonical one; the canonical
        // value itself is never touched, and removing the override brings it back.
        var local = displayOverrides is null
            ? null
            : await displayOverrides.LoadAsync(universe.Id, ct).ConfigureAwait(false);
        string? Local(string key) => local is not null && local.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;
        var shownName = FictionalEntity.ReadableLabel(Local("title")) ?? FictionalEntity.ReadableLabel(universe.DisplayName);

        return new UniverseBuild(
            new UniverseClientDetailDto
            {
                Qid = normalized,
                Name = shownName ?? "Universe",
                Description = Local("description") ?? universe.Description,
                CoverUrl = string.IsNullOrWhiteSpace(universe.CoverArtworkPath) ? null : $"/collections/{universe.Id}/artwork/poster",
                BackgroundUrl = string.IsNullOrWhiteSpace(universe.BackgroundArtworkPath) ? null : $"/collections/{universe.Id}/artwork/background",
                ItemCount = shelves.Sum(shelf => shelf.ItemCount + shelf.AlsoInThisWorldCount),
                SeriesCount = shelves.Count,
                MediaTypes = mediaTypes,
                Shelves = shelves,
                Cast = universeConnections.Cast.Select(row => row.Member).ToList(),
                Adaptations = universeConnections.Adaptations.Select(row => row.Adaptation).ToList(),
            },
            universe.Id,
            allRows,
            standaloneRows,
            universeConnections);
    }

    // Only an explicit work-level root can add an independent title. Shared characters alone
    // are not sufficient evidence of membership, and a shelf member must never repeat here.
    private static List<DisplayWorkRow> StandaloneRowsOf(Collection universe, HashSet<Guid> memberIds,
        IReadOnlyList<DisplayWorkRow> allRows) =>
        allRows.Where(row => row.CollectionId == universe.Id ||
            ((row.CollectionId is not Guid id || !memberIds.Contains(id))
             && !string.IsNullOrWhiteSpace(row.DirectUniverseQid)
             && string.Equals(row.DirectUniverseQid, universe.WikidataQid, StringComparison.OrdinalIgnoreCase)
             && string.Equals(row.UniverseQid, universe.WikidataQid, StringComparison.OrdinalIgnoreCase))).ToList();

    /// <summary>
    /// How many Series and formats of one Universe the profile can see, and its name, without building any card.
    /// Uses the same Universe, member and visibility rules as <see cref="LoadAsync"/>, and the Universe's standalone works
    /// count toward the formats (they are in the Universe even though they are in no Series). Null when nothing in the
    /// Universe is visible to the profile.
    /// </summary>
    public async Task<(int SeriesCount, int FormatCount, string Name, int WorkCount)?> GetMembershipSummaryAsync(
        string qid,
        Profile? profile,
        CancellationToken ct = default)
    {
        var normalized = qid.Trim();
        var scope = await ResolveVisibleUniverseAsync(normalized, profile, allowNoMembers: true, ct).ConfigureAwait(false);
        if (scope is null)
        {
            return null;
        }

        var (universe, members) = scope.Value;
        var memberIds = members.Select(member => member.Id).ToHashSet();
        var allRows = await display.LoadWorksAsync(ct).ConfigureAwait(false);
        var rowsByCollection = allRows
            .Where(row => row.CollectionId is { } id && memberIds.Contains(id))
            .GroupBy(row => row.CollectionId!.Value)
            .ToList();
        var standaloneRows = StandaloneRowsOf(universe, memberIds, allRows);
        if (rowsByCollection.Count == 0 && standaloneRows.Count == 0)
        {
            return null;
        }

        var formats = rowsByCollection
            .SelectMany(group => group)
            .Concat(standaloneRows)
            .Select(row => DisplayMediaRules.NormalizeDisplayKind(row.MediaType))
            .Distinct(StringComparer.Ordinal)
            .Count();
        var name = FictionalEntity.ReadableLabel(universe.DisplayName) ?? "Universe";
        var workCount = rowsByCollection
            .SelectMany(group => group)
            .Concat(standaloneRows)
            .Select(row => row.WorkId)
            .Distinct()
            .Count();
        return (rowsByCollection.Count, formats, name, workCount);
    }

    /// <summary>
    /// The Universe link for an item page (the Universe icon): present whenever the profile can open this Universe, which
    /// includes a Universe the Library holds a single Series of. Otherwise null (never a dead link).
    /// </summary>
    public async Task<UniverseLinkViewModel?> GetUniverseLinkAsync(
        string qid,
        Profile? profile,
        CancellationToken ct = default)
    {
        var normalized = NormalizeQid(qid);
        if (normalized is null)
        {
            return null;
        }

        // The visibility rule needs the profile's whole authorised projection, which every item page would otherwise
        // read again; the answer is remembered per profile and Universe for a minute (see UniverseLinkCache).
        return linkCache is null
            ? await LoadLinkAsync(normalized, profile, ct).ConfigureAwait(false)
            : await linkCache.GetOrLoadAsync(profile?.Id, normalized, () => LoadLinkAsync(normalized, profile, ct)).ConfigureAwait(false);
    }

    private async Task<UniverseLinkViewModel?> LoadLinkAsync(string normalizedQid, Profile? profile, CancellationToken ct)
    {
        // Any Universe the profile can open gets the link, including one with a single Series (the page opens for it too).
        if (await GetMembershipSummaryAsync(normalizedQid, profile, ct).ConfigureAwait(false) is not { } summary)
        {
            return null;
        }

        return new UniverseLinkViewModel
        {
            Qid = normalizedQid,
            Name = summary.Name,
            SeriesCount = summary.SeriesCount,
            WorkCount = summary.WorkCount,
        };
    }

    /// <summary>The Universe the profile may open and the member Series below it, or null when there is none.</summary>
    private async Task<(Collection Universe, IReadOnlyList<Collection> Members)?> ResolveVisibleUniverseAsync(
        string normalizedQid,
        Profile? profile,
        bool allowNoMembers,
        CancellationToken ct)
    {
        if (!QidPattern().IsMatch(normalizedQid))
        {
            return null;
        }

        var open = await FindOpenUniverseAsync(normalizedQid, profile, ct).ConfigureAwait(false);
        if (open is null)
        {
            return null;
        }

        var members = open.OneSeriesMembers ?? await LoadMemberCollectionsAsync(open.Universe, profile, ct).ConfigureAwait(false);
        return members.Count == 0 && !allowNoMembers ? null : (open.Universe, members);
    }

    /// <summary>
    /// The visible works that sit on the member Series or shows of one Universe: the rows the Universe page's shelves are
    /// built from. Empty when the QID names no Universe the profile may open. Rows of the same work or show may repeat
    /// (a TV show has a row per episode); the caller groups them.
    /// </summary>
    internal async Task<IReadOnlyList<DisplayWorkRow>> LoadMemberWorkRowsAsync(
        string qid,
        Profile? profile,
        IReadOnlyList<DisplayWorkRow> visibleRows,
        CancellationToken ct = default)
    {
        var normalized = NormalizeQid(qid);
        var open = normalized is null
            ? null
            : await FindOpenUniverseAsync(normalized, profile, ct).ConfigureAwait(false);
        if (open is null)
        {
            return [];
        }

        var memberIds = (open.OneSeriesMembers ?? await LoadMemberCollectionsAsync(open.Universe, profile, ct).ConfigureAwait(false))
            .Select(member => member.Id)
            .ToHashSet();
        return visibleRows
            .Where(row => row.CollectionId is { } id && memberIds.Contains(id))
            .ToList();
    }

    /// <summary>
    /// The ids of the Series (or shows) of one Universe that the profile may open it through, or null when the profile cannot open
    /// that Universe at all. Pass the already authorized rows during catalogue filtering to avoid a recursive
    /// display read. A tile shows "Open Universe" only for a title in one of these Series (Kids and private profiles never see a way in).
    /// </summary>
    public async Task<IReadOnlySet<Guid>?> OpenUniverseMemberIdsAsync(string qid, Profile? profile, CancellationToken ct = default,
        IReadOnlyList<DisplayWorkRow>? authorizedRows = null)
    {
        var normalized = NormalizeQid(qid);
        if (normalized is null)
        {
            return null;
        }

        var open = await FindOpenUniverseAsync(normalized, profile, ct, authorizedRows).ConfigureAwait(false);
        if (open is null)
        {
            return null;
        }

        var members = open.OneSeriesMembers ?? await LoadMemberCollectionsAsync(open.Universe, profile, ct).ConfigureAwait(false);
        return members.Select(member => member.Id).ToHashSet();
    }

    /// <summary>A Universe the profile may open. <see cref="OneSeriesMembers"/> is set only for a Universe with no stored shelf.</summary>
    private sealed record OpenUniverse(Collection Universe, IReadOnlyList<Collection>? OneSeriesMembers);

    private async Task<OpenUniverse?> FindOpenUniverseAsync(string normalizedQid, Profile? profile, CancellationToken ct,
        IReadOnlyList<DisplayWorkRow>? authorizedRows = null)
    {
        var universe = await collections.FindUniverseByQidAsync(normalizedQid, ct).ConfigureAwait(false);
        if (universe is null)
        {
            return await FindOneSeriesUniverseAsync(normalizedQid, profile, ct, authorizedRows).ConfigureAwait(false);
        }

        return universe.CollectionType != CollectionType.Universe
            || universe.ParentCollectionId is not null
            || !universe.IsEnabled
            || !CollectionAccessPolicy.CanAccess(universe, profile)
                ? null
                : new OpenUniverse(universe, null);
    }

    /// <summary>
    /// A Universe the Library holds a single Series of has no stored Universe shelf (Collections lists a Universe only
    /// with two or more Series), but its page still opens. The page is built on the spot from the Series shelf that names
    /// the Universe and the Universe's own record (name); nothing is written, so Collections is unchanged.
    /// </summary>
    private async Task<OpenUniverse?> FindOneSeriesUniverseAsync(string normalizedQid, Profile? profile, CancellationToken ct,
        IReadOnlyList<DisplayWorkRow>? authorizedRows)
    {
        var shelves = await collections.ListSeriesShelvesByUniverseQidAsync(normalizedQid, ct).ConfigureAwait(false);
        var visible = shelves
            .Where(shelf => shelf.IsEnabled && CollectionAccessPolicy.CanAccess(shelf, profile))
            .ToList();
        var hasWorld = false;
        if (visible.Count == 1 && string.Equals(visible[0].WikidataQid, normalizedQid, StringComparison.OrdinalIgnoreCase))
        {
            authorizedRows ??= await display.LoadWorksAsync(ct).ConfigureAwait(false);
            var candidateIds = authorizedRows.Where(row => row.CollectionId == visible[0].Id).Select(row => row.IdentityQid);
            hasWorld = await connections.HasVisibleWorldAsync(normalizedQid, candidateIds, ct).ConfigureAwait(false);
        }
        if (visible.Count == 0
            || !UniverseIdentityRule.CanOpenUniversePage(
                normalizedQid,
                visible.Select(shelf => new UniverseSeriesShelf(shelf.WikidataQid, shelf.MediaType)).ToList(), hasWorld))
        {
            return null;
        }

        var record = roots is null ? null : await roots.FindByQidAsync(normalizedQid, ct).ConfigureAwait(false);
        var name = FictionalEntity.ReadableLabel(record?.Label)
            ?? FictionalEntity.ReadableLabel(visible[0].DisplayName) ?? "Universe";
        var universe = new Collection
        {
            // Stable for one QID so repeated reads agree; the id belongs to no stored row.
            Id = new Guid(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes("universe:" + normalizedQid))),
            DisplayName = name,
            Description = record?.Description,
            CreatedAt = visible.Min(shelf => shelf.CreatedAt),
            WikidataQid = normalizedQid,
            UniverseQid = normalizedQid,
        };
        universe.RestoreDefinition(
            CollectionType.Universe,
            CollectionScope.Library,
            CollectionResolution.Materialized,
            CollectionMatchMode.All,
            CollectionSortDirection.Desc,
            CollectionUniverseStatus.Unknown);
        return new OpenUniverse(universe, visible);
    }

    private static string ItemsLabel(int count) => count == 1 ? "1 item" : $"{count} items";

    private async Task<IReadOnlyList<Collection>> LoadMemberCollectionsAsync(
        Collection universe,
        Profile? profile,
        CancellationToken ct)
    {
        var members = new List<Collection>();
        var seen = new HashSet<Guid> { universe.Id };
        var level = new List<Collection> { universe };
        for (var depth = 0; depth < MaxDepth && level.Count > 0; depth++)
        {
            var next = new List<Collection>();
            foreach (var parent in level)
            {
                foreach (var child in await collections.GetChildCollectionsAsync(parent.Id, ct).ConfigureAwait(false))
                {
                    if (!seen.Add(child.Id) || !child.IsEnabled || !CollectionAccessPolicy.CanAccess(child, profile))
                    {
                        continue;
                    }

                    next.Add(child);
                    members.Add(child);
                }
            }

            level = next;
        }

        return members;
    }

    private ShelfCards BuildCards(
        IReadOnlyList<DisplayWorkRow> rows,
        IReadOnlyDictionary<Guid, ManifestItem> manifestByWork,
        string? seriesQid,
        IReadOnlyDictionary<Guid, IReadOnlyList<CanonicalArrayEntry>> seriesPairs)
    {
        var split = SeriesShelfSplit.Split(rows, manifestByWork, seriesQid, seriesPairs);
        var run = new List<DisplayCardDto>(cards.BuildTvShowCards(split.TvRows));
        // Only pair formats from this authorised, visible run. Ambiguous editions stay separate.
        var audio = split.Run.Where(row => DisplayMediaRules.NormalizeDisplayKind(row.MediaType) == "Audiobook"
                && !string.IsNullOrWhiteSpace(row.IdentityQid))
            .ToLookup(row => row.IdentityQid, StringComparer.OrdinalIgnoreCase);
        foreach (var row in split.Run)
        {
            var card = cards.FromWork(row, "collection", null);
            if (card.MediaType == "Book")
            {
                manifestByWork.TryGetValue(row.WorkId, out var placement);
                var position = placement?.ParsedOrdinal?.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    ?? SeriesShelfSplit.OwnPosition(row, seriesQid, seriesPairs);
                if (!string.IsNullOrWhiteSpace(position))
                {
                    card = card with { Badges = [.. card.Badges, new("series-position", position)] };
                }

                if (row.IdentityQid is { Length: > 0 } qid && audio[qid].Count() == 1
                    && audio[qid].First() is { } edition && string.Equals(edition.Title, row.Title, StringComparison.OrdinalIgnoreCase))
                {
                    card = card with { Actions = [.. card.Actions, new("audio-edition", "Audiobook", edition.WorkId)] };
                }
            }

            run.Add(card);
        }
        var also = split.Also.Select(row => cards.FromWork(row, "collection", null)).ToList();
        return new ShelfCards(run, also, split.Kinds);
    }

    private sealed record ShelfCards(
        IReadOnlyList<DisplayCardDto> Run,
        IReadOnlyList<DisplayCardDto> Also,
        IReadOnlyList<string> Kinds);
}
