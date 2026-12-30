using MediaEngine.Api.Security;
using MediaEngine.Application.Collections;
using MediaEngine.Application.Display;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Services;
using MediaEngine.Storage;
using MediaEngine.Storage.Display;
using MediaEngine.Storage.Reading;

namespace MediaEngine.Api.Services.Reading;

/// <summary>Resolve every source against this request's viewer. A shelf is never a file grant.</summary>
internal sealed class ReaderShelfService(ReaderShelfRepository repository, IViewerAccessService viewer,
    CatalogueResourceAuthorizationService authorization, IMediaAssetRepository assets, ICollectionRepository collections,
    IProfileRepository profiles, TimeProvider clock)
{
    private sealed record Shelf(ReaderShelfOwner Owner, ReaderPreferences Preferences, DisplayWorkRow[] Books,
        ReaderShelfCollection[] Collections, HashSet<Guid> Ready);

    public Task MarkCatalogAsync(Guid device, Guid profile, CancellationToken ct) =>
        repository.MarkExchangeAsync(device, profile, false, clock.GetUtcNow(), ct);

    public async Task<HashSet<Guid>?> SelectedAsync(RequestAuthority authority, CancellationToken ct) =>
        authority.DeviceId is { } id ? (await ResolveAsync(authority, id, ct))?.Ready : null;

    public async Task<ReaderShelf?> ReviewAsync(RequestAuthority authority, Guid device, string search,
        int page, CancellationToken ct)
    {
        if (await ResolveAsync(authority, device, ct) is not { } shelf)
        {
            return null;
        }

        var prefs = shelf.Preferences;
        const int size = 20;
        var rows = shelf.Books.Where(row => search.Length == 0 ||
                row.Title.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                row.Author?.Contains(search, StringComparison.OrdinalIgnoreCase) == true)
            .OrderByDescending(row => shelf.Ready.Contains(row.AssetId))
            .ThenBy(row => row.Title, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.AssetId)
            .Skip(page * size).Take(size + 1).ToArray();
        return new ReaderShelf(prefs.Progress, prefs.Copies, prefs.Next, prefs.CatalogAt, prefs.ProgressAt,
            shelf.Ready.Count, rows.Take(size).Select(row => new ReaderShelfItem(row.AssetId, row.Title, row.Author,
                prefs.Assets.Contains(row.AssetId), shelf.Ready.Contains(row.AssetId))).ToArray(),
            shelf.Collections, rows.Length > size);
    }

    public async Task<bool> ChangeAsync(RequestAuthority authority, Guid device, ReaderShelfChange change, CancellationToken ct)
    {
        if (await ResolveAsync(authority, device, ct) is not { } shelf ||
            change is { AssetId: not null, CollectionId: not null })
        {
            return false;
        }

        string? hash = null;
        if (change.AssetId is { } asset)
        {
            if (!shelf.Books.Any(b => b.AssetId == asset) || await assets.FindByIdAsync(asset, ct) is not { } file)
            {
                return false;
            }

            hash = file.ContentHash;
        }
        if (change.CollectionId is { } collection && !shelf.Collections.Any(c => c.Id == collection))
        {
            return false;
        }

        return await repository.SetAsync(shelf.Owner, change, hash, clock.GetUtcNow(), ct);
    }

    private async Task<Shelf?> ResolveAsync(RequestAuthority authority, Guid device, CancellationToken ct)
    {
        if (authority.AccountId is not { } account || authority.ActiveProfileId is not { } profile)
        {
            return null;
        }

        var owner = new ReaderShelfOwner(device, account, profile);
        var prefs = repository.Read(owner, clock.GetUtcNow());
        if (prefs is null || await profiles.GetByIdAsync(profile, ct) is not { } current)
        {
            return null;
        }

        var books = new Dictionary<Guid, DisplayWorkRow>();
        var visible = (await viewer.GetVisibleWorksAsync(ct)).Where(row => DisplayMediaRules.IsReadKind(row.MediaType));
        foreach (var chunk in visible.Chunk(100))
        {
            var paths = await assets.GetFilePathsAsync(chunk.Select(row => row.AssetId).ToArray(), ct);
            foreach (var row in chunk)
            {
                ct.ThrowIfCancellationRequested();
                if (!paths.TryGetValue(row.AssetId, out var path) || !Path.IsPathFullyQualified(path) ||
                    !MediaEngine.Api.Endpoints.ReadEndpoints.TryGetReadableContentType(path, out _) || !File.Exists(path) ||
                    await authorization.EvaluateAssetAsync(authority, row.AssetId, ApplicationPermissionIds.LibraryRead, ct)
                        != CatalogueResourceAccess.Allowed || await authorization.IsVaultItemAsync(row.WorkId, ct))
                {
                    continue;
                }

                books.TryAdd(row.WorkId, row);
            }
        }

        var ready = books.Values.Where(b => prefs.Assets.Contains(b.AssetId)).Select(b => b.AssetId).ToHashSet();
        var accessible = (await collections.GetMembershipDefinitionsAsync(ct))
            .Where(c => c.IsEnabled && CollectionAccessPolicy.CanAccess(c, current)).ToArray();
        var curated = accessible.Where(CollectionAccessPolicy.IsCuratedCollection).ToDictionary(c => c.Id);
        var options = new List<ReaderShelfCollection>();
        foreach (var (id, members) in repository.Memberships(curated.Keys, ct))
        {
            var files = members.Where(books.ContainsKey).Select(work => books[work].AssetId).ToArray();
            if (files.Length == 0 || string.IsNullOrWhiteSpace(curated[id].DisplayName))
            {
                continue;
            }

            var selected = prefs.Collections.Contains(id);
            options.Add(new ReaderShelfCollection(id, curated[id].DisplayName!, selected));
            if (selected)
            {
                ready.UnionWith(files);
            }
        }

        if (prefs.Next)
        {
            var finished = repository.FinishedAssets(profile);
            var series = books.Values.Where(b => finished.Contains(b.AssetId)).Select(b => b.CollectionId).ToHashSet();
            foreach (var group in accessible.Where(c => c.CollectionType == CollectionType.Series && series.Contains(c.Id)))
            {
                var members = repository.OwnedMembers(group.Id, ct).Where(m => books.ContainsKey(m.WorkId));
                foreach (var lane in members.GroupBy(m => books[m.WorkId].MediaType))
                {
                    var next = NextOwned(lane, id => finished.Contains(books[id].AssetId));
                    if (next.HasValue)
                    {
                        ready.Add(books[next.Value].AssetId);
                    }
                }
            }
        }
        return new Shelf(owner, prefs, books.Values.ToArray(), options.OrderBy(c => c.Name).ToArray(), ready);
    }

    // Use the same manifest and decimal placement as the Series page. A tie or an unnumbered
    // item cannot prove a successor. Supplementary stories never count as the next main volume.
    internal static Guid? NextOwned(IEnumerable<ReaderNextIssueMember> members, Func<Guid, bool> finished)
    {
        var numbered = members.Select(member => (member.WorkId, Order: SeriesOrdering.BuildInput(
                member.MembershipScope, member.ManifestOrdinal, member.OrdinalScopeQid, member.SeriesQid,
                SeriesPositionPairs.SortValueOf(member.PlacementPosition) ?? member.WorkOrdinalSort,
                member.PublicationDate, member.Title)))
            .Where(row => SeriesOrdering.SectionOf(row.Order) == SeriesSection.NumberedRun)
            .Select(row => (row.WorkId, Number: SeriesOrdering.SortValue(row.Order)!.Value))
            .Distinct().OrderBy(row => row.Number).ToArray();
        if (numbered.GroupBy(row => row.WorkId).Any(group => group.Count() != 1))
        {
            return null;
        }

        var last = Array.FindLastIndex(numbered, row => finished(row.WorkId));
        if (last < 0 || last + 1 == numbered.Length)
        {
            return null;
        }

        var next = numbered[last + 1];
        return numbered.Count(row => row.Number == next.Number) == 1 &&
               numbered.Count(row => row.Number == numbered[last].Number) == 1 ? next.WorkId : null;
    }
}
