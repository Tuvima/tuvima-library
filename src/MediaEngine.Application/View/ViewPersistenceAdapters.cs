using System.Globalization;
using System.Text;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.PersonalMedia;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.View;

namespace MediaEngine.Application.View;

public sealed class ViewScopePersistenceService(
    IProfileRepository profiles,
    IViewProfileRepository policies,
    IViewPersonalSpaceRepository spaces,
    IViewSharedLibraryRepository sharedLibraries,
    IDatabaseConnection database) : IViewScopeStore
{
    public async Task<ViewScopeStoreEntry?> FindProfileAsync(Guid profileId, CancellationToken ct = default)
    {
        var profile = await profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false);
        if (profile is null)
        {
            return null;
        }

        return new ViewScopeStoreEntry(
            await policies.GetPolicyAsync(profileId, ct).ConfigureAwait(false),
            await spaces.GetByOwnerAsync(profileId, ct).ConfigureAwait(false),
            profile.DisplayName,
            profile.AvatarColor,
            profile.AvatarImagePath is null ? null : $"/profiles/{profile.Id:D}/avatar",
            profile.HouseholdId);
    }

    public async Task<IReadOnlyList<ViewScopeStoreEntry>> GetProfilesAsync(CancellationToken ct = default)
    {
        var result = new List<ViewScopeStoreEntry>();
        foreach (var profile in await profiles.GetAllAsync(ct).ConfigureAwait(false))
        {
            result.Add(new ViewScopeStoreEntry(
                await policies.GetPolicyAsync(profile.Id, ct).ConfigureAwait(false),
                await spaces.GetByOwnerAsync(profile.Id, ct).ConfigureAwait(false),
                profile.DisplayName,
                profile.AvatarColor,
                profile.AvatarImagePath is null ? null : $"/profiles/{profile.Id:D}/avatar",
                profile.HouseholdId));
        }
        return result;
    }

    public async Task<Guid?> GetSharedLibraryIdAsync(CancellationToken ct = default) =>
        await GetSharedLibraryIdAsync(null, ct).ConfigureAwait(false);

    public async Task<Guid?> GetSharedLibraryIdAsync(Guid? profileId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (profileId is not { } id)
        {
            // An application acting for the server uses the server's own Shared library (none until a household exists).
            using var connection = database.CreateConnection();
            return ViewPersistenceReadRepository.CountHouseholds(connection, ct) == 0
                ? null
                : (await sharedLibraries.GetAsync(ct).ConfigureAwait(false)).LibraryId;
        }

        // A person only ever sees their own household's Shared library, created the first time it is needed.
        // A profile with no household (the setup profile before any account exists) uses the server's own.
        var household = (await profiles.GetByIdAsync(id, ct).ConfigureAwait(false))?.HouseholdId;
        return household is { } householdId
            ? (await sharedLibraries.EnsureForHouseholdAsync(householdId, ct).ConfigureAwait(false)).LibraryId
            : (await sharedLibraries.GetAsync(ct).ConfigureAwait(false)).LibraryId;
    }
}

public sealed class ViewResourcePersistenceService(
    ILocalAssetRepository assets,
    IViewGalleryRepository galleries,
    IViewPersonalSpaceRepository spaces,
    IDatabaseConnection database) : IViewResourceStore
{
    public async Task<ViewResourceDescriptor?> FindAsync(
        ViewResourceKind kind,
        Guid resourceId,
        Guid requestingProfileId,
        CancellationToken ct = default)
    {
        if (kind == ViewResourceKind.Gallery)
        {
            var gallery = await galleries.GetAsync(resourceId, ct: ct).ConfigureAwait(false);
            if (gallery is null)
            {
                return null;
            }

            var space = await spaces.GetByOwnerAsync(gallery.OwnerProfileId, ct).ConfigureAwait(false);
            var shares = await galleries.GetSharesAsync(resourceId, ct).ConfigureAwait(false);
            return new ViewResourceDescriptor(
                kind,
                resourceId,
                gallery.OwnerProfileId,
                space?.LibraryId,
                shares.Select(share => share.ProfileId).ToHashSet(),
                shares.Where(share => share.Permission == ViewGallerySharePermission.Contribute)
                    .Select(share => share.ProfileId).ToHashSet());
        }

        var item = assets.Find(resourceId, ct);
        if (item is null)
        {
            return null;
        }

        var explicitProfiles = requestingProfileId == Guid.Empty
            ? new HashSet<Guid>()
            : await GetExplicitAssetRecipientsAsync(item.Id, requestingProfileId, ct).ConfigureAwait(false);
        using var connection = database.CreateConnection();
        // An item of a household's Shared library: moved or contributed in, or read from one of its folders.
        var isSharedLibraryAsset = ViewPersistenceReadRepository.IsSharedLibraryAsset(connection, item.Id, ct);
        return new ViewResourceDescriptor(
            kind,
            item.Id,
            item.OwnerProfileId,
            item.LibraryId,
            explicitProfiles,
            IsSharedLibraryAsset: isSharedLibraryAsset,
            Hidden: item.Hidden);
    }

    public async Task<IReadOnlyDictionary<Guid, ViewResourceDescriptor>> FindManyAsync(
        ViewResourceKind kind,
        IReadOnlyCollection<Guid> resourceIds,
        Guid requestingProfileId,
        CancellationToken ct = default)
    {
        var ids = resourceIds.Where(id => id != Guid.Empty).Distinct().ToList();
        var found = new Dictionary<Guid, ViewResourceDescriptor>();
        if (kind == ViewResourceKind.Gallery)
        {
            foreach (var id in ids)
            {
                if (await FindAsync(kind, id, requestingProfileId, ct).ConfigureAwait(false) is { } descriptor)
                {
                    found[id] = descriptor;
                }
            }

            return found;
        }

        // Items: the same facts FindAsync reads (owner, library, hidden, shared-library membership, explicit shares),
        // read for a whole list at a time.
        var rows = new List<ViewItemOwnerRow>();
        var sharedLibraryAssets = new HashSet<Guid>();
        foreach (var chunk in ids.Chunk(BulkChunkSize))
        {
            ct.ThrowIfCancellationRequested();
            using var connection = database.CreateConnection();
            rows.AddRange(ViewPersistenceReadRepository.QueryItemOwners(connection, chunk, ct));
            sharedLibraryAssets.UnionWith(ViewPersistenceReadRepository.QuerySharedLibraryItems(connection, chunk, ct));
        }

        IReadOnlySet<Guid> explicitlyShared = requestingProfileId == Guid.Empty || rows.Count == 0
            ? new HashSet<Guid>()
            : await galleries.GetItemsSharedWithProfileAsync(rows.Select(row => row.Id).ToList(), requestingProfileId, ct)
                .ConfigureAwait(false);
        foreach (var row in rows)
        {
            found[row.Id] = new ViewResourceDescriptor(
                kind,
                row.Id,
                row.OwnerProfileId,
                row.LibraryId,
                explicitlyShared.Contains(row.Id) ? new HashSet<Guid> { requestingProfileId } : new HashSet<Guid>(),
                IsSharedLibraryAsset: sharedLibraryAssets.Contains(row.Id),
                Hidden: row.Hidden);
        }

        return found;
    }

    private const int BulkChunkSize = 500;

    private async Task<IReadOnlySet<Guid>> GetExplicitAssetRecipientsAsync(
        Guid itemId,
        Guid requestingProfileId,
        CancellationToken ct)
    {
        return await galleries.IsItemSharedWithProfileAsync(itemId, requestingProfileId, ct)
            .ConfigureAwait(false)
            ? new HashSet<Guid> { requestingProfileId }
            : new HashSet<Guid>();
    }

    public Task<IReadOnlySet<Guid>> FindItemsWithContentAsync(
        IReadOnlyCollection<Guid> itemIds, string role, CancellationToken ct = default)
    {
        // The same joins and source rules as ResolveContentAsync, for a list of items at once and without the disk.
        var withContent = new HashSet<Guid>();
        using var connection = database.CreateConnection();
        foreach (var chunk in itemIds.Where(id => id != Guid.Empty).Distinct().Chunk(BulkChunkSize))
        {
            ct.ThrowIfCancellationRequested();
            withContent.UnionWith(ViewPersistenceReadRepository.QueryItemsWithContent(connection, chunk, role, ct));
        }

        return Task.FromResult<IReadOnlySet<Guid>>(withContent);
    }

    public Task<LocalAssetContentLocation?> ResolveContentAsync(Guid itemId, string role,
        ResolvedViewScope scope, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var row = ViewPersistenceReadRepository.QueryAuthorizedContent(connection, itemId, role, scope.LibraryIds.Single(), ct);
        return Task.FromResult(row is null ? null : new LocalAssetContentLocation(
            row.ItemId, row.FileId, row.LibraryId, row.OwnerProfileId,
            row.SourceId, row.DeviceId, row.FilePath, row.MimeType, row.ByteSize,
            row.ContentHash, row.Role, row.DerivativeKind));
    }
}

public sealed class ViewAssetQueryService(ILocalAssetRepository assets) : IViewAssetQueryBackend
{
    public Task<ViewAssetTimelinePageDto> QueryAsync(
        ViewAssetQueryPlan plan,
        CancellationToken ct = default)
    {
        // A Documents sort pages by position: the cursor is an offset and the date boundary is not used.
        var documentSorted = !string.IsNullOrWhiteSpace(plan.DocumentFilter?.Sort);
        var offset = documentSorted ? ViewTimelineCursorCodec.DecodeOffset(plan.Cursor) : 0;
        var documentFilter = documentSorted ? plan.DocumentFilter! with { Offset = offset } : plan.DocumentFilter;
        var cursor = documentSorted ? null : ViewTimelineCursorCodec.Decode(plan.Cursor);
        var page = assets.QueryTimeline(new LocalAssetTimelineQuery(
            plan.Scope.LibraryIds,
            plan.Limit,
            cursor?.EffectiveAt,
            cursor?.ItemId,
            plan.Search,
            plan.MediaKinds,
            plan.FavoritesOnly,
            plan.IncludeHidden,
            plan.HiddenOnly,
            plan.GalleryId,
            plan.Lifecycle,
            plan.SmartRule,
            plan.TimelineEligibleOnly,
            plan.IncludeSharedLibraryAssets,
            plan.AnchorBefore, plan.WithoutLocation, plan.PersonKey, plan.From, plan.To, plan.SortByAddedAt, plan.AddedBefore, plan.AddedAfterKey,
            documentFilter,
            plan.ExcludedContentKinds,
            plan.AddedByProfileIds,
            IncludeMissing: plan.IncludeMissing,
            OnThisDay: plan.OnThisDay,
            CollapseStacks: plan.CollapseStacks, DynamicRanges: plan.DynamicRanges, Ratings: plan.Ratings, SourceIds: plan.SourceIds, Newer: plan.Newer), ct);
        // A backwards seek reads the nearest newer rows first. Publish both boundaries in display order.
        if (!documentSorted && page.Items.Count > 0)
        {
            string? Position(LocalAssetDto item) => plan.SortByAddedAt
                ? ViewAddedCursor.Encode(item)
                : ViewTimelineCursorCodec.Encode(new(item.CapturedAt ?? item.CreatedAt, item.Id));
            var hasOlder = plan.Newer || page.HasMore;
            var hasNewer = plan.Newer ? page.HasMore : cursor is not null || plan.AddedBefore.HasValue || plan.AnchorBefore.HasValue;
            return Task.FromResult(new ViewAssetTimelinePageDto(page.Items,
                hasOlder ? Position(page.Items[^1]) : null, hasOlder,
                PreviousCursor: hasNewer ? "newer:" + Position(page.Items[0]) : null));
        }
        return Task.FromResult(new ViewAssetTimelinePageDto(
            page.Items,
            plan.SortByAddedAt ? null
                : documentSorted
                    ? (page.HasMore ? ViewTimelineCursorCodec.EncodeOffset(offset + page.Items.Count) : null)
                    : ViewTimelineCursorCodec.Encode(page.NextCursor),
            page.HasMore));
    }

    public Task<ViewTimelineIndexDto> IndexAsync(
        ViewAssetQueryPlan plan,
        CancellationToken ct = default)
    {
        var buckets = assets.QueryTimelineIndex(new LocalAssetTimelineQuery(
            plan.Scope.LibraryIds,
            Search: plan.Search,
            From: plan.From, To: plan.To,
            MediaKinds: plan.MediaKinds,
            FavoritesOnly: plan.FavoritesOnly,
            IncludeHidden: plan.IncludeHidden,
            HiddenOnly: plan.HiddenOnly,
            GalleryId: plan.GalleryId,
            Lifecycle: plan.Lifecycle,
            SmartRule: plan.SmartRule,
            TimelineEligibleOnly: plan.TimelineEligibleOnly,
            IncludeSharedLibraryAssets: plan.IncludeSharedLibraryAssets,
            DocumentFilter: plan.DocumentFilter,
            ExcludedContentKinds: plan.ExcludedContentKinds,
            AddedByProfileIds: plan.AddedByProfileIds,
            IncludeMissing: plan.IncludeMissing,
            CollapseStacks: plan.CollapseStacks, DynamicRanges: plan.DynamicRanges, Ratings: plan.Ratings, SourceIds: plan.SourceIds), ct);
        return Task.FromResult(new ViewTimelineIndexDto(buckets.Select(bucket => new ViewTimelineBucketDto(
            bucket.Year,
            bucket.Month,
            bucket.AssetCount,
            bucket.EarliestAt,
            bucket.LatestAt)).ToList()));
    }

    public Task<IReadOnlyList<ViewAddedByDto>> AddedByAsync(
        ViewAssetQueryPlan plan,
        CancellationToken ct = default)
    {
        var counts = assets.QueryAddedBy(new LocalAssetTimelineQuery(
            plan.Scope.LibraryIds,
            MediaKinds: plan.MediaKinds,
            IncludeHidden: plan.IncludeHidden,
            HiddenOnly: plan.HiddenOnly,
            Lifecycle: plan.Lifecycle,
            TimelineEligibleOnly: plan.TimelineEligibleOnly,
            IncludeSharedLibraryAssets: plan.IncludeSharedLibraryAssets,
            ExcludedContentKinds: plan.ExcludedContentKinds), ct);
        return Task.FromResult<IReadOnlyList<ViewAddedByDto>>(
            counts.Select(count => new ViewAddedByDto(count.ProfileId, count.Name, count.ItemCount)).ToList());
    }
}

public static class ViewTimelineCursorCodec
{
    public static string? Encode(LocalAssetTimelineCursor? cursor)
    {
        if (cursor is null)
        {
            return null;
        }

        var value = string.Create(
            CultureInfo.InvariantCulture,
            $"{cursor.EffectiveAt.UtcTicks}:{cursor.ItemId:N}");
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(value))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static string EncodeOffset(int offset) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"o:{offset}")))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static int DecodeOffset(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return 0;
        }

        try
        {
            var normalized = value.Replace('-', '+').Replace('_', '/');
            normalized = normalized.PadRight(normalized.Length + ((4 - normalized.Length % 4) % 4), '=');
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(normalized));
            if (!decoded.StartsWith("o:", StringComparison.Ordinal)
                || !int.TryParse(decoded.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out var offset))
            {
                throw new FormatException();
            }

            return offset;
        }
        catch (FormatException)
        {
            throw new ArgumentException("The View timeline cursor is invalid.", nameof(value));
        }
    }

    public static LocalAssetTimelineCursor? Decode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            var normalized = value.Replace('-', '+').Replace('_', '/');
            normalized = normalized.PadRight(normalized.Length + ((4 - normalized.Length % 4) % 4), '=');
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(normalized));
            var separator = decoded.IndexOf(':', StringComparison.Ordinal);
            if (separator <= 0
                || !long.TryParse(decoded[..separator], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                || !Guid.TryParseExact(decoded[(separator + 1)..], "N", out var itemId))
            {
                throw new FormatException();
            }

            return new LocalAssetTimelineCursor(new DateTimeOffset(ticks, TimeSpan.Zero), itemId);
        }
        catch (Exception exception) when (exception is FormatException or ArgumentOutOfRangeException)
        {
            throw new ArgumentException("The View timeline cursor is invalid.", nameof(value));
        }
    }
}
