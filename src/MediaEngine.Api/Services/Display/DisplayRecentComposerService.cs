using MediaEngine.Api.Services.View;
using MediaEngine.Application.Display;
using MediaEngine.Application.View;
using MediaEngine.Contracts.Display;
using MediaEngine.Domain.PersonalMedia;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Api.Services.Display;

internal sealed class DisplayRecentComposerService(RecentCatalogueReadService catalogue, IViewQueryOrchestrator view)
{
    private static readonly string[] HomeMediaKinds = [LocalAssetMediaKinds.Image, LocalAssetMediaKinds.Video];

    public async Task<DisplayRecentPageDto> LoadAsync(string? type, string? cursor, int? limit, Guid profileId, CancellationToken ct)
    {
        var scope = DisplayRecentCursor.NormalizeType(type);
        if (profileId == Guid.Empty)
        {
            throw new ArgumentException("An active profile is required.");
        }
        if (limit is < 1)
        {
            throw new ArgumentException("Recent limit must be positive.");
        }
        var take = Math.Min(limit ?? 18, 100);
        var boundary = DisplayRecentCursor.Decode(cursor, scope, profileId);
        var items = new List<DisplayRecentItemDto>();
        var available = new HashSet<string>(StringComparer.Ordinal);
        if (scope != "view")
        {
            items.AddRange(await catalogue.LoadAsync(scope, profileId, boundary, take + 1, ct, cursor is null ? available : null));
        }
        // Photos and videos sit behind the View pill: the default All scope is Watch, Read and Listen only.
        if (scope != "all" && DisplayRecentCursor.Includes(scope, "view"))
        {
            // Home shows photos and videos only. A document's title, file name or id never reaches Home, for anyone;
            // documents live on the Documents page behind the profile's Documents permission.
            var result = await view.QueryAsync(new ViewAssetQueryRequest(new ViewScopeRequest(ViewScopeKind.Mine),
                Limit: take + 1, MediaKinds: HomeMediaKinds, SortByAddedAt: true,
                AddedBefore: boundary?.AddedAt, AddedAfterKey: boundary?.Key), ct);
            if (result.Page is { } page)
            {
                foreach (var asset in page.Items)
                {
                    var key = DisplayRecentCursor.ViewKey(asset.Id);
                    if (!DisplayRecentCursor.IsAfter(asset.CreatedAt, key, boundary))
                    {
                        continue;
                    }
                    items.Add(new(key, asset.CreatedAt, null, new(asset.Id, asset.LibraryId, asset.Title ?? asset.FileName,
                        asset.FileName, asset.MediaKind, asset.Width, asset.Height, asset.DurationSeconds, asset.CreatedAt)));
                }
            }
        }
        var recent = DisplayRecentCursor.Page(scope, profileId, items, take);
        if (cursor is not null)
        {
            return recent;
        }
        // Pills only for types with something behind them. The View probe reads one row, whatever the filter is.
        if (items.Any(item => item.ViewAsset is not null) || await HasViewItemsAsync(ct))
        {
            available.Add("view");
        }
        return recent with { AvailableTypes = new[] { "watch", "read", "listen", "view" }.Where(available.Contains).ToList() };
    }

    private async Task<bool> HasViewItemsAsync(CancellationToken ct)
    {
        var result = await view.QueryAsync(new ViewAssetQueryRequest(new ViewScopeRequest(ViewScopeKind.Mine),
            Limit: 1, MediaKinds: HomeMediaKinds, SortByAddedAt: true), ct);
        return result.Page is { Items.Count: > 0 };
    }
}
