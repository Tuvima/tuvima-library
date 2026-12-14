using Dapper;
using MediaEngine.Api.Security;
using MediaEngine.Application.Display;
using MediaEngine.Contracts.Details;
using MediaEngine.Domain.Authorization;
using Microsoft.AspNetCore.Http;

namespace MediaEngine.Api.Tests;

// Library access v4: a person sees every library in the areas they reach unless it is turned off for their household.
public sealed partial class AuthorizedDisplayProjectionReadServiceTests
{
    private static readonly HashSet<AccountFeatureId> WatchOnly = [AccountFeatureId.Watch];

    private DefaultHttpContext SeedProfileContext(Guid account) =>
        HumanContext(account, ProfileOf(account));

    [Fact]
    public async Task ANewLibrary_IsVisibleToAnAccountWithItsArea_WithNoRowWrittenForIt()
    {
        var account = Guid.NewGuid();
        await CreateHumanAsync(account, WatchOnly, new HashSet<Guid>());
        var brandNewLibrary = Guid.NewGuid();
        var film = await InsertOwnedWorkWithIdAsync(brandNewLibrary, "Brand new film", "Movie");
        var context = SeedProfileContext(account);
        var service = CreateService(context, RealReaders());

        Assert.Equal([film.WorkId], (await service.LoadWorksAsync(default)).Select(row => row.WorkId).ToArray());
        Assert.True((await service.LoadLibraryScopeAsync(default)).Allows(brandNewLibrary));
        Assert.True((await service.LoadLibraryAccessAsync(default)).Allows(brandNewLibrary.ToString("D"), "Movie"));
        Assert.Equal(CatalogueResourceAccess.Allowed,
            await CreateResourceService(context).EvaluateAssetAsync(context, film.AssetId, ApplicationPermissionIds.PlaybackRead));
        using var connection = _database.CreateConnection();
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM household_library_hidden;"));
    }

    [Fact]
    public async Task CollectionAndUniverse_ReadOnlyVisibleMembers_AndIncludeResolvedRuleMatches()
    {
        var account = Guid.NewGuid();
        var hiddenLibrary = Guid.NewGuid();
        await CreateHumanAsync(account, EveryFeature, new HashSet<Guid> { hiddenLibrary });
        var library = Guid.NewGuid();
        var stored = await InsertOwnedWorkWithIdAsync(library, "Stored", "Movies");
        var matched = await InsertOwnedWorkWithIdAsync(library, "Rule match", "Movies");
        var hidden = await InsertOwnedWorkWithIdAsync(hiddenLibrary, "Hidden", "Movies");
        await InsertOwnedWorkWithIdAsync(library, "Unrelated", "Movies");
        var collectionId = Guid.NewGuid();
        using var conn = _database.CreateConnection();
        conn.Execute("""
            INSERT INTO collections(id, display_name, collection_type) VALUES (@collectionId, 'Test', 'Custom');
            INSERT INTO collection_items(id, collection_id, work_id, sort_order)
            VALUES (randomblob(16), @collectionId, @storedId, 0), (randomblob(16), @collectionId, @hiddenId, 1);
            """, new { collectionId, storedId = stored.WorkId, hiddenId = hidden.WorkId });
        var service = CreateService(SeedProfileContext(account), RealReaders());
        var universe = await service.LoadForPageAsync(DetailEntityType.Universe, collectionId, default);
        Assert.Equal(stored.WorkId, Assert.Single(universe).WorkId);
        var collection = await service.LoadForPageAsync(DetailEntityType.Collection, collectionId, default,
            memberIds: [matched.WorkId, hidden.WorkId]);
        Assert.Equal(new HashSet<Guid> { stored.WorkId, matched.WorkId }, collection.Select(row => row.WorkId).ToHashSet());
    }

    [Fact]
    public async Task MergedSeason_OpensOnlyItsShow_WithVisibleSiblings()
    {
        var account = Guid.NewGuid();
        var hiddenLibrary = Guid.NewGuid();
        await CreateHumanAsync(account, EveryFeature, new HashSet<Guid> { hiddenLibrary });
        var episode = await InsertOwnedWorkWithIdAsync(Guid.NewGuid(), "First", "TV");
        var sibling = await InsertOwnedWorkWithIdAsync(Guid.NewGuid(), "Second", "TV");
        var hidden = await InsertOwnedWorkWithIdAsync(hiddenLibrary, "Hidden episode", "TV");
        await InsertOwnedWorkWithIdAsync(Guid.NewGuid(), "Elsewhere", "TV");
        var show = Guid.NewGuid();
        var season = Guid.NewGuid();
        var merged = Guid.NewGuid();
        using var conn = _database.CreateConnection();
        conn.Execute("""
            INSERT INTO works(id, media_type, work_kind, parent_work_id) VALUES
              (@show, 'TV', 'parent', NULL), (@season, 'TV', 'parent', @show), (@second, 'TV', 'parent', @show);
            UPDATE works SET work_kind='child', parent_work_id=@season WHERE id IN (@episode, @hidden);
            UPDATE works SET work_kind='child', parent_work_id=@second WHERE id=@sibling;
            INSERT INTO canonical_values(entity_id,key,value,last_scored_at) VALUES (@merged,'merged_into_work_id',@redirect,CURRENT_TIMESTAMP);
            """, new
        {
            show,
            season,
            second = Guid.NewGuid(),
            episode = episode.WorkId,
            hidden = hidden.WorkId,
            sibling = sibling.WorkId,
            merged,
            redirect = season.ToString("D")
        });
        var service = CreateService(SeedProfileContext(account), RealReaders());
        foreach (var container in new[] { null, show.ToString() })
        {
            var rows = await service.LoadForPageAsync(DetailEntityType.TvSeason, merged, default, container);
            Assert.Equal(new HashSet<Guid> { episode.WorkId, sibling.WorkId }, rows.Select(row => row.WorkId).ToHashSet());
        }
        Assert.Empty(await service.LoadForPageAsync(DetailEntityType.TvSeason, Guid.NewGuid(), default));
    }

    [Fact]
    public async Task AlbumShelf_OnlyReadsRequestedTracksInVisibleLibraries()
    {
        var account = Guid.NewGuid();
        var hiddenLibrary = Guid.NewGuid();
        await CreateHumanAsync(account, EveryFeature, new HashSet<Guid> { hiddenLibrary });
        var visible = await InsertOwnedWorkWithIdAsync(Guid.NewGuid(), "Visible track", "Music");
        var hidden = await InsertOwnedWorkWithIdAsync(hiddenLibrary, "Private track", "Music");
        await InsertOwnedWorkWithIdAsync(Guid.NewGuid(), "Unrelated track", "Music");
        var service = CreateService(SeedProfileContext(account), RealReaders());
        var rows = await service.LoadAlbumTrackRowsAsync(new HashSet<Guid> { visible.WorkId, hidden.WorkId }, default);
        Assert.Equal(visible.AssetId, Assert.Single(rows).AssetId);
    }

    [Fact]
    public async Task ALibraryHiddenFromOneAccount_IsAbsentFromItsListsCountsStreamsAndArtwork_ButStillVisibleToAnotherAccountWithTheSameArea()
    {
        var shownLibrary = Guid.NewGuid();
        var hiddenLibrary = Guid.NewGuid();
        var sam = Guid.NewGuid();
        var other = Guid.NewGuid();
        await CreateHumanAsync(sam, WatchOnly, new HashSet<Guid> { hiddenLibrary });
        await CreateHumanAsync(other, WatchOnly, new HashSet<Guid>());
        var shown = await InsertOwnedWorkWithIdAsync(shownLibrary, "Shown film", "Movie");
        var secret = await InsertOwnedWorkWithIdAsync(hiddenLibrary, "Hidden film", "Movie");
        var samContext = SeedProfileContext(sam);
        var otherContext = SeedProfileContext(other);

        var samService = CreateService(samContext, RealReaders());
        Assert.Equal([shown.WorkId], (await samService.LoadWorksAsync(default)).Select(row => row.WorkId).ToArray());
        Assert.Equal([shown.WorkId], (await samService.LoadVisibleWorkIdsAsync(default)).ToArray());
        Assert.Equal([shown.WorkId], (await samService.LoadWorkLibraryRowsAsync(default)).Select(row => row.WorkId).ToArray());
        Assert.False((await samService.LoadLibraryScopeAsync(default)).Allows(hiddenLibrary));
        Assert.False((await samService.LoadLibraryAccessAsync(default)).Allows(hiddenLibrary.ToString("D"), "Movie"));
        Assert.DoesNotContain(secret.WorkId, (await samService.LoadDetailWorksAsync(secret.WorkId, default)).Select(row => row.WorkId));
        Assert.Empty(await samService.LoadPageRowsAsync(secret.WorkId, DetailRowScope.Item, default));
        Assert.Empty(await samService.LoadPageRowsAsync(secret.WorkId, DetailRowScope.Group, default));

        // The player, the stream and the artwork all ask the same question about the file's library.
        foreach (var permission in new[] { ApplicationPermissionIds.PlaybackRead, ApplicationPermissionIds.ArtworkRead })
        {
            Assert.Equal(CatalogueResourceAccess.Denied,
                await CreateResourceService(samContext).EvaluateAssetAsync(samContext, secret.AssetId, permission));
            Assert.Equal(CatalogueResourceAccess.Allowed,
                await CreateResourceService(samContext).EvaluateAssetAsync(samContext, shown.AssetId, permission));
        }

        var otherService = CreateService(otherContext, RealReaders());
        Assert.Equal(new[] { shown.WorkId, secret.WorkId }.Order(), (await otherService.LoadWorksAsync(default)).Select(row => row.WorkId).Order());
        Assert.Equal(CatalogueResourceAccess.Allowed,
            await CreateResourceService(otherContext).EvaluateAssetAsync(otherContext, secret.AssetId, ApplicationPermissionIds.PlaybackRead));
    }

    [Fact]
    public async Task AnAdministrator_SeesALibrary_EvenWhenAHiddenRowExistsForThem()
    {
        var library = Guid.NewGuid();
        var administrator = Guid.NewGuid();
        await CreateHumanAsync(administrator, EveryFeature, new HashSet<Guid> { library }, administrator: true);
        var film = await InsertOwnedWorkWithIdAsync(library, "Admin film", "Movie");
        var context = SeedProfileContext(administrator);
        var service = CreateService(context, RealReaders());

        Assert.Equal([film.WorkId], (await service.LoadWorksAsync(default)).Select(row => row.WorkId).ToArray());
        Assert.True((await service.LoadLibraryScopeAsync(default)).Allows(library));
        Assert.Equal(CatalogueResourceAccess.Allowed,
            await CreateResourceService(context).EvaluateAssetAsync(context, film.AssetId, ApplicationPermissionIds.PlaybackRead));
    }

    [Fact]
    public async Task AProfileInAHousehold_IsNotAffectedByALibraryHiddenFromAnotherProfileOfTheSameHousehold()
    {
        var shownLibrary = Guid.NewGuid();
        var hiddenLibrary = Guid.NewGuid();
        var primary = Guid.NewGuid();
        var member = Guid.NewGuid();
        await CreateHumanAsync(primary, WatchOnly, new HashSet<Guid> { hiddenLibrary });
        await CreateHumanAsync(member, WatchOnly, new HashSet<Guid>());
        var shown = await InsertOwnedWorkWithIdAsync(shownLibrary, "Shown film", "Movie");
        var other = await InsertOwnedWorkWithIdAsync(hiddenLibrary, "Hidden film", "Movie");

        var primaryService = CreateService(SeedProfileContext(primary), RealReaders());
        Assert.Equal([shown.WorkId], (await primaryService.LoadWorksAsync(default)).Select(row => row.WorkId).ToArray());

        var memberService = CreateService(SeedProfileContext(member), RealReaders());
        Assert.Equal(new[] { shown.WorkId, other.WorkId }.Order(), (await memberService.LoadWorksAsync(default)).Select(row => row.WorkId).Order());
    }

    [Fact]
    public async Task TheHiddenLibrariesAreReadOncePerRequest_AndAChangeIsSeenByTheNextRequest()
    {
        var library = Guid.NewGuid();
        var account = Guid.NewGuid();
        await CreateHumanAsync(account, WatchOnly, new HashSet<Guid>());
        var film = await InsertOwnedWorkWithIdAsync(library, "A film", "Movie");
        var thisRequest = CreateService(SeedProfileContext(account), RealReaders());
        Assert.Equal([film.WorkId], (await thisRequest.LoadWorksAsync(default)).Select(row => row.WorkId).ToArray());

        await HideLibraryFromAsync(account, library);

        // The first request keeps the set it read; the next request reads it again and no longer sees the film.
        Assert.Equal([film.WorkId], (await thisRequest.LoadWorksAsync(default)).Select(row => row.WorkId).ToArray());
        var nextRequest = CreateService(SeedProfileContext(account), RealReaders());
        Assert.Empty(await nextRequest.LoadWorksAsync(default));
    }

    [Fact]
    public async Task AVaultCopyOfAFile_NeverReachesTheViewAllFormatFilter_ForANonAdministrator()
    {
        var shape = await SeedVaultAsync(administrator: false, hasAStaleHiddenRowOnTheVaultLibrary: false);
        var session = NewVaultSession(shape.Account);
        await UnlockVaultAsync(session);
        var scope = await CreateService(VaultContext(shape.Account, session), RealReaders()).LoadLibraryScopeAsync(default);
        var work = Guid.NewGuid();
        IReadOnlyDictionary<(Guid WorkId, Guid LibraryId), IReadOnlySet<string>> formats =
            new Dictionary<(Guid WorkId, Guid LibraryId), IReadOnlySet<string>>
            {
                [(work, shape.NormalLibrary)] = new HashSet<string> { "hd" },
                [(work, shape.VaultLibrary)] = new HashSet<string> { "4k" },
            };

        Assert.False(scope.Allows(shape.VaultLibrary));
        Assert.True(scope.Allows(shape.NormalLibrary));
        var seen = MediaEngine.Application.Display.DisplayFormatReader.ForViewer(formats, new HashSet<Guid> { work }, scope);
        Assert.Equal(["hd"], seen[work].Order());
    }

    [Fact]
    public async Task TheLibraryScopeOfAnAdministrator_IsUnchangedByTheVault()
    {
        var shape = await SeedVaultAsync(administrator: true, hasAStaleHiddenRowOnTheVaultLibrary: false);
        var scope = await CreateService(VaultContext(shape.Account, NewVaultSession(shape.Account)), RealReaders()).LoadLibraryScopeAsync(default);

        Assert.True(scope.Allows(shape.VaultLibrary));
        Assert.True(scope.Allows(shape.NormalLibrary));
    }

    [Fact]
    public async Task Vault_AnAdministratorWithVaultUnlocked_StillOpensVaultFilesThroughTheVaultRules_NotTheLibraryRule()
    {
        // Administrators never went through a library grant for the Vault: the Vault branch of the catalogue rule (unlocked session
        // and the Watch area) decides, and the administrator bypass of the library check is kept. The visibility rule changed neither.
        var shape = await SeedVaultAsync(administrator: true, hasAStaleHiddenRowOnTheVaultLibrary: true);
        var session = NewVaultSession(shape.Account);
        await UnlockVaultAsync(session);
        var context = VaultContext(shape.Account, session);
        var service = CreateService(context, RealReaders());

        Assert.Contains(shape.Secret.AssetId, (await service.LoadAuthorizedAssetsAsync(default)).Select(row => row.AssetId));
        Assert.Equal(CatalogueResourceAccess.Allowed,
            await CreateResourceService(context).EvaluateAssetAsync(context, shape.Secret.AssetId, ApplicationPermissionIds.PlaybackRead));
        Assert.Equal(CatalogueResourceAccess.Allowed,
            await CreateResourceService(context).EvaluateAssetAsync(context, shape.Normal.AssetId, ApplicationPermissionIds.PlaybackRead));
    }
}
