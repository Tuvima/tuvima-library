using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json.Nodes;
using Dapper;
using MediaEngine.Api.DependencyInjection;
using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Security;
using MediaEngine.Application.Security;
using MediaEngine.Contracts.Collections;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using MediaEngine.TestSupport;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Pins what the collection connection point answers for the routes the other collection tests do not reach (health pass WP19 file 2,
/// D8): the same requests give the same status codes and bodies before and after the logic moved into services. Real route table, real
/// route policy, real data store; only who is calling is faked.
/// </summary>
public sealed class CollectionConnectionPointPinTests : IDisposable
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_collection_pins_{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _database;
    private readonly Guid _library = Guid.NewGuid();
    private readonly FixedVaultLibraries _vault = new();
    private readonly Guid _account = Guid.NewGuid();
    private readonly Guid _me = Guid.NewGuid();
    private readonly Guid _someoneElse = Guid.NewGuid();

    public CollectionConnectionPointPinTests()
    {
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        ReadyWorks.TreatEveryWorkAsReady(_database);
        SeedProfile(_me, "Me");
        SeedProfile(_someoneElse, "Someone else");
    }

    // ── The lists and the links between collections ─────────────────────────

    [Fact]
    public async Task TheCollectionList_HoldsEveryCollectionWithAVisibleWork_AndLeavesTheOthersOut()
    {
        var series = SeedStructural("Dune Novels", "Series", parent: null, SeedWork("Dune", mediaType: "Books"));
        SeedStructural("Empty Shelf", "Series", parent: null);
        await using var app = await StartAsync(Caller.Administrator);

        var (status, body) = await GetAsync(app, "/collections");

        Assert.Equal(HttpStatusCode.OK, status);
        var list = body!.AsArray();
        var item = Assert.Single(list);
        Assert.Equal(series, item!["id"]!.GetValue<Guid>());
        Assert.Equal("Dune Novels", item["display_name"]!.GetValue<string>());
        Assert.Single(item["works"]!.AsArray());
    }

    [Fact]
    public async Task TheSearch_FindsAVisibleWorkByTitle_AndAnEmptySearchFindsNothing()
    {
        SeedWork("Arrival");
        await using var app = await StartAsync(Caller.Administrator);

        var (hitStatus, hit) = await GetAsync(app, "/collections/search?q=Arrival");
        var (missStatus, miss) = await GetAsync(app, "/collections/search?q=zzzzzz");

        Assert.Equal(HttpStatusCode.OK, hitStatus);
        Assert.NotNull(hit!.AsArray());
        Assert.Equal(HttpStatusCode.OK, missStatus);
        Assert.Empty(miss!.AsArray());
    }

    [Fact]
    public async Task TheParents_ListEachParentOnceWithItsChildCountMediaTypesAndTotalWorks()
    {
        var parent = SeedStructural("Dune", "Universe", parent: null);
        var child = SeedStructural("Dune Novels", "Series", parent, SeedWork("Dune", mediaType: "Books"), SeedWork("Messiah", mediaType: "Books"));
        SeedStructural("Dune Films", "Series", parent, SeedWork("Dune Part One", mediaType: "Movies"));
        SeedWorkInto(parent, SeedWork("Dune Universe", mediaType: "Books"));
        await using var app = await StartAsync(Caller.Administrator);

        var (status, body) = await GetAsync(app, "/collections/parents");

        Assert.Equal(HttpStatusCode.OK, status);
        var item = Assert.Single(body!.AsArray());
        Assert.Equal(parent, item!["id"]!.GetValue<Guid>());
        Assert.Equal(2, item["child_collection_count"]!.GetValue<int>());
        Assert.Equal(3, item["total_works"]!.GetValue<int>());
        Assert.Equal("Books, Movies", item["media_types"]!.GetValue<string>());
        Assert.NotEqual(Guid.Empty, child);
    }

    [Fact]
    public async Task TheChildren_ListTheChildCollectionsOfAParent()
    {
        var parent = SeedStructural("Dune", "Universe", parent: null);
        var child = SeedStructural("Dune Novels", "Series", parent, SeedWork("Dune", mediaType: "Books"));
        SeedWorkInto(parent, SeedWork("Dune Universe", mediaType: "Books"));
        await using var app = await StartAsync(Caller.Administrator);

        var (status, body) = await GetAsync(app, $"/collections/{parent}/children");

        Assert.Equal(HttpStatusCode.OK, status);
        var item = Assert.Single(body!.AsArray());
        Assert.Equal(child, item!["id"]!.GetValue<Guid>());
        Assert.Equal("Dune Novels", item["displayName"]!.GetValue<string>());
    }

    [Fact]
    public async Task TheParent_IsNamedForAChild_IsNullForAParentlessOne_AndNotFoundForAnUnknownOne()
    {
        var parent = SeedStructural("Dune", "Universe", parent: null);
        var child = SeedStructural("Dune Novels", "Series", parent, SeedWork("Dune", mediaType: "Books"));
        SeedWorkInto(parent, SeedWork("Dune Universe", mediaType: "Books"));
        await using var app = await StartAsync(Caller.Administrator);

        var (childStatus, childBody) = await GetAsync(app, $"/collections/{child}/parent");
        var (parentStatus, parentBody) = await GetAsync(app, $"/collections/{parent}/parent");
        var (missingStatus, _) = await GetAsync(app, $"/collections/{Guid.NewGuid()}/parent");

        Assert.Equal(HttpStatusCode.OK, childStatus);
        Assert.Equal(parent, childBody!["parentCollection"]!["id"]!.GetValue<Guid>());
        Assert.Equal(HttpStatusCode.OK, parentStatus);
        Assert.Null(parentBody!["parentCollection"]);
        Assert.Equal(HttpStatusCode.NotFound, missingStatus);
    }

    [Fact]
    public async Task TheRelatedCollections_AreFoundBySharedSeries_AndAnUnknownCollectionIsNotFound()
    {
        var one = SeedStructural("Dune Novels", "Series", parent: null, SeedWork("Dune", mediaType: "Books", series: "Dune Saga"));
        var two = SeedStructural("Dune Sequels", "Series", parent: null, SeedWork("Messiah", mediaType: "Books", series: "Dune Saga"));
        await using var app = await StartAsync(Caller.Administrator);

        var (status, body) = await GetAsync(app, $"/collections/{one}/related");
        var (missingStatus, _) = await GetAsync(app, $"/collections/{Guid.NewGuid()}/related");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Same Series", body!["reason"]!.GetValue<string>());
        Assert.Equal("More in Dune Saga", body["section_title"]!.GetValue<string>());
        Assert.Equal(two, Assert.Single(body["collections"]!.AsArray())!["id"]!.GetValue<Guid>());
        Assert.Equal(HttpStatusCode.NotFound, missingStatus);
    }

    [Fact]
    public async Task TheRelatedCollections_SayRelatedMediaWhenNothingIsShared()
    {
        var one = SeedStructural("Dune Novels", "Series", parent: null, SeedWork("Dune", mediaType: "Books"));
        await using var app = await StartAsync(Caller.Administrator);

        var (status, body) = await GetAsync(app, $"/collections/{one}/related");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Related media", body!["section_title"]!.GetValue<string>());
        Assert.Empty(body["collections"]!.AsArray());
    }

    // ── The group reads ──────────────────────────────────────────────────────

    [Fact]
    public async Task TheGroupDetail_NamesTheCollectionAndItsVisibleWorks_AndAnUnknownOrEmptyOneIsNotFound()
    {
        var series = SeedStructural("Dune Novels", "Series", parent: null, SeedWork("Dune", mediaType: "Books"), SeedWork("Messiah", mediaType: "Books"));
        var empty = SeedStructural("Empty Shelf", "Series", parent: null);
        await using var app = await StartAsync(Caller.Administrator);

        var (status, body) = await GetAsync(app, $"/collections/{series}/group-detail");
        var (missingStatus, _) = await GetAsync(app, $"/collections/{Guid.NewGuid()}/group-detail");
        var (emptyStatus, _) = await GetAsync(app, $"/collections/{empty}/group-detail");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Dune Novels", body!["display_name"]!.GetValue<string>());
        Assert.Equal("Books", body["primary_media_type"]!.GetValue<string>());
        Assert.Equal(2, body["total_items"]!.GetValue<int>());
        Assert.Equal(2, body["works"]!.AsArray().Count);
        Assert.Equal(HttpStatusCode.NotFound, missingStatus);
        Assert.Equal(HttpStatusCode.NotFound, emptyStatus);
    }

    [Fact]
    public async Task TheArtistDetailByName_NeedsAName_AndAnUnknownArtistAnswersAnEmptyMusicDetail()
    {
        await using var app = await StartAsync(Caller.Administrator);

        var (missingStatus, _) = await GetAsync(app, "/collections/artist-detail-by-name");
        var (status, body) = await GetAsync(app, "/collections/artist-detail-by-name?artistName=Nobody");

        Assert.Equal(HttpStatusCode.BadRequest, missingStatus);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Nobody", body!["display_name"]!.GetValue<string>());
        Assert.Equal("Music", body["primary_media_type"]!.GetValue<string>());
        Assert.Equal(0, body["total_items"]!.GetValue<int>());
        Assert.Empty(body["seasons"]!.AsArray());
    }

    [Fact]
    public async Task TheSystemViewDetail_NeedsAFieldAndAValue_AndGroupsTheMatchingWorks()
    {
        SeedWork("Dune", mediaType: "Books", series: "Dune Saga");
        await using var app = await StartAsync(Caller.Administrator);

        var (missingStatus, _) = await GetAsync(app, "/collections/system-view-detail?groupField=series");
        var (status, body) = await GetAsync(app, "/collections/system-view-detail?groupField=series&groupValue=Dune%20Saga&mediaType=Books");
        var (otherStatus, other) = await GetAsync(app, "/collections/system-view-detail?groupField=series&groupValue=Nothing&mediaType=Books");

        Assert.Equal(HttpStatusCode.BadRequest, missingStatus);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Dune Saga", body!["display_name"]!.GetValue<string>());
        Assert.Equal("Books", body["primary_media_type"]!.GetValue<string>());
        Assert.Equal(1, body["total_items"]!.GetValue<int>());
        Assert.Single(body["works"]!.AsArray());
        Assert.Equal(HttpStatusCode.OK, otherStatus);
        Assert.Equal(0, other!["total_items"]!.GetValue<int>());
    }

    [Fact]
    public async Task TheContentGroups_ListTheStructuralCollectionsThatHoldVisibleWorks()
    {
        SeedStructural("Dune Novels", "ContentGroup", parent: null, SeedWork("Dune", mediaType: "Books"), SeedWork("Messiah", mediaType: "Books"));
        SeedStructural("Empty Shelf", "ContentGroup", parent: null);
        await using var app = await StartAsync(Caller.Administrator);

        var (status, body) = await GetAsync(app, "/collections/content-groups");

        Assert.Equal(HttpStatusCode.OK, status);
        var item = Assert.Single(body!.AsArray());
        Assert.Equal("Dune Novels", item!["display_name"]!.GetValue<string>());
        Assert.Equal("Books", item["primary_media_type"]!.GetValue<string>());
        Assert.Equal(2, item["work_count"]!.GetValue<int>());
    }

    [Fact]
    public async Task TheContentGroups_MixedSeriesExposesOnlyEligibleFormatShelvesAlongsideTheCollection()
    {
        SeedStructural("The Expanse", "Series", parent: null,
            SeedWork("Book one", mediaType: "Books"), SeedWork("Book two", mediaType: "Books"),
            SeedWork("Audio one", mediaType: "Audiobooks"), SeedWork("Audio two", mediaType: "Audiobooks"),
            SeedWork("Adaptation", mediaType: "TV"));
        await using var app = await StartAsync(Caller.Administrator);

        var (status, body) = await GetAsync(app, "/collections/content-groups");

        Assert.Equal(HttpStatusCode.OK, status);
        var groups = body!.AsArray().ToDictionary(item => item!["primary_media_type"]!.GetValue<string>(),
            item => item!["work_count"]!.GetValue<int>());
        Assert.Equal(3, groups.Count);
        Assert.Equal(5, groups["CrossMedia"]);
        Assert.Equal(2, groups["Books"]);
        Assert.Equal(2, groups["Audiobooks"]);
    }

    // ── The catalogue reads ──────────────────────────────────────────────────

    [Fact]
    public async Task TheCatalog_ListsTheCollectionsTheViewerSees()
    {
        var mine = SeedCollection("Mine", "Custom", ownerProfile: _me, SeedWork("Arrival"));
        await using var app = await StartAsync(Caller.Administrator);

        var (status, body) = await GetAsync(app, "/collections/catalog");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(body!.AsArray(), item => item!["id"]!.GetValue<Guid>() == mine);
    }

    [Fact]
    public async Task TheSummary_DescribesAVisibleCollection_AndAnUnknownOneIsNotFound()
    {
        var mine = SeedCollection("Mine", "Custom", ownerProfile: _me, SeedWork("Arrival"));
        await using var app = await StartAsync(Caller.Administrator);

        var (status, body) = await GetAsync(app, $"/collections/{mine}/summary");
        var (missingStatus, _) = await GetAsync(app, $"/collections/{Guid.NewGuid()}/summary");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(mine, body!["id"]!.GetValue<Guid>());
        Assert.Equal(HttpStatusCode.NotFound, missingStatus);
    }

    [Fact]
    public async Task TheItems_ListTheCuratedItems_AndAnUnknownCollectionIsNotFound()
    {
        var mine = SeedCollection("Mine", "Custom", ownerProfile: _me, SeedWork("Arrival"), SeedWork("Dune"));
        await using var app = await StartAsync(Caller.Administrator);

        var (status, body) = await GetAsync(app, $"/collections/{mine}/items");
        var (limitedStatus, limited) = await GetAsync(app, $"/collections/{mine}/items?limit=1");
        var (missingStatus, _) = await GetAsync(app, $"/collections/{Guid.NewGuid()}/items");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(2, body!.AsArray().Count);
        Assert.Equal(HttpStatusCode.OK, limitedStatus);
        Assert.Single(limited!.AsArray());
        Assert.Equal(HttpStatusCode.NotFound, missingStatus);
    }

    [Fact]
    public async Task TheMediaLookup_FindsOwnedMedia_LeavesOutWhatTheCollectionHolds_AndRefusesAnUnknownCollection()
    {
        var held = SeedWork("Arrival");
        SeedWork("Dune");
        var mine = SeedCollection("Mine", "Custom", ownerProfile: _me, held);
        await using var app = await StartAsync(Caller.Administrator);

        var (allStatus, all) = await GetAsync(app, "/collections/media-lookup");
        var (leftOverStatus, leftOver) = await GetAsync(app, $"/collections/media-lookup?collectionId={mine}");
        var (missingStatus, _) = await GetAsync(app, $"/collections/media-lookup?collectionId={Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.OK, allStatus);
        Assert.Equal(2, all!.AsArray().Count);
        Assert.Equal(HttpStatusCode.OK, leftOverStatus);
        Assert.Equal(2, leftOver!.AsArray().Count);
        Assert.Equal(HttpStatusCode.NotFound, missingStatus);
    }

    [Fact]
    public async Task TheMediaLookup_ForbidsACollectionThePersonCannotSee()
    {
        var theirs = SeedCollection("Theirs", "Custom", ownerProfile: _someoneElse, SeedWork("Arrival"));
        await using var app = await StartAsync(Caller.Adult);

        var (status, _) = await GetAsync(app, $"/collections/media-lookup?collectionId={theirs}");

        Assert.Equal(HttpStatusCode.Forbidden, status);
    }

    // ── The artwork routes ───────────────────────────────────────────────────

    [Fact]
    public async Task TheArtworkRead_RefusesAnUnknownCollection_ABadSlot_AndASlotWithNoPicture()
    {
        var mine = SeedCollection("Mine", "Custom", ownerProfile: _me, SeedWork("Arrival"));
        await using var app = await StartAsync(Caller.Administrator);

        var (missingStatus, _) = await GetAsync(app, $"/collections/{Guid.NewGuid()}/artwork/poster");
        var (badSlotStatus, _) = await GetAsync(app, $"/collections/{mine}/artwork/banner");
        var (emptyStatus, empty) = await GetAsync(app, $"/collections/{mine}/artwork/poster");

        Assert.Equal(HttpStatusCode.NotFound, missingStatus);
        Assert.Equal(HttpStatusCode.BadRequest, badSlotStatus);
        Assert.Equal(HttpStatusCode.NotFound, emptyStatus);
        Assert.Contains("has no poster artwork", empty!["detail"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheArtworkRead_ServesThePictureTheCollectionHolds_WithItsTypeAndFileName()
    {
        var mine = SeedCollection("Mine", "Custom", ownerProfile: _me, SeedWork("Arrival"));
        var path = Path.Combine(Path.GetTempPath(), $"tuvima_collection_pin_{Guid.NewGuid():N}.png");
        await File.WriteAllBytesAsync(path, [1, 2, 3, 4]);
        try
        {
            Execute("UPDATE collections SET cover_artwork_path = @path, cover_artwork_mime_type = 'image/png' WHERE id = @mine", new { path, mine });
            await using var app = await StartAsync(Caller.Administrator);

            using var response = await app.Client.GetAsync($"/collections/{mine}/artwork/poster");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("image/png", response.Content.Headers.ContentType!.MediaType);
            Assert.Equal(Path.GetFileName(path), response.Content.Headers.ContentDisposition!.FileName);
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, await response.Content.ReadAsByteArrayAsync());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task TheArtworkUpload_RefusesBadRequestsInOrder_BeforeAnythingIsStored()
    {
        var mine = SeedCollection("Mine", "Custom", ownerProfile: _me, SeedWork("Arrival"));
        await using var app = await StartAsync(Caller.Administrator);

        using var missing = await app.Client.PostAsync($"/collections/{Guid.NewGuid()}/artwork/poster", Form(null, "a.png", "image/png"));
        using var badSlot = await app.Client.PostAsync($"/collections/{mine}/artwork/banner", Form([1], "a.png", "image/png"));
        using var notAForm = await app.Client.PostAsync($"/collections/{mine}/artwork/poster", new StringContent("x"));
        using var noFile = await app.Client.PostAsync($"/collections/{mine}/artwork/poster", Form(null, "a.png", "image/png"));
        using var tooBig = await app.Client.PostAsync($"/collections/{mine}/artwork/poster", Form(new byte[5 * 1024 * 1024 + 1], "a.png", "image/png"));
        using var notAnImage = await app.Client.PostAsync($"/collections/{mine}/artwork/poster", Form([1], "a.gif", "image/gif"));
        using var jpegLogo = await app.Client.PostAsync($"/collections/{mine}/artwork/logo", Form([1], "a.jpg", "image/jpeg"));

        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, badSlot.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, notAForm.StatusCode);
        Assert.Contains("multipart", await notAForm.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, noFile.StatusCode);
        Assert.Contains("No file uploaded", await noFile.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, tooBig.StatusCode);
        Assert.Contains("5 MB", await tooBig.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, notAnImage.StatusCode);
        Assert.Contains("JPEG or PNG", await notAnImage.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, jpegLogo.StatusCode);
        Assert.Contains("transparent PNG", await jpegLogo.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheArtworkUpload_IsRefusedForAnotherProfilesCollection()
    {
        var theirs = SeedCollection("Theirs", "Custom", ownerProfile: _someoneElse, SeedWork("Arrival"));
        await using var app = await StartAsync(Caller.Adult);

        using var response = await app.Client.PostAsync($"/collections/{theirs}/artwork/poster", Form([1], "a.png", "image/png"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task TheArtworkClear_RefusesABadSlot_AndAnUnknownCollection_AndClearsTheSlotOtherwise()
    {
        var mine = SeedCollection("Mine", "Custom", ownerProfile: _me, SeedWork("Arrival"));
        Execute("UPDATE collections SET cover_artwork_path = 'x.png', cover_artwork_mime_type = 'image/png' WHERE id = @mine", new { mine });
        await using var app = await StartAsync(Caller.Administrator);

        using var missing = await app.Client.DeleteAsync($"/collections/{Guid.NewGuid()}/artwork/poster");
        using var badSlot = await app.Client.DeleteAsync($"/collections/{mine}/artwork/banner");
        using var cleared = await app.Client.DeleteAsync($"/collections/{mine}/artwork/poster");

        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, badSlot.StatusCode);
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Null(Scalar<string?>("SELECT cover_artwork_path FROM collections WHERE id = @mine", new { mine }));
    }

    // ── Changing one collection ──────────────────────────────────────────────

    [Fact]
    public async Task TheDisplayOverrides_SaveATitleAndDescription_AndRefuseWhatIsNotAllowed()
    {
        var mine = SeedCollection("Mine", "Custom", ownerProfile: _me, SeedWork("Arrival"));
        var series = SeedStructural("Dune Novels", "Series", parent: null, SeedWork("Dune", mediaType: "Books"));
        await using var app = await StartAsync(Caller.Administrator);

        using var saved = await app.Client.PutAsJsonAsync(
            $"/collections/{mine}/display-overrides",
            new MediaEngine.Contracts.Items.ItemDisplayOverridesRequest { Fields = new Dictionary<string, string> { ["title"] = "Better name" } });
        using var otherField = await app.Client.PutAsJsonAsync(
            $"/collections/{mine}/display-overrides",
            new MediaEngine.Contracts.Items.ItemDisplayOverridesRequest { Fields = new Dictionary<string, string> { ["genre"] = "x" } });
        using var none = await app.Client.PutAsJsonAsync(
            $"/collections/{mine}/display-overrides",
            new MediaEngine.Contracts.Items.ItemDisplayOverridesRequest { Fields = new Dictionary<string, string>() });
        using var aSeries = await app.Client.PutAsJsonAsync(
            $"/collections/{series}/display-overrides",
            new MediaEngine.Contracts.Items.ItemDisplayOverridesRequest { Fields = new Dictionary<string, string> { ["title"] = "Nope" } });
        using var unknown = await app.Client.PutAsJsonAsync(
            $"/collections/{Guid.NewGuid()}/display-overrides",
            new MediaEngine.Contracts.Items.ItemDisplayOverridesRequest { Fields = new Dictionary<string, string> { ["title"] = "Nope" } });

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Contains("Better name", Scalar<string?>("SELECT display_overrides_json FROM collections WHERE id = @mine", new { mine }), StringComparison.Ordinal);
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM system_activity WHERE entity_id = @mine", new { mine }));
        Assert.Equal(HttpStatusCode.BadRequest, otherField.StatusCode);
        Assert.Contains("title and description only", await otherField.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, aSeries.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task TheEnabledAndFeaturedSwitches_ChangeTheCollection_ForItsOwner_AndRefuseSomeoneElse()
    {
        var mine = SeedCollection("Mine", "Custom", ownerProfile: _me, SeedWork("Arrival"));
        var theirs = SeedCollection("Theirs", "Custom", ownerProfile: _someoneElse, SeedWork("Dune"));
        await using var app = await StartAsync(Caller.Adult);

        using var disabled = await app.Client.PutAsJsonAsync($"/collections/{mine}/enabled", new { enabled = false });
        using var featured = await app.Client.PutAsJsonAsync($"/collections/{mine}/featured", new { featured = true });
        using var refusedEnabled = await app.Client.PutAsJsonAsync($"/collections/{theirs}/enabled", new { enabled = false });
        using var refusedFeatured = await app.Client.PutAsJsonAsync($"/collections/{theirs}/featured", new { featured = true });
        using var unknown = await app.Client.PutAsJsonAsync($"/collections/{Guid.NewGuid()}/enabled", new { enabled = false });

        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        Assert.Equal(HttpStatusCode.OK, featured.StatusCode);
        Assert.Equal(0, Scalar<int>("SELECT is_enabled FROM collections WHERE id = @mine", new { mine }));
        Assert.Equal(1, Scalar<int>("SELECT is_featured FROM collections WHERE id = @mine", new { mine }));
        Assert.Equal(HttpStatusCode.Forbidden, refusedEnabled.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, refusedFeatured.StatusCode);
        Assert.Equal(1, Scalar<int>("SELECT is_enabled FROM collections WHERE id = @theirs", new { theirs }));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task TheDelete_DisablesACollection_RefusesABrowseOnlyOne_AndSomeoneElsesOne()
    {
        var mine = SeedCollection("Mine", "Custom", ownerProfile: _me, SeedWork("Arrival"));
        var theirs = SeedCollection("Theirs", "Custom", ownerProfile: _someoneElse, SeedWork("Dune"));
        var series = SeedStructural("Dune Novels", "Series", parent: null, SeedWork("Messiah", mediaType: "Books"));
        await using var app = await StartAsync(Caller.Adult);

        using var deleted = await app.Client.DeleteAsync($"/collections/{mine}");
        using var refused = await app.Client.DeleteAsync($"/collections/{theirs}");
        using var browseOnly = await app.Client.DeleteAsync($"/collections/{series}");
        using var unknown = await app.Client.DeleteAsync($"/collections/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        Assert.Equal(0, Scalar<int>("SELECT is_enabled FROM collections WHERE id = @mine", new { mine }));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, browseOnly.StatusCode);
        Assert.Contains("browse-only", await browseOnly.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task TheItemRemoval_RemovesAnItem_RefusesAnUnknownItem_AndKeepsTheLastItemOfACuratedCollection()
    {
        var first = SeedWork("Arrival");
        var second = SeedWork("Dune");
        var mine = SeedCollection("Mine", "Custom", ownerProfile: _me, first, second);
        var items = Items(mine);
        await using var app = await StartAsync(Caller.Administrator);

        using var removed = await app.Client.DeleteAsync($"/collections/{mine}/items/{items[0]}");
        using var unknownItem = await app.Client.DeleteAsync($"/collections/{mine}/items/{Guid.NewGuid()}");
        using var last = await app.Client.DeleteAsync($"/collections/{mine}/items/{items[1]}");
        using var unknownCollection = await app.Client.DeleteAsync($"/collections/{Guid.NewGuid()}/items/{items[1]}");

        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknownItem.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, last.StatusCode);
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM collection_items WHERE collection_id = @mine", new { mine }));
        Assert.Equal(HttpStatusCode.NotFound, unknownCollection.StatusCode);
    }

    [Fact]
    public async Task TheItemAdd_RefusesWhatItCannotAdd_AndSaysHowManyWereAddedAndAlreadyThere()
    {
        var first = SeedWork("Arrival");
        var second = SeedWork("Dune");
        var mine = SeedCollection("Mine", "Custom", ownerProfile: _me, first);
        var series = SeedStructural("Dune Novels", "Series", parent: null, SeedWork("Messiah", mediaType: "Books"));
        await using var app = await StartAsync(Caller.Administrator);

        using var added = await app.Client.PostAsJsonAsync($"/collections/{mine}/items", new CollectionItemAddRequest { WorkIds = [first, second] });
        using var nothing = await app.Client.PostAsJsonAsync($"/collections/{mine}/items", new CollectionItemAddRequest());
        using var browseOnly = await app.Client.PostAsJsonAsync($"/collections/{series}/items", new CollectionItemAddRequest { WorkId = first });
        using var unknown = await app.Client.PostAsJsonAsync($"/collections/{Guid.NewGuid()}/items", new CollectionItemAddRequest { WorkId = first });

        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        var body = JsonNode.Parse(await added.Content.ReadAsStringAsync())!;
        Assert.Equal(1, body["added"]!.GetValue<int>());
        Assert.Equal(1, body["already_there"]!.GetValue<int>());
        Assert.Equal(HttpStatusCode.BadRequest, nothing.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, browseOnly.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    // ── The preview, the field values and the placements ────────────────────

    [Fact]
    public async Task ThePreview_AnEmptyRuleMatchesNothing_AndARuleCountsTheOwnedMediaItMatches()
    {
        SeedWork("Arrival");
        SeedWork("Dune", mediaType: "Books");
        await using var app = await StartAsync(Caller.Administrator);

        using var empty = await app.Client.PostAsJsonAsync("/collections/preview", new CollectionPreviewRequest());
        using var rule = await app.Client.PostAsJsonAsync("/collections/preview", new CollectionPreviewRequest
        {
            RuleDefinition = new CollectionRuleDefinitionDto
            {
                Groups =
                [
                    new CollectionRuleGroupDto
                    {
                        Conditions = [new CollectionRulePredicateDto { Field = "media_type", Op = "equals", Value = "Books" }],
                    },
                ],
            },
        });

        Assert.Equal(HttpStatusCode.OK, empty.StatusCode);
        var emptyBody = JsonNode.Parse(await empty.Content.ReadAsStringAsync())!;
        Assert.Equal(0, emptyBody["count"]!.GetValue<int>());
        Assert.Equal(HttpStatusCode.OK, rule.StatusCode);
        var ruleBody = JsonNode.Parse(await rule.Content.ReadAsStringAsync())!;
        Assert.Equal(1, ruleBody["count"]!.GetValue<int>());
        Assert.False(ruleBody["uses_per_profile_fields"]!.GetValue<bool>());
    }

    [Fact]
    public async Task TheFieldValues_ListValuesForAField_AndTheEntityValuesRefuseAFieldThatIsNotEntityBacked()
    {
        SeedWork("Arrival");
        await using var app = await StartAsync(Caller.Administrator);

        var (status, body) = await GetAsync(app, "/collections/field-values/media_type");
        var (entityStatus, _) = await GetAsync(app, "/collections/entity-field-values/title");
        var (libraryStatus, library) = await GetAsync(app, "/collections/entity-field-values/library");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.NotNull(body);
        Assert.Equal(HttpStatusCode.BadRequest, entityStatus);
        Assert.Equal(HttpStatusCode.OK, libraryStatus);
        Assert.Empty(library!.AsArray());
    }

    [Fact]
    public async Task TheFieldValues_AreForAdministratorsAndAdultsOnly()
    {
        await using var app = await StartAsync(Caller.Kid);

        var (status, _) = await GetAsync(app, "/collections/field-values/media_type");

        Assert.Equal(HttpStatusCode.Forbidden, status);
    }

    [Fact]
    public async Task ThePlacements_AreListedAndReplacedWithTheNewSetOnly()
    {
        var mine = SeedCollection("Mine", "Custom", ownerProfile: _me, SeedWork("Arrival"));
        await using var app = await StartAsync(Caller.Administrator);

        using var first = await app.Client.PutAsJsonAsync(
            $"/collections/{mine}/placements",
            new[] { new CollectionPlacementRequest { Location = "home", Position = 0 }, new CollectionPlacementRequest { Location = "watch", Position = 1 } });
        using var second = await app.Client.PutAsJsonAsync(
            $"/collections/{mine}/placements", new[] { new CollectionPlacementRequest { Location = "read", Position = 2 } });
        var (status, body) = await GetAsync(app, $"/collections/{mine}/placements");
        using var unknown = await app.Client.PutAsJsonAsync(
            $"/collections/{Guid.NewGuid()}/placements", new[] { new CollectionPlacementRequest { Location = "home", Position = 0 } });

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(HttpStatusCode.OK, status);
        var placement = Assert.Single(body!.AsArray());
        Assert.Equal("read", placement!["location"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task ACreate_ThatCannotBeAnswered_IsRefusedInTheSameOrderAsBefore()
    {
        var work = SeedWork("Arrival");
        await using var app = await StartAsync(Caller.Administrator);

        using var noName = await app.Client.PostAsJsonAsync("/collections", new CollectionCreateRequest { Name = " ", CollectionType = "Custom", WorkIds = [work] });
        using var badShowOn = await app.Client.PostAsJsonAsync("/collections", new CollectionCreateRequest { Name = "A", CollectionType = "Custom", ShowOn = ["moon"], WorkIds = [work] });
        using var browseOnly = await app.Client.PostAsJsonAsync("/collections", new CollectionCreateRequest { Name = "A", CollectionType = "Series", WorkIds = [work] });
        using var empty = await app.Client.PostAsJsonAsync("/collections", new CollectionCreateRequest { Name = "A", CollectionType = "Custom" });
        using var created = await app.Client.PostAsJsonAsync("/collections", new CollectionCreateRequest { Name = "A", CollectionType = "Custom", WorkIds = [work] });

        Assert.Equal(HttpStatusCode.BadRequest, noName.StatusCode);
        Assert.Contains("name is required", await noName.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, badShowOn.StatusCode);
        Assert.Contains("Show on can be", await badShowOn.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, browseOnly.StatusCode);
        Assert.Contains("reserved for browse-only", await browseOnly.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Contains("at least one item", await empty.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = JsonNode.Parse(await created.Content.ReadAsStringAsync())!["id"]!.GetValue<Guid>();
        Assert.Equal($"/collections/{id}", created.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task AnUpdate_ThatCannotBeAnswered_IsRefusedInTheSameOrderAsBefore()
    {
        var work = SeedWork("Arrival");
        var mine = SeedCollection("Mine", "Custom", ownerProfile: _me, work);
        var series = SeedStructural("Dune Novels", "Series", parent: null, SeedWork("Dune", mediaType: "Books"));
        await using var app = await StartAsync(Caller.Administrator);

        using var badShowOn = await app.Client.PutAsJsonAsync($"/collections/{mine}", new CollectionUpdateRequest { ShowOn = ["moon"] });
        using var unknown = await app.Client.PutAsJsonAsync($"/collections/{Guid.NewGuid()}", new CollectionUpdateRequest { Name = "x" });
        using var browseOnly = await app.Client.PutAsJsonAsync($"/collections/{series}", new CollectionUpdateRequest { Name = "x" });
        using var smartWithoutRules = await app.Client.PutAsJsonAsync($"/collections/{mine}", new CollectionUpdateRequest { MembershipMode = "Smart" });
        using var renamed = await app.Client.PutAsJsonAsync($"/collections/{mine}", new CollectionUpdateRequest { Name = "Renamed", ShowOn = ["home", "watch"] });

        Assert.Equal(HttpStatusCode.BadRequest, badShowOn.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, browseOnly.StatusCode);
        Assert.Contains("browse-only", await browseOnly.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, smartWithoutRules.StatusCode);
        Assert.Contains("Smart membership", await smartWithoutRules.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        Assert.Equal("Renamed", Scalar<string>("SELECT display_name FROM collections WHERE id = @mine", new { mine }));
    }

    // ── The Vault refusals: a Vault title never goes into a collection other people can see ──

    private const string VaultRefusal = "Vault titles can only be added to a collection that only you see.";

    [Fact]
    public async Task TheItemAdd_RefusesAVaultTitleForASharedCollection_WritesNothing_AndStillAddsItToAPrivateOne()
    {
        var kept = SeedWork("Arrival");
        var secret = SeedWork("Hidden");
        _vault.VaultEntities.Add(secret);
        var shared = SeedCollection("Shared", "Custom", ownerProfile: null, kept);
        var mine = SeedCollection("Mine", "Custom", ownerProfile: _me, kept);
        await using var app = await StartAsync(Caller.Administrator);

        using var refused = await app.Client.PostAsJsonAsync($"/collections/{shared}/items", new CollectionItemAddRequest { WorkIds = [kept, secret] });
        var members = Scalar<int>("SELECT COUNT(*) FROM collection_items WHERE collection_id = @shared", new { shared });
        using var allowed = await app.Client.PostAsJsonAsync($"/collections/{mine}/items", new CollectionItemAddRequest { WorkId = secret });

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Contains(VaultRefusal, await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(1, members);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    [Fact]
    public async Task ACreate_RefusesAVaultTitleForASharedCollection_CreatesNothing_AndStillCreatesAPrivateOne()
    {
        var secret = SeedWork("Hidden");
        _vault.VaultEntities.Add(secret);
        await using var app = await StartAsync(Caller.Administrator);

        using var refused = await app.Client.PostAsJsonAsync("/collections", new CollectionCreateRequest
        {
            Name = "Shared hidden",
            CollectionType = "Custom",
            OwnerKind = "Library",
            Audience = "Everyone",
            WorkIds = [secret],
        });
        var created = Scalar<int>("SELECT COUNT(*) FROM collections WHERE display_name = 'Shared hidden'");
        using var allowed = await app.Client.PostAsJsonAsync("/collections", new CollectionCreateRequest { Name = "Mine hidden", CollectionType = "Custom", WorkIds = [secret] });

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Contains(VaultRefusal, await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(0, created);
        Assert.Equal(HttpStatusCode.Created, allowed.StatusCode);
    }

    [Fact]
    public async Task AnUpdate_RefusesAVaultTitleForASharedCollection_ChangesNothing()
    {
        var kept = SeedWork("Arrival");
        var secret = SeedWork("Hidden");
        _vault.VaultEntities.Add(secret);
        var shared = SeedCollection("Shared", "Custom", ownerProfile: null, kept);
        await using var app = await StartAsync(Caller.Administrator);

        using var refused = await app.Client.PutAsJsonAsync($"/collections/{shared}", new CollectionUpdateRequest { Name = "Renamed", WorkIds = [secret] });
        var name = Scalar<string>("SELECT display_name FROM collections WHERE id = @shared", new { shared });

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Contains(VaultRefusal, await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal("Shared", name);
        Assert.Single(Items(shared));
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private enum Caller { Adult, Administrator, Kid }

    private static async Task<(HttpStatusCode Status, JsonNode? Body)> GetAsync(TestApplication app, string url)
    {
        using var response = await app.Client.GetAsync(url);
        var text = await response.Content.ReadAsStringAsync();
        Assert.False(response.StatusCode == HttpStatusCode.InternalServerError, text);
        return (response.StatusCode, string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text));
    }

    private static MultipartFormDataContent Form(byte[]? bytes, string fileName, string contentType)
    {
        var form = new MultipartFormDataContent();
        if (bytes is not null)
        {
            var file = new ByteArrayContent(bytes);
            file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            form.Add(file, "file", fileName);
        }
        else
        {
            form.Add(new StringContent("none"), "other");
        }

        return form;
    }

    private void SeedProfile(Guid id, string name) =>
        Execute("""
            INSERT INTO profiles (id, display_name, avatar_color, role, created_at)
            VALUES (@id, @name, '#7C4DFF', 'StandardUser', CURRENT_TIMESTAMP);
            """, new { id, name });

    private Guid SeedWork(string title, string mediaType = "Movies", string? series = null, Guid? collection = null)
    {
        var workId = Guid.NewGuid();
        var editionId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        using var connection = _database.CreateConnection();
        connection.Execute("""
            INSERT INTO works (id, media_type, work_kind, curator_state, collection_id) VALUES (@workId, @mediaType, 'standalone', 'accepted', @collection);
            INSERT INTO editions (id, work_id) VALUES (@editionId, @workId);
            INSERT INTO media_assets (id, edition_id, content_hash, file_path_root, presented_at, library_id)
            VALUES (@assetId, @editionId, @hash, @path, CURRENT_TIMESTAMP, @library);
            INSERT INTO canonical_values (entity_id, key, value, last_scored_at)
            VALUES (@assetId, 'title', @title, CURRENT_TIMESTAMP);
            """, new
        {
            workId,
            editionId,
            assetId,
            mediaType,
            collection,
            hash = Guid.NewGuid().ToString("N"),
            path = $"C:/library/{assetId:N}.mkv",
            library = _library.ToString("D"),
            title,
        });
        if (series is not null)
        {
            connection.Execute(
                "INSERT INTO canonical_values (entity_id, key, value, last_scored_at) VALUES (@assetId, 'series', @series, CURRENT_TIMESTAMP), (@workId, 'series', @series, CURRENT_TIMESTAMP);",
                new { assetId, workId, series });
        }

        return workId;
    }

    /// <summary>A structural (browse-only) collection that holds the given works through their collection link.</summary>
    private Guid SeedStructural(string name, string type, Guid? parent, params Guid[] workIds)
    {
        var collection = Guid.NewGuid();
        Execute("""
            INSERT INTO collections (id, display_name, collection_type, scope, resolution, is_enabled, parent_collection_id)
            VALUES (@collection, @name, @type, 'library', 'query', 1, @parent);
            """, new { collection, name, type, parent });
        foreach (var workId in workIds)
        {
            Execute("UPDATE works SET collection_id = @collection WHERE id = @workId", new { collection, workId });
        }

        return collection;
    }

    private void SeedWorkInto(Guid collection, Guid workId) =>
        Execute("UPDATE works SET collection_id = @collection WHERE id = @workId", new { collection, workId });

    /// <summary>A hand-picked collection owned by a profile (private), or a Library collection when no profile is named.</summary>
    private Guid SeedCollection(string name, string type, Guid? ownerProfile, params Guid[] workIds)
    {
        var collection = Guid.NewGuid();
        Execute("""
            INSERT INTO collections (id, display_name, collection_type, scope, profile_id, resolution, membership_mode, owner_kind, audience)
            VALUES (@collection, @name, @type, @scope, @profile, 'materialized', 'Manual', @owner, @audience);
            """, new
        {
            collection,
            name,
            type,
            scope = ownerProfile is null ? "library" : "user",
            profile = ownerProfile,
            owner = ownerProfile is null ? "Library" : "Profile",
            audience = ownerProfile is null ? "Everyone" : "Private",
        });
        var order = 0;
        foreach (var workId in workIds)
        {
            Execute(
                "INSERT INTO collection_items (id, collection_id, work_id, sort_order) VALUES (@id, @collection, @workId, @order);",
                new { id = Guid.NewGuid(), collection, workId, order = ++order });
        }

        return collection;
    }

    private List<Guid> Items(Guid collection)
    {
        using var connection = _database.CreateConnection();
        return connection.Query<Guid>("SELECT id FROM collection_items WHERE collection_id = @collection ORDER BY sort_order", new { collection }).ToList();
    }

    private void Execute(string sql, object? parameters = null)
    {
        using var connection = _database.CreateConnection();
        connection.Execute(sql, parameters);
    }

    private T Scalar<T>(string sql, object? parameters = null)
    {
        using var connection = _database.CreateConnection();
        return connection.ExecuteScalar<T>(sql, parameters)!;
    }

    private async Task<TestApplication> StartAsync(Caller caller)
    {
        var authority = new RequestAuthority(
            PrincipalKind.Human,
            true,
            AccountId: _account,
            ActiveProfileId: _me,
            SessionId: Guid.NewGuid(),
            AccountEnabled: true,
            ActiveProfileInUserHousehold: true,
            ActiveProfileIsServerAdministrator: caller == Caller.Administrator,
            ActiveProfileIsRestricted: caller == Caller.Kid);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("test")
            .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>("test", _ => { });
        builder.Services.AddAuthorization(options =>
            options.AddPolicy(AuthPolicies.Authenticated, policy => policy.RequireAuthenticatedUser()));
        builder.Services.AddScoped<IAuthorizationHandler, AdministratorOrApplicationHandler>();
        builder.Services.AddLogging();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddHttpClient();
        builder.Services.AddMemoryCache();
        builder.Services.Configure<IngestionOptions>(_ => { });
        builder.Services.AddSingleton<IDatabaseConnection>(_database);
        builder.Services.AddTuvimaStorage();
        builder.Services.AddTuvimaDisplay();
        // The routes under test reach these through services the host does not otherwise build; the folder scope is never asked for a folder here.
        builder.Services.AddSingleton(new MediaEngine.Application.Display.BrowseFolderScope(null!, null!));
        builder.Services.AddSingleton(provider => new MediaEngine.Providers.Services.AppleRetailClient(
            provider.GetRequiredService<IHttpClientFactory>(),
            new MediaEngine.Providers.Services.RetailRequestBuilder(),
            new MediaEngine.Providers.Services.ProviderRateLimiterCoordinator(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<MediaEngine.Providers.Services.AppleRetailClient>.Instance));
        builder.Services.AddSingleton(provider => new MediaEngine.Providers.Services.MusicBrainzReleaseClient(
            provider.GetRequiredService<IHttpClientFactory>(),
            new MediaEngine.Providers.Services.ProviderRateLimiterCoordinator(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<MediaEngine.Providers.Services.MusicBrainzReleaseClient>.Instance, new MediaEngine.TestSupport.DiscardedResponses()));
        builder.Services.AddSingleton(new MediaEngine.Domain.Services.AssetPathService(Path.Combine(Path.GetTempPath(), "tuvima_collection_pins_library")));
        builder.Services.AddSingleton<MediaEngine.Application.Artwork.ArtworkAssetService>();
        builder.Services.AddSingleton<IVaultLibraryRepository>(_vault);
        builder.Services.AddSingleton<IHouseholdLibraryAccessRepository, TestLibraryVisibility.NoHouseholdLibraries>();
        builder.Services.AddSingleton<LibraryVisibilityRule>();
        builder.Services.AddSingleton<IRequestAuthorityResolver>(new FixedAuthorityResolver(authority));
        builder.Services.AddSingleton<IAccountAccessDecisionService>(
            new LibraryAccess(_library, administratorUnlocked: caller == Caller.Administrator));
        builder.Services.AddSingleton<MediaEngine.Domain.Contracts.IAuthorizationEvaluator, AllowAuthorizationEvaluator>();
        builder.Services.AddScoped<CatalogueResourceAuthorizationService>();
        builder.Services.AddSingleton<IArtworkPaletteService, MediaEngine.Providers.Services.ArtworkPaletteService>();
        foreach (var worker in builder.Services
                     .Where(descriptor => descriptor.ServiceType == typeof(IHostedService)
                         && descriptor.ImplementationType?.Name != "GenericWebHostService")
                     .ToList())
        {
            builder.Services.Remove(worker);
        }

        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            try
            {
                await next();
            }
            catch (Exception ex)
            {
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                await context.Response.WriteAsync(ex.ToString());
            }
        });
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapCollectionEndpoints();
        await app.StartAsync();
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>();
        return new TestApplication(app, new Uri(addresses!.Addresses.Single()));
    }

    public void Dispose()
    {
        TestTemp.ReleaseSqlitePool(_databasePath);
        try { _database.Dispose(); } catch (ObjectDisposedException) { /* Already closed by the pool sweep. */ }
        try { File.Delete(_databasePath); } catch (IOException) { /* The OS temp sweep removes a handle SQLite releases late. */ }
    }

    private sealed class FixedAuthorityResolver(RequestAuthority authority) : IRequestAuthorityResolver
    {
        public ValueTask<RequestAuthority> ResolveAsync(HttpContext context, CancellationToken ct = default) =>
            ValueTask.FromResult(authority);
    }

    private sealed class LibraryAccess(Guid libraryId, bool administratorUnlocked) : IAccountAccessDecisionService
    {
        public ValueTask<AuthorizationDecision> EvaluateFeatureAsync(
            RequestAuthority authority, AccountFeatureId feature, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(AuthorizationDecision.Allow());

        public ValueTask<AuthorizationDecision> EvaluateLibraryAsync(
            RequestAuthority authority, Guid requestedLibraryId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(requestedLibraryId == libraryId
                ? AuthorizationDecision.Allow()
                : AuthorizationDecision.Deny(AuthorizationDenialReason.LibraryNotVisible));

        public ValueTask<AuthorizationDecision> EvaluateAdministratorAsync(
            RequestAuthority authority, bool requireSurfaceUnlock, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(administratorUnlocked
                ? AuthorizationDecision.Allow()
                : AuthorizationDecision.Deny(AuthorizationDenialReason.AdministratorRequired));
    }

    private sealed class AllowAuthorizationEvaluator : MediaEngine.Domain.Contracts.IAuthorizationEvaluator
    {
        public ValueTask<AuthorizationDecision> EvaluateAsync(
            RequestAuthority authority,
            AuthorizationRequirement requirement,
            ResourceAuthorizationContext? resource,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(AuthorizationDecision.Allow());
    }

    private sealed class TestAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
            Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(
                new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "collection-pin-test")], Scheme.Name)),
                Scheme.Name)));
    }

    private sealed class TestApplication(WebApplication app, Uri address) : IAsyncDisposable
    {
        public HttpClient Client { get; } = new() { BaseAddress = address };

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}
