using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json.Nodes;
using Dapper;
using MediaEngine.Api.DependencyInjection;
using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Security;
using MediaEngine.Application.EditSession;
using MediaEngine.Application.ReadModels;
using MediaEngine.Application.Security;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Providers.Contracts;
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
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Pins what the item connection point (<c>/library/items</c>: preferences, Explicit, video order and series, display overrides,
/// the Match tab's canonical search and apply, the retail and Wikidata matches) answers (health pass WP19 file 3, D8): the same
/// requests give the same status codes, messages and writes before and after the logic moved into services. Real route table, real
/// route policy, real data store; only who is calling and the outside providers are faked.
/// </summary>
public sealed class ItemCanonicalConnectionPointPinTests : IDisposable
{
    private const string Items = "/library/items";

    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_item_canonical_pins_{Guid.NewGuid():N}.db");
    private readonly string _configDirectory = Path.Combine(Path.GetTempPath(), $"tuvima_item_canonical_pins_config_{Guid.NewGuid():N}");
    private readonly DatabaseConnection _database;
    private readonly Guid _library = Guid.NewGuid();
    private readonly Guid _hiddenLibrary = Guid.NewGuid();
    private readonly Guid _account = Guid.NewGuid();
    private readonly Guid _me = Guid.NewGuid();
    private readonly SpyFileWrites _fileWrites = new();
    private readonly SpyPublisher _published = new();
    private readonly SpyHydration _hydration = new();
    private readonly SpyLookupGuard _lookupGuard = new();
    private readonly HashSet<Guid> _deniedAssets = [];
    private readonly HashSet<Guid> _seriesWorks = [];

    public ItemCanonicalConnectionPointPinTests()
    {
        DapperConfiguration.Configure();
        Directory.CreateDirectory(_configDirectory);
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        Execute("""
            INSERT INTO profiles (id, display_name, avatar_color, role, created_at)
            VALUES (@me, 'Me', '#7C4DFF', 'Administrator', CURRENT_TIMESTAMP);
            """, new { me = _me });
    }

    // ── Editor suggestions ───────────────────────────────────────────────────

    [Fact]
    public async Task TheEditorSuggestions_AreOnlyForGenresAndTags_AndAnythingElseIsABadRequest()
    {
        await using var app = await StartAsync();

        var (genre, genreBody) = await SendAsync(app, "GET", $"{Items}/editor-suggestions/genre");
        var (title, titleBody) = await SendAsync(app, "GET", $"{Items}/editor-suggestions/title");

        Assert.Equal(HttpStatusCode.OK, genre);
        Assert.NotNull(genreBody!.AsArray());
        Assert.Equal(HttpStatusCode.BadRequest, title);
        Assert.Equal("Suggestions are available only for genres and tags.", Detail(titleBody));
    }

    // ── Preferences ──────────────────────────────────────────────────────────

    [Fact]
    public async Task SavingPreferences_WithNoFields_IsABadRequest()
    {
        var (work, _) = SeedBook("Dune");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Items}/{work}/preferences", new { fields = new { } });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("At least one preference field is required.", Detail(body));
    }

    [Fact]
    public async Task SavingPreferences_ForAnItemThatIsGone_IsNotFound()
    {
        var gone = Guid.NewGuid();
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Items}/{gone}/preferences", new { fields = new { rating = "5" } });

        // The route's own check answers first: an item that is not in the data store is not found, with no body.
        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Null(body);
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM metadata_claims"));
    }

    [Fact]
    public async Task SavingPreferences_WithTwoCustomTagSets_IsABadRequest_AndWritesNothing()
    {
        var (work, _) = SeedBook("Dune");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Items}/{work}/preferences",
            new { fields = new Dictionary<string, string> { ["custom_tags"] = "a", ["Custom_Tags"] = "b" } });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("Only one custom_tags preference may be provided.", Detail(body));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM metadata_claims"));
    }

    [Fact]
    public async Task SavingPreferences_WithOnlyBlankValues_IsABadRequest()
    {
        var (work, _) = SeedBook("Dune");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Items}/{work}/preferences", new { fields = new { rating = "  " } });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("No valid preference fields were provided.", Detail(body));
    }

    [Fact]
    public async Task SavingPreferences_LocksAClaimOnTheAsset_QueuesTheFile_AndPublishesTheChange()
    {
        var (work, asset) = SeedBook("Dune");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Items}/{work}/preferences", new { fields = new { rating = "5", blank = "" } });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(work, body!["entity_id"]!.GetValue<Guid>());
        Assert.Equal(1, body["fields_updated"]!.GetValue<int>());
        Assert.Equal(["rating"], body["updated_keys"]!.AsArray().Select(key => key!.GetValue<string>()).ToArray());
        Assert.Equal("Saved 1 preference field(s).", body["message"]!.GetValue<string>());
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM metadata_claims WHERE claim_key = 'rating' AND claim_value = '5' AND is_user_locked = 1 AND entity_id = @asset", new { asset }));
        Assert.Equal("5", Scalar<string>("SELECT value FROM canonical_values WHERE key = 'rating' AND entity_id = @asset", new { asset }));
        Assert.Equal([(asset, "item_preferences")], _fileWrites.Queued);
        var message = Assert.Single(_published.Messages);
        Assert.Equal(SignalREvents.MetadataHarvested, message.Name);
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM system_activity WHERE detail LIKE 'Saved item preferences for 1 field(s): rating.%'"));
    }

    [Fact]
    public async Task SavingPreferences_AFailedFileQueue_IsLoggedAndTheSaveStillSucceeds()
    {
        var (work, _) = SeedBook("Dune");
        _fileWrites.Fail = true;
        await using var app = await StartAsync();

        var (status, _) = await SendAsync(app, "PUT", $"{Items}/{work}/preferences", new { fields = new { rating = "4" } });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM metadata_claims WHERE claim_key = 'rating'"));
    }

    [Fact]
    public async Task SavingPreferences_CustomTagsGoToTheWorksDisplayOverrides_NotToAClaim()
    {
        var (work, _) = SeedBook("Dune");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Items}/{work}/preferences", new { fields = new { custom_tags = "Sandworms, Spice" } });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(["custom_tags"], body!["updated_keys"]!.AsArray().Select(key => key!.GetValue<string>()).ToArray());
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM metadata_claims"));
        Assert.Empty(_fileWrites.Queued);
        Assert.Contains("Sandworms", Scalar<string>("SELECT COALESCE(display_overrides_json, '') FROM works WHERE id = @work", new { work }));
    }

    [Fact]
    public async Task SavingPreferences_ForAnItemInAHiddenLibrary_IsRefusedBeforeAnythingIsWritten()
    {
        var (work, _) = SeedBook("Secret", library: _hiddenLibrary);
        await using var app = await StartAsync();

        var (status, _) = await SendAsync(app, "PUT", $"{Items}/{work}/preferences", new { fields = new { rating = "5" } });

        Assert.True(status is HttpStatusCode.NotFound or HttpStatusCode.Forbidden, status.ToString());
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM metadata_claims"));
        Assert.Empty(_fileWrites.Queued);
        Assert.Empty(_published.Messages);
    }

    // ── Explicit ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheExplicitState_OfABook_IsUnsupportedAndNotMarked()
    {
        var (work, _) = SeedBook("Dune");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "GET", $"{Items}/{work}/explicit");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(body!["explicit"]!.GetValue<bool>());
        Assert.False(body["supported"]!.GetValue<bool>());
    }

    [Fact]
    public async Task MarkingAnItemExplicit_ForAnItemThatIsGone_IsNotFound()
    {
        var gone = Guid.NewGuid();
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Items}/{gone}/explicit", new { @explicit = true });

        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Null(body);
    }

    [Fact]
    public async Task MarkingAVideoExplicit_LocksTheClaimOnTheWork_AndIsReadBack()
    {
        var (video, _) = SeedVideo("Funny clip");
        await using var app = await StartAsync();

        var (putStatus, put) = await SendAsync(app, "PUT", $"{Items}/{video}/explicit", new { @explicit = true });
        var (getStatus, get) = await SendAsync(app, "GET", $"{Items}/{video}/explicit");

        Assert.Equal(HttpStatusCode.OK, putStatus);
        Assert.True(put!["explicit"]!.GetValue<bool>());
        Assert.True(put["supported"]!.GetValue<bool>());
        Assert.Equal(HttpStatusCode.OK, getStatus);
        Assert.True(get!["explicit"]!.GetValue<bool>());
        Assert.True(get["supported"]!.GetValue<bool>());
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM metadata_claims WHERE claim_key = 'explicit' AND claim_value = 'true' AND is_user_locked = 1 AND entity_id = @video", new { video }));
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM system_activity WHERE detail = 'Marked Explicit.'"));
    }

    // ── Display overrides ────────────────────────────────────────────────────

    [Fact]
    public async Task DisplayOverrides_WithNoFields_AreABadRequest()
    {
        var (work, _) = SeedBook("Dune");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Items}/{work}/display-overrides", new { fields = new { } });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("At least one display override is required.", Detail(body));
    }

    [Fact]
    public async Task DisplayOverrides_NameTheUnsupportedFieldsInOrder_BeforeAnythingElseIsChecked()
    {
        var (work, _) = SeedBook("Dune");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Items}/{work}/display-overrides",
            new { fields = new Dictionary<string, string> { ["zebra"] = "1", ["apple"] = "2", ["title"] = "x" } });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("Unsupported display override field(s): apple, zebra.", Detail(body));
    }

    [Fact]
    public async Task DisplayOverrides_WithAnInvalidValue_AreABadRequestWithTheValidationMessage()
    {
        var (work, _) = SeedBook("Dune");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Items}/{work}/display-overrides", new { fields = new { year = "abc" } });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("Year must be a four-digit calendar year.", Detail(body));
    }

    [Fact]
    public async Task DisplayOverrides_ForAWorkThatIsGone_AreNotFound()
    {
        var gone = Guid.NewGuid();
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Items}/{gone}/display-overrides", new { fields = new { title = "New" } });

        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Null(body);
    }

    [Fact]
    public async Task DisplayOverrides_OfASeries_AreRefused_BecauseASeriesIsNeverEditedHere()
    {
        var (series, _) = SeedBook("Dune Chronicles");
        _seriesWorks.Add(series);
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Items}/{series}/display-overrides", new { fields = new { title = "New" } });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(EditSessionReasons.SeriesIsReadOnly, Detail(body));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM system_activity"));
    }

    [Fact]
    public async Task DisplayOverrides_AreSavedOnTheWork_WithAHistoryLine()
    {
        var (work, _) = SeedBook("Dune");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Items}/{work}/display-overrides", new { fields = new { title = "Dune (My Copy)" } });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(1, body!["fields_updated"]!.GetValue<int>());
        Assert.Equal("Dune (My Copy)", body["display_overrides"]!["title"]!.GetValue<string>());
        Assert.Equal("Saved 1 display override field(s).", body["message"]!.GetValue<string>());
        Assert.Contains("Dune (My Copy)", Scalar<string>("SELECT display_overrides_json FROM works WHERE id = @work", new { work }));
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM system_activity WHERE detail LIKE 'Saved display overrides for 1 field(s): title.%'"));
    }

    // ── The editor's own preferences (profile owned) ─────────────────────────

    [Fact]
    public async Task EditorPreferences_AreReadForTheActiveProfile_AndAnotherProfileIsForbidden()
    {
        var (work, _) = SeedBook("Dune");
        await using var app = await StartAsync();

        var (own, ownBody) = await SendAsync(app, "GET", $"{Items}/{work}/editor-preferences/{_me}");
        var (other, _) = await SendAsync(app, "GET", $"{Items}/{work}/editor-preferences/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.OK, own);
        Assert.Equal(_me, ownBody!["profile_id"]!.GetValue<Guid>());
        Assert.Equal(work, ownBody["work_id"]!.GetValue<Guid>());
        Assert.Empty(ownBody["local_tags"]!.AsArray());
        Assert.Equal(0, ownBody["revision"]!.GetValue<long>());
        Assert.Equal(HttpStatusCode.Forbidden, other);
    }

    [Fact]
    public async Task SavingEditorPreferences_ForAnotherProfile_IsForbiddenBeforeAnythingIsChecked()
    {
        var (work, _) = SeedBook("Dune");
        await using var app = await StartAsync();

        var (status, _) = await SendAsync(app, "PUT", $"{Items}/{work}/editor-preferences/{Guid.NewGuid()}",
            new { expected_revision = 0, display_overrides = new { zebra = "1" }, local_tags = Array.Empty<string>() });

        Assert.Equal(HttpStatusCode.Forbidden, status);
    }

    [Fact]
    public async Task SavingEditorPreferences_RefusesBadInput_InTheOrderTheChecksRun()
    {
        var (work, _) = SeedBook("Dune");
        await using var app = await StartAsync();
        var url = $"{Items}/{work}/editor-preferences/{_me}";

        var (unsupported, unsupportedBody) = await SendAsync(app, "PUT", url,
            new { expected_revision = 0, display_overrides = new { zebra = "1" }, local_tags = new[] { "x" } });
        var (invalid, invalidBody) = await SendAsync(app, "PUT", url,
            new { expected_revision = 0, display_overrides = new { year = "abc" }, local_tags = Array.Empty<string>() });
        var (tooMany, tooManyBody) = await SendAsync(app, "PUT", url,
            new { expected_revision = 0, display_overrides = new { }, local_tags = Enumerable.Range(0, 31).Select(i => $"tag{i}").ToArray() });
        var (customTags, customTagsBody) = await SendAsync(app, "PUT", url,
            new { expected_revision = 0, display_overrides = new { custom_tags = "a" }, local_tags = Array.Empty<string>() });
        var (legacy, legacyBody) = await SendAsync(app, "PUT", url,
            new { expected_revision = 0, display_overrides = new { }, local_tags = new[] { "new tag" } });

        Assert.Equal(HttpStatusCode.BadRequest, unsupported);
        Assert.Equal("Unsupported display override field(s): zebra.", Detail(unsupportedBody));
        Assert.Equal(HttpStatusCode.BadRequest, invalid);
        Assert.Equal("Year must be a four-digit calendar year.", Detail(invalidBody));
        Assert.Equal(HttpStatusCode.BadRequest, tooMany);
        Assert.Equal("Use at most 30 local tags, each no longer than 64 characters.", Detail(tooManyBody));
        Assert.Equal(HttpStatusCode.BadRequest, customTags);
        Assert.Equal("Custom tags are library-wide. Save them through the shared item display overrides.", Detail(customTagsBody));
        Assert.Equal(HttpStatusCode.BadRequest, legacy);
        Assert.Equal("Profile-local tags are legacy data and cannot be changed here. Use library-wide custom tags instead.", Detail(legacyBody));
    }

    [Fact]
    public async Task SavingEditorPreferences_ForAWorkOrProfileThatIsGone_IsNotFound()
    {
        var (work, _) = SeedBook("Dune");
        var gone = Guid.NewGuid();
        await using var app = await StartAsync();

        var (goneStatus, goneBody) = await SendAsync(app, "PUT", $"{Items}/{gone}/editor-preferences/{_me}",
            new { expected_revision = 0, display_overrides = new { }, local_tags = Array.Empty<string>() });
        var (okStatus, _) = await SendAsync(app, "PUT", $"{Items}/{work}/editor-preferences/{_me}",
            new { expected_revision = 0, display_overrides = new { }, local_tags = Array.Empty<string>() });

        Assert.Equal(HttpStatusCode.NotFound, goneStatus);
        Assert.Null(goneBody);
        Assert.Equal(HttpStatusCode.OK, okStatus);
    }

    [Fact]
    public async Task SavingEditorPreferences_AStaleRevisionIsAConflictCarryingTheCurrentPreferences_AndAFreshOneIsSaved()
    {
        var (work, _) = SeedBook("Dune");
        await using var app = await StartAsync();
        var url = $"{Items}/{work}/editor-preferences/{_me}";

        var (stale, staleBody) = await SendAsync(app, "PUT", url,
            new { expected_revision = 5, display_overrides = new { }, local_tags = Array.Empty<string>() });
        var (saved, savedBody) = await SendAsync(app, "PUT", url,
            new { expected_revision = 0, display_overrides = new { sort_title = "Dune, A" }, local_tags = Array.Empty<string>() });

        Assert.Equal(HttpStatusCode.Conflict, stale);
        Assert.Equal(_me, staleBody!["profile_id"]!.GetValue<Guid>());
        Assert.Equal(0, staleBody["revision"]!.GetValue<long>());
        Assert.Equal(HttpStatusCode.OK, saved);
        Assert.Equal(1, savedBody!["revision"]!.GetValue<long>());
        Assert.Equal("Dune, A", savedBody["display_overrides"]!["sort_title"]!.GetValue<string>());
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM system_activity WHERE detail = 'Saved local display and profile preferences from the inline editor.'"));
    }

    // ── Video order and rename ───────────────────────────────────────────────

    [Fact]
    public async Task TheVideoOrder_ListsTheSeriesVideosInTheirShownOrder_WithTheRenameFlag()
    {
        var (series, videos) = SeedVideoSeries("Lectures", "First", "Second");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "GET", $"{Items}/{videos[0].Work}/video-order");

        Assert.Equal(HttpStatusCode.OK, status);
        var group = Assert.Single(body!["groups"]!.AsArray())!;
        Assert.Equal(series, group["parent_id"]!.GetValue<Guid>());
        Assert.Equal("Lectures", group["title"]!.GetValue<string>());
        Assert.Equal(["First", "Second"], group["entries"]!.AsArray().Select(entry => entry!["title"]!.GetValue<string>()).ToArray());
        Assert.False(group["can_rename_files"]!.GetValue<bool>());
    }

    [Fact]
    public async Task TheVideoOrder_OfABook_IsEmpty()
    {
        var (work, _) = SeedBook("Dune");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "GET", $"{Items}/{work}/video-order");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Empty(body!["groups"]!.AsArray());
    }

    [Fact]
    public async Task SavingTheVideoOrder_ForASeriesTheVideoIsNotIn_IsNotFound()
    {
        var (_, videos) = SeedVideoSeries("Lectures", "First", "Second");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Items}/{videos[0].Work}/video-order",
            new { parent_id = Guid.NewGuid(), ordered_ids = videos.Select(video => video.Work).ToArray() });

        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal("These videos are not part of that series.", Detail(body));
    }

    [Fact]
    public async Task SavingTheVideoOrder_WithAListThatChanged_IsAConflict_AndAFreshListIsSavedWithoutRenamingFiles()
    {
        var (series, videos) = SeedVideoSeries("Lectures", "First", "Second");
        await using var app = await StartAsync();
        var url = $"{Items}/{videos[0].Work}/video-order";

        var (stale, staleBody) = await SendAsync(app, "PUT", url, new { parent_id = series, ordered_ids = new[] { videos[0].Work } });
        var (saved, savedBody) = await SendAsync(app, "PUT", url, new { parent_id = series, ordered_ids = new[] { videos[1].Work, videos[0].Work } });

        Assert.Equal(HttpStatusCode.Conflict, stale);
        Assert.Equal("The list of videos changed. Reload the page and try again.", Detail(staleBody));
        Assert.Equal(HttpStatusCode.NoContent, saved);
        Assert.Null(savedBody);
        var order = Query<Guid>("SELECT id FROM works WHERE parent_work_id = @series AND work_kind = 'child' ORDER BY ordinal_sort", new { series });
        Assert.Equal([videos[1].Work, videos[0].Work], order);
    }

    [Fact]
    public async Task RenamingVideoFiles_ForASeriesTheVideoIsNotIn_IsNotFound_AndAGroupThatIsNotManagedIsAConflict()
    {
        var (series, videos) = SeedVideoSeries("Lectures", "First", "Second");
        await using var app = await StartAsync();
        var url = $"{Items}/{videos[0].Work}/video-rename";

        var (missing, missingBody) = await SendAsync(app, "POST", url, new { parent_id = Guid.NewGuid() });
        var (unmanaged, unmanagedBody) = await SendAsync(app, "POST", url, new { parent_id = series });

        Assert.Equal(HttpStatusCode.NotFound, missing);
        Assert.Equal("These videos are not part of that series.", Detail(missingBody));
        Assert.Equal(HttpStatusCode.Conflict, unmanaged);
        Assert.Equal(
            "Library can only rename files in a Managed folder. Some of these videos are in a folder it only reads, or a file is missing.",
            Detail(unmanagedBody));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM system_activity WHERE action_type = 'PathUpdated'"));
    }

    // ── Video series ─────────────────────────────────────────────────────────

    [Fact]
    public async Task TheVideoSeriesState_OfABook_IsUnsupported()
    {
        var (work, _) = SeedBook("Dune");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "GET", $"{Items}/{work}/video-series");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(body!["supported"]!.GetValue<bool>());
    }

    [Fact]
    public async Task TheVideoSeriesState_OfAStandaloneVideo_OffersOnlyTheSeriesTheCallerMayChange()
    {
        var (video, _) = SeedVideo("Funny clip");
        var (open, _) = SeedVideoSeries("Open series", "Episode");
        var (closed, closedVideos) = SeedVideoSeries("Closed series", "Hidden episode");
        _deniedAssets.Add(closedVideos[0].Asset);
        await using var app = await StartAsync(asApplication: true);

        var (status, body) = await SendAsync(app, "GET", $"{Items}/{video}/video-series");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(body!["supported"]!.GetValue<bool>());
        Assert.False(body["in_series"]!.GetValue<bool>());
        var targets = body["targets"]!.AsArray();
        var target = Assert.Single(targets)!;
        Assert.Equal(open, target["id"]!.GetValue<Guid>());
        Assert.Equal("Open series", target["title"]!.GetValue<string>());
        Assert.Equal(1, target["video_count"]!.GetValue<int>());
        Assert.NotEqual(closed, target["id"]!.GetValue<Guid>());
    }

    [Fact]
    public async Task TheVideoSeriesState_OfAMember_NamesItsSeries_AndLeavesItOutOfTheTargets()
    {
        var (series, videos) = SeedVideoSeries("Lectures", "First");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "GET", $"{Items}/{videos[0].Work}/video-series");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(body!["in_series"]!.GetValue<bool>());
        Assert.Equal("Lectures", body["series_title"]!.GetValue<string>());
        Assert.True(body["from_folder"]!.GetValue<bool>());
        Assert.DoesNotContain(body["targets"]!.AsArray(), target => target!["id"]!.GetValue<Guid>() == series);
    }

    [Fact]
    public async Task PromotingAVideo_ToASeriesTheCallerMayNotSee_IsAConflict_BeforeAnythingChanges()
    {
        var (video, _) = SeedVideo("Funny clip");
        var (closed, closedVideos) = SeedVideoSeries("Closed series", "Hidden episode");
        _deniedAssets.Add(closedVideos[0].Asset);
        await using var app = await StartAsync(asApplication: true);

        var (status, body) = await SendAsync(app, "PUT", $"{Items}/{video}/video-series", new { parent_id = closed });

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("That series is no longer available. Reload the page and try again.", Detail(body));
        Assert.Equal("standalone", Scalar<string>("SELECT work_kind FROM works WHERE id = @video", new { video }));
    }

    [Fact]
    public async Task PromotingAVideo_RefusesWhatIsNotAVideo_AndANewSeriesWithoutAName()
    {
        var (book, _) = SeedBook("Dune");
        var (video, _) = SeedVideo("Funny clip");
        await using var app = await StartAsync();

        var (notVideo, notVideoBody) = await SendAsync(app, "PUT", $"{Items}/{book}/video-series", new { new_series_name = "Anything" });
        var (noName, noNameBody) = await SendAsync(app, "PUT", $"{Items}/{video}/video-series", new { });

        Assert.Equal(HttpStatusCode.NotFound, notVideo);
        Assert.Equal("That is not a video.", Detail(notVideoBody));
        Assert.Equal(HttpStatusCode.BadRequest, noName);
        Assert.Equal("Give the new series a name.", Detail(noNameBody));
    }

    [Fact]
    public async Task PromotingAVideo_PutsItInTheChosenSeries_AndLogsIt()
    {
        var (video, _) = SeedVideo("Funny clip");
        var (series, _) = SeedVideoSeries("Open series", "Episode");
        await using var app = await StartAsync();

        var (status, _) = await SendAsync(app, "PUT", $"{Items}/{video}/video-series", new { parent_id = series });

        Assert.Equal(HttpStatusCode.NoContent, status);
        Assert.Equal(series, Scalar<Guid>("SELECT parent_work_id FROM works WHERE id = @video", new { video }));
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM system_activity WHERE detail LIKE 'Put a video in the series%'"));
    }

    [Fact]
    public async Task PromotingAVideoToANewSeries_MakesTheSeries_AndAVideoAlreadyInOneIsAConflict()
    {
        var (video, _) = SeedVideo("Funny clip");
        await using var app = await StartAsync();

        var (created, _) = await SendAsync(app, "PUT", $"{Items}/{video}/video-series", new { new_series_name = "Blooper reel" });
        var (again, againBody) = await SendAsync(app, "PUT", $"{Items}/{video}/video-series", new { new_series_name = "Another" });

        Assert.Equal(HttpStatusCode.NoContent, created);
        Assert.Equal("child", Scalar<string>("SELECT work_kind FROM works WHERE id = @video", new { video }));
        Assert.Equal(HttpStatusCode.Conflict, again);
        Assert.Equal("This video is already in a series.", Detail(againBody));
    }

    [Fact]
    public async Task TakingAVideoOutOfItsSeries_RefusesABookAndAStandaloneVideo_AndFreesAMember()
    {
        var (book, _) = SeedBook("Dune");
        var (standalone, _) = SeedVideo("Funny clip");
        var (_, videos) = SeedVideoSeries("Lectures", "First", "Second");
        await using var app = await StartAsync();

        var (notVideo, notVideoBody) = await SendAsync(app, "POST", $"{Items}/{book}/video-series/remove");
        var (notInSeries, notInSeriesBody) = await SendAsync(app, "POST", $"{Items}/{standalone}/video-series/remove");
        var (removed, _) = await SendAsync(app, "POST", $"{Items}/{videos[0].Work}/video-series/remove");

        Assert.Equal(HttpStatusCode.NotFound, notVideo);
        Assert.Equal("That is not a video.", Detail(notVideoBody));
        Assert.Equal(HttpStatusCode.Conflict, notInSeries);
        Assert.Equal("This video is not in a series.", Detail(notInSeriesBody));
        Assert.Equal(HttpStatusCode.NoContent, removed);
        Assert.Equal("standalone", Scalar<string>("SELECT work_kind FROM works WHERE id = @work", new { work = videos[0].Work }));
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM system_activity WHERE detail = 'Took a video out of its series.'"));
    }

    // ── Video identify ───────────────────────────────────────────────────────

    [Fact]
    public async Task TheVideoIdentifyState_OfABook_IsUnsupported_AndOfAVideo_SaysWhetherALookupIsAllowedOrDone()
    {
        var (book, _) = SeedBook("Dune");
        var (video, _) = SeedVideo("Funny clip");
        await using var app = await StartAsync();

        var (bookStatus, bookBody) = await SendAsync(app, "GET", $"{Items}/{book}/video-identify");
        var (videoStatus, videoBody) = await SendAsync(app, "GET", $"{Items}/{video}/video-identify");

        Assert.Equal(HttpStatusCode.OK, bookStatus);
        Assert.False(bookBody!["supported"]!.GetValue<bool>());
        Assert.Equal(HttpStatusCode.OK, videoStatus);
        Assert.True(videoBody!["supported"]!.GetValue<bool>());
        Assert.False(videoBody["matched"]!.GetValue<bool>());
        Assert.False(videoBody["lookup_enabled"]!.GetValue<bool>());
    }

    [Fact]
    public async Task IdentifyingAVideoFromALink_RefusesAnItemThatIsNotAVideo()
    {
        var (book, _) = SeedBook("Dune");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "POST", $"{Items}/{book}/video-identify", new { link = "https://youtu.be/dQw4w9WgXcQ" });

        Assert.True(status is HttpStatusCode.NotFound or HttpStatusCode.Conflict or HttpStatusCode.BadRequest, status.ToString());
        Assert.NotNull(Detail(body));
    }

    // ── Canonical search ─────────────────────────────────────────────────────

    [Fact]
    public async Task TheCanonicalSearch_ForAnItemThatIsGone_IsNotFound()
    {
        var gone = Guid.NewGuid();
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "POST", $"{Items}/{gone}/canonical-search", Search("book_identity"));

        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Null(body);
    }

    [Fact]
    public async Task TheCanonicalSearch_InALibraryThatNeverLooksAnythingUp_IsRefusedBeforeAnyProviderIsAsked()
    {
        var (work, asset) = SeedBook("Dune");
        _lookupGuard.Blocked.Add(asset);
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "POST", $"{Items}/{work}/canonical-search", Search("book_identity", query: "Dune"));

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Contains("never looks anything up", Detail(body), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheCanonicalSearch_RefusesAnUnsupportedFieldGroup_AndASearchWithNoQuery()
    {
        var (work, _) = SeedBook("Dune");
        await using var app = await StartAsync();

        var (unsupported, unsupportedBody) = await SendAsync(app, "POST", $"{Items}/{work}/canonical-search", Search("mystery"));
        var (overridden, overriddenBody) = await SendAsync(app, "POST", $"{Items}/{work}/canonical-search",
            new { media_type = "Movies", target_field_group = "book_identity", search_mode = "retail_only" });
        var (noQuery, noQueryBody) = await SendAsync(app, "POST", $"{Items}/{work}/canonical-search", Search("book_identity"));

        Assert.Equal(HttpStatusCode.BadRequest, unsupported);
        Assert.Equal("Unsupported target field group 'mystery' for media type 'Books'.", Detail(unsupportedBody));
        Assert.Equal(HttpStatusCode.BadRequest, overridden);
        Assert.Equal("Unsupported target field group 'book_identity' for media type 'Movies'.", Detail(overriddenBody));
        Assert.Equal(HttpStatusCode.BadRequest, noQuery);
        Assert.Equal("A search query or draft field values are required.", Detail(noQueryBody));
    }

    // ── Canonical apply ──────────────────────────────────────────────────────

    [Fact]
    public async Task TheCanonicalApply_RefusesAnItemThatIsGone_AnUnsupportedGroup_AndNothingSelected()
    {
        var (work, _) = SeedBook("Dune");
        var gone = Guid.NewGuid();
        await using var app = await StartAsync();

        var (missing, missingBody) = await SendAsync(app, "POST", $"{Items}/{gone}/canonical-apply", Apply("book_identity"));
        var (unsupported, unsupportedBody) = await SendAsync(app, "POST", $"{Items}/{work}/canonical-apply", Apply("mystery"));
        var (nothing, nothingBody) = await SendAsync(app, "POST", $"{Items}/{work}/canonical-apply", Apply("book_identity"));

        Assert.Equal(HttpStatusCode.NotFound, missing);
        Assert.Null(missingBody);
        Assert.Equal(HttpStatusCode.BadRequest, unsupported);
        Assert.Equal("Unsupported target field group 'mystery' for media type 'Books'.", Detail(unsupportedBody));
        Assert.Equal(HttpStatusCode.BadRequest, nothing);
        Assert.Equal("No canonical data was selected to apply.", Detail(nothingBody));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM metadata_claims"));
    }

    [Fact]
    public async Task TheCanonicalApply_SavesTheSelectedFieldsAsLockedClaims_ThenLogsPublishesAndQueuesTheFile()
    {
        var (work, asset) = SeedBook("Dune");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "POST", $"{Items}/{work}/canonical-apply", new
        {
            target_kind = "item",
            target_field_group = "book_identity",
            link_state = "text_only",
            required_fields = new { title = "Dune Messiah", author = "Frank Herbert" },
            suggested_fields = new { year = "1969", genre = "SF" },
            accepted_suggested_keys = new[] { "year" },
        });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(work, body!["entity_id"]!.GetValue<Guid>());
        Assert.Equal("text_only", body["link_state"]!.GetValue<string>());
        Assert.Equal("Saved without external link", body["link_status_label"]!.GetValue<string>());
        Assert.Equal(3, body["fields_applied"]!.GetValue<int>());
        Assert.Equal("Applied canonical book_identity fields.", body["message"]!.GetValue<string>());
        Assert.False(body["hierarchy_changed"]!.GetValue<bool>());
        Assert.Equal(3, Scalar<int>("SELECT COUNT(*) FROM metadata_claims WHERE is_user_locked = 1 AND claim_key IN ('title','author','year')"));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM metadata_claims WHERE claim_key = 'genre'"));
        Assert.Equal([(asset, "item_canonical_apply")], _fileWrites.Queued);
        Assert.Contains(_published.Messages, message => message.Name == SignalREvents.MetadataHarvested);
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM system_activity WHERE detail = 'Applied canonical book_identity selection (text_only) with 3 field(s).'"));
        Assert.Empty(_hydration.Requests);
    }

    [Fact]
    public async Task TheCanonicalApply_WithAWikidataId_QueuesAFullHydrationFromThatId()
    {
        var (work, asset) = SeedBook("Dune");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "POST", $"{Items}/{work}/canonical-apply", new
        {
            target_kind = "item",
            target_field_group = "book_identity",
            link_state = "linked",
            required_fields = new { title = "Dune", author = "Frank Herbert" },
            qid_fields = new { wikidata_qid = "Q190192" },
        });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("linked", body!["link_state"]!.GetValue<string>());
        Assert.Equal("Linked to Wikidata", body["link_status_label"]!.GetValue<string>());
        var request = Assert.Single(_hydration.Requests);
        Assert.Equal(asset, request.EntityId);
        Assert.Equal("Q190192", request.PreResolvedQid);
        Assert.True(request.IsUserResolution);
        Assert.True(request.SuppressReviewCreation);
    }

    [Fact]
    public async Task TheCanonicalApply_ForAnItemInAHiddenLibrary_IsRefusedBeforeAnythingIsWritten()
    {
        var (work, _) = SeedBook("Secret", library: _hiddenLibrary);
        await using var app = await StartAsync();

        var (status, _) = await SendAsync(app, "POST", $"{Items}/{work}/canonical-apply", new
        {
            target_kind = "item",
            target_field_group = "book_identity",
            link_state = "text_only",
            required_fields = new { title = "Secret" },
        });

        Assert.True(status is HttpStatusCode.NotFound or HttpStatusCode.Forbidden, status.ToString());
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM metadata_claims"));
        Assert.Empty(_published.Messages);
    }

    // ── Retail match preview and replacement ─────────────────────────────────

    [Fact]
    public async Task TheRetailMatchPreview_RefusesInTheOrderTheChecksRun()
    {
        var (work, asset) = SeedBook("Dune");
        var (tv, _) = SeedWork("Pilot", "TV");
        var (plain, plainAsset) = SeedBook("Plain");
        _lookupGuard.Blocked.Add(plainAsset);
        var gone = Guid.NewGuid();
        await using var app = await StartAsync();
        var url = (Guid id) => $"{Items}/{id}/retail-match-preview";

        var (missing, missingBody) = await SendAsync(app, "POST", url(gone), Retail("book_identity"));
        var (blocked, blockedBody) = await SendAsync(app, "POST", url(plain), Retail("book_identity"));
        var (noProvider, noProviderBody) = await SendAsync(app, "POST", url(work), Retail("book_identity", providerName: ""));
        var (badProviderId, badProviderIdBody) = await SendAsync(app, "POST", url(work), Retail("book_identity", providerId: "nope"));
        var (notTvdb, notTvdbBody) = await SendAsync(app, "POST", url(tv), Retail("show", providerName: "tmdb", providerId: Guid.NewGuid().ToString()));
        var (unsupported, unsupportedBody) = await SendAsync(app, "POST", url(work), Retail("mystery"));
        var (stale, staleBody) = await SendAsync(app, "POST", url(work), Retail("book_identity", expectedRevision: "old"));

        Assert.Equal(HttpStatusCode.NotFound, missing);
        Assert.Null(missingBody);
        Assert.Equal(HttpStatusCode.Conflict, blocked);
        Assert.Contains("never looks anything up", Detail(blockedBody), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, noProvider);
        Assert.Equal("Provider name, provider item ID, and a valid provider ID are required for a retail preview.", Detail(noProviderBody));
        Assert.Equal(HttpStatusCode.BadRequest, badProviderId);
        Assert.Equal("Provider name, provider item ID, and a valid provider ID are required for a retail preview.", Detail(badProviderIdBody));
        Assert.Equal(HttpStatusCode.BadRequest, notTvdb);
        Assert.Equal("Choose TheTVDB or TMDB for a show. Seasons and episodes require TheTVDB.", Detail(notTvdbBody));
        Assert.Equal(HttpStatusCode.BadRequest, unsupported);
        Assert.Equal("Unsupported target field group 'mystery' for media type 'Books'.", Detail(unsupportedBody));
        Assert.Equal(HttpStatusCode.Conflict, stale);
        Assert.Equal("This retail match changed while the item was open. Reload and review it again.", Detail(staleBody));
        Assert.NotEqual(asset, Guid.Empty);
    }

    [Fact]
    public async Task TheRetailMatchPreview_OfATvShowWithAnEpisodeResult_IsABadRequestThatNamesTheProblem()
    {
        var (tv, _) = SeedWork("Pilot", "TV");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "POST", $"{Items}/{tv}/retail-match-preview",
            Retail("show", providerName: "tvdb", providerId: WellKnownProviders.Tvdb.ToString(), providerItemId: "55",
                bridgeIds: new Dictionary<string, string> { ["tvdb_id"] = "10", ["tvdb_episode_id"] = "55" }));

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("Select a TheTVDB or TMDB series result to match the show; an episode or season result cannot be applied to the series.", Detail(body));
    }

    [Fact]
    public async Task TheRetailMatchPreview_OfABook_AnswersWhereTheItemWouldStayAndWhichRevisionWasSeen()
    {
        var (work, asset) = SeedBook("Dune");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "POST", $"{Items}/{work}/retail-match-preview", Retail("book_identity"));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(work, body!["entity_id"]!.GetValue<Guid>());
        Assert.Equal(asset, body["identity_target_id"]!.GetValue<Guid>());
        Assert.Equal("<none>", body["current_identity_revision"]!.GetValue<string>());
        Assert.False(body["requires_parent_move_confirmation"]!.GetValue<bool>());
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM metadata_claims"));
    }

    [Fact]
    public async Task TheRetailMatch_RefusesInTheOrderTheChecksRun_AndWritesNothingWhenItRefuses()
    {
        var (work, _) = SeedBook("Dune");
        var (tv, _) = SeedWork("Pilot", "TV");
        var (plain, plainAsset) = SeedBook("Plain");
        _lookupGuard.Blocked.Add(plainAsset);
        var gone = Guid.NewGuid();
        await using var app = await StartAsync();
        var url = (Guid id) => $"{Items}/{id}/retail-match";

        var (missing, missingBody) = await SendAsync(app, "POST", url(gone), Retail("book_identity"));
        var (blocked, blockedBody) = await SendAsync(app, "POST", url(plain), Retail("book_identity"));
        var (noItem, noItemBody) = await SendAsync(app, "POST", url(work), Retail("book_identity", providerItemId: ""));
        var (badProviderId, badProviderIdBody) = await SendAsync(app, "POST", url(work), Retail("book_identity", providerId: "nope"));
        var (notTvdb, notTvdbBody) = await SendAsync(app, "POST", url(tv), Retail("show", providerName: "tmdb", providerId: Guid.NewGuid().ToString()));
        var (unsupported, unsupportedBody) = await SendAsync(app, "POST", url(work), Retail("mystery"));
        var (stale, staleBody) = await SendAsync(app, "POST", url(work), Retail("book_identity", expectedRevision: "old"));

        Assert.Equal(HttpStatusCode.NotFound, missing);
        Assert.Null(missingBody);
        Assert.Equal(HttpStatusCode.Conflict, blocked);
        Assert.Contains("never looks anything up", Detail(blockedBody), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, noItem);
        Assert.Equal("Provider name and provider item ID are required.", Detail(noItemBody));
        Assert.Equal(HttpStatusCode.BadRequest, badProviderId);
        Assert.Equal("A valid provider ID is required for a retail replacement.", Detail(badProviderIdBody));
        Assert.Equal(HttpStatusCode.BadRequest, notTvdb);
        Assert.Equal("Choose TheTVDB or TMDB for a show. Seasons and episodes require TheTVDB.", Detail(notTvdbBody));
        Assert.Equal(HttpStatusCode.BadRequest, unsupported);
        Assert.Equal("Unsupported target field group 'mystery' for media type 'Books'.", Detail(unsupportedBody));
        Assert.Equal(HttpStatusCode.Conflict, stale);
        Assert.Equal("This retail match changed while the item was open. Reload and review it again.", Detail(staleBody));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM metadata_claims"));
        Assert.Empty(_hydration.Requests);
        Assert.Empty(_published.Messages);
    }

    [Fact]
    public async Task TheRetailMatch_OfASeriesOfBooks_PinsTheChoice_QueuesTheEnrichment_AndAnswersTheQueuedMessage()
    {
        var (work, asset) = SeedBook("Dune");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "POST", $"{Items}/{work}/retail-match", new
        {
            target_kind = "container",
            target_field_group = "series",
            provider_id = WellKnownProviders.AppleApi.ToString(),
            provider_name = "apple_books",
            provider_item_id = "1234",
            required_fields = new { series = "Dune Chronicles" },
            expected_identity_revision = "<none>",
        });

        Assert.True(status == HttpStatusCode.OK, body?.ToJsonString());
        Assert.Equal(work, body!["entity_id"]!.GetValue<Guid>());
        Assert.Equal("provider_only", body["link_state"]!.GetValue<string>());
        Assert.Equal(1, body["fields_applied"]!.GetValue<int>());
        Assert.Equal(
            "Match confirmed. This file was queued for the full enrichment cycle. People, artwork, relationships, and file write-back will continue in the background.",
            body["message"]!.GetValue<string>());
        Assert.Equal("RetailMatched", body["pipeline_state"]!.GetValue<string>());
        Assert.False(body["artwork_changed"]!.GetValue<bool>());
        Assert.False(string.IsNullOrWhiteSpace(body["identity_revision"]!.GetValue<string>()));
        Assert.NotNull(body["identity_job_id"]);
        var request = Assert.Single(_hydration.Requests);
        Assert.Equal(asset, request.EntityId);
        Assert.True(request.SkipRetailStage);
        Assert.True(request.IsUserResolution);
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM metadata_claims WHERE claim_key = 'series' AND claim_value = 'Dune Chronicles' AND is_user_locked = 0"));
        Assert.True(Scalar<int>("SELECT COUNT(*) FROM metadata_claims WHERE claim_key = 'match_pinned' AND claim_value = 'true'") >= 1);
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM system_activity WHERE detail LIKE 'Retail match replaced with %1234.'"));
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM system_activity WHERE action_type = 'HydrationEnqueued'"));
        Assert.Contains(_published.Messages, message => message.Name == SignalREvents.MetadataHarvested);
    }

    // ── Wikidata match ───────────────────────────────────────────────────────

    [Fact]
    public async Task TheWikidataMatch_RefusesAnItemThatIsGone_AnUnsupportedGroup_ABareReplace_AndAnUnknownAction()
    {
        var (work, _) = SeedBook("Dune");
        var gone = Guid.NewGuid();
        await using var app = await StartAsync();

        var (missing, missingBody) = await SendAsync(app, "POST", $"{Items}/{gone}/wikidata-match", Wikidata("book_identity"));
        var (unsupported, unsupportedBody) = await SendAsync(app, "POST", $"{Items}/{work}/wikidata-match", Wikidata("mystery"));
        var (noQid, noQidBody) = await SendAsync(app, "POST", $"{Items}/{work}/wikidata-match", Wikidata("book_identity", action: "replace"));
        var (unknown, unknownBody) = await SendAsync(app, "POST", $"{Items}/{work}/wikidata-match", Wikidata("book_identity", action: "explode"));

        Assert.Equal(HttpStatusCode.NotFound, missing);
        Assert.Null(missingBody);
        Assert.Equal(HttpStatusCode.BadRequest, unsupported);
        Assert.Equal("Unsupported target field group 'mystery' for media type 'Books'.", Detail(unsupportedBody));
        Assert.Equal(HttpStatusCode.BadRequest, noQid);
        Assert.Equal("QID is required when replacing a Wikidata match.", Detail(noQidBody));
        Assert.Equal(HttpStatusCode.BadRequest, unknown);
        Assert.Equal("Unsupported Wikidata match action.", Detail(unknownBody));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM metadata_claims"));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM system_activity"));
        Assert.Empty(_published.Messages);
    }

    [Fact]
    public async Task TheWikidataMatch_Replace_WritesTheQidAndTheAcceptedFields_QueuesAHydration_AndAnswersTheQueuedMessage()
    {
        var (work, asset) = SeedBook("Dune");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "POST", $"{Items}/{work}/wikidata-match", new
        {
            target_kind = "item",
            target_field_group = "book_identity",
            action = "replace",
            qid = " Q190192 ",
            suggested_fields = new { year = "1965", ignored = "x" },
            accepted_suggested_keys = new[] { "year", "ignored" },
        });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("linked", body!["link_state"]!.GetValue<string>());
        Assert.Equal(2, body["fields_applied"]!.GetValue<int>());
        Assert.StartsWith("Match confirmed.", body["message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal("QidResolved", body["pipeline_state"]!.GetValue<string>());
        Assert.NotNull(body["identity_job_id"]);
        Assert.True(Scalar<int>("SELECT COUNT(*) FROM metadata_claims WHERE claim_key = 'wikidata_qid' AND claim_value = 'Q190192'") == 1, "qid claim");
        Assert.True(Scalar<int>("SELECT COUNT(*) FROM metadata_claims WHERE claim_key = 'year' AND claim_value = '1965' AND is_user_locked = 1") == 1, "year claim");
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM metadata_claims WHERE claim_key = 'ignored'"));
        var request = Assert.Single(_hydration.Requests);
        Assert.Equal(asset, request.EntityId);
        Assert.Equal("Q190192", request.PreResolvedQid);
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM system_activity WHERE action_type = 'HydrationEnqueued'"));
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM system_activity WHERE detail LIKE 'Wikidata match action ''replace'' applied. QID:  Q190192 .'"));
        Assert.Contains(_published.Messages, message => message.Name == SignalREvents.MetadataHarvested);
    }

    [Theory]
    [InlineData("clear", "Wikidata identity cleared; retail match kept.")]
    [InlineData("mark_missing", "Retail match kept; Wikidata marked missing.")]
    [InlineData("reject", "Wikidata identity rejected; retail match kept.")]
    public async Task TheWikidataMatch_ClearMarkMissingAndReject_KeepTheRetailMatch_AndQueueNothing(string action, string message)
    {
        var (work, _) = SeedBook("Dune");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "POST", $"{Items}/{work}/wikidata-match", Wikidata("book_identity", action: action, qid: "Q1"));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("provider_only", body!["link_state"]!.GetValue<string>());
        Assert.Equal(message, body["message"]!.GetValue<string>());
        Assert.Equal(message, body["link_status_label"]!.GetValue<string>());
        Assert.Equal(0, body["fields_applied"]!.GetValue<int>());
        Assert.Empty(_hydration.Requests);
        Assert.Equal(1, Scalar<int>($"SELECT COUNT(*) FROM system_activity WHERE detail LIKE 'Wikidata match action ''{action}'' applied.%'"));
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static object Search(string group, string? query = null) =>
        new { target_kind = "item", target_field_group = group, search_mode = "retail_only", query_override = query };

    private static object Apply(string group) =>
        new { target_kind = "item", target_field_group = group, link_state = "text_only" };

    private static object Wikidata(string group, string action = "replace", string? qid = null) =>
        new { target_kind = "item", target_field_group = group, action, qid };

    private static object Retail(
        string group,
        string providerName = "apple_books",
        string? providerId = null,
        string providerItemId = "1234",
        string? expectedRevision = null,
        Dictionary<string, string>? bridgeIds = null) =>
        new
        {
            target_kind = group == "show" ? "container" : "item",
            target_field_group = group,
            provider_id = providerId ?? Guid.NewGuid().ToString(),
            provider_name = providerName,
            provider_item_id = providerItemId,
            expected_identity_revision = expectedRevision,
            bridge_ids = bridgeIds ?? new Dictionary<string, string>(),
        };

    private static string? Detail(JsonNode? body) => body?["detail"]?.GetValue<string>();

    private static async Task<(HttpStatusCode Status, JsonNode? Body)> SendAsync(TestApplication app, string method, string url, object? body = null)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        using var response = await app.Client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        Assert.False(response.StatusCode == HttpStatusCode.InternalServerError, text);
        return (response.StatusCode, string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text));
    }

    private (Guid Work, Guid Asset) SeedBook(string title, Guid? library = null) => SeedWork(title, "Books", library);

    private (Guid Work, Guid Asset) SeedWork(string title, string mediaType, Guid? library = null)
    {
        var workId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        InsertWork(workId, mediaType, "standalone", parent: null, ordinal: null, parentKey: null);
        InsertFile(workId, assetId, title, library ?? _library);
        return (workId, assetId);
    }

    private (Guid Work, Guid Asset) SeedVideo(string title) => SeedWork(title, "Videos");

    /// <summary>A series of videos, in the order given; the series' own title is its parent record's title.</summary>
    private (Guid Series, List<(Guid Work, Guid Asset)> Videos) SeedVideoSeries(string seriesTitle, params string[] videoTitles)
    {
        var series = Guid.NewGuid();
        InsertWork(series, "Videos", "parent", parent: null, ordinal: null, parentKey: $"series:{series:N}");
        Execute("INSERT INTO canonical_values (entity_id, key, value, last_scored_at) VALUES (@series, 'title', @title, CURRENT_TIMESTAMP);",
            new { series, title = seriesTitle });
        var videos = new List<(Guid Work, Guid Asset)>();
        for (var i = 0; i < videoTitles.Length; i++)
        {
            var work = Guid.NewGuid();
            var asset = Guid.NewGuid();
            InsertWork(work, "Videos", "child", series, i + 1, parentKey: null);
            InsertFile(work, asset, videoTitles[i], _library);
            videos.Add((work, asset));
        }

        return (series, videos);
    }

    private void InsertWork(Guid id, string mediaType, string kind, Guid? parent, int? ordinal, string? parentKey) =>
        Execute("""
            INSERT INTO works (id, media_type, work_kind, curator_state, parent_work_id, ordinal, ordinal_sort, parent_key)
            VALUES (@id, @mediaType, @kind, 'accepted', @parent, @ordinal, @ordinal, @parentKey);
            """, new { id, mediaType, kind, parent, ordinal, parentKey });

    private void InsertFile(Guid workId, Guid assetId, string title, Guid library)
    {
        var editionId = Guid.NewGuid();
        Execute("""
            INSERT INTO editions (id, work_id) VALUES (@editionId, @workId);
            INSERT INTO media_assets (id, edition_id, content_hash, file_path_root, presented_at, library_id)
            VALUES (@assetId, @editionId, @hash, @path, CURRENT_TIMESTAMP, @library);
            INSERT INTO canonical_values (entity_id, key, value, last_scored_at)
            VALUES (@assetId, 'title', @title, CURRENT_TIMESTAMP);
            """, new
        {
            editionId,
            workId,
            assetId,
            hash = Guid.NewGuid().ToString("N"),
            path = $"C:/library/{assetId:N}.mkv",
            library = library.ToString("D"),
            title,
        });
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

    private List<T> Query<T>(string sql, object? parameters = null)
    {
        using var connection = _database.CreateConnection();
        return connection.Query<T>(sql, parameters).ToList();
    }

    /// <summary>
    /// Starts the route table. A person (the default) is checked against the library they may see; an application is checked file by file
    /// by the authorization evaluator, which refuses the files a test hides, so a test can pass the route's entry check and refuse a later one.
    /// </summary>
    private async Task<TestApplication> StartAsync(bool asApplication = false)
    {
        var authority = asApplication
            ? new RequestAuthority(PrincipalKind.ServiceApplication, true, null, null, Guid.NewGuid(), ApplicationEnabled: true)
            : new RequestAuthority(
                PrincipalKind.Human,
                true,
                AccountId: _account,
                ActiveProfileId: _me,
                SessionId: Guid.NewGuid(),
                AccountEnabled: true,
                ActiveProfileInUserHousehold: true,
                ActiveProfileIsServerAdministrator: true);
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
        builder.Services.Configure<MediaEngine.Ingestion.Models.IngestionOptions>(_ => { });
        builder.Services.AddSingleton<IDatabaseConnection>(_database);
        builder.Services.AddTuvimaStorage();
        builder.Services.AddTuvimaDisplay();
        builder.Services.AddSingleton<IConfigurationLoader>(new ConfigurationDirectoryLoader(_configDirectory));
        builder.Services.AddSingleton(new MediaEngine.Application.Display.BrowseFolderScope(null!, null!));
        builder.Services.AddSingleton(new MediaEngine.Domain.Services.AssetPathService(Path.Combine(Path.GetTempPath(), "tuvima_item_canonical_pins_library")));
        builder.Services.AddSingleton<MediaEngine.Application.Artwork.ArtworkAssetService>();
        builder.Services.AddSingleton<IVaultLibraryRepository>(new FixedVaultLibraries());
        builder.Services.AddSingleton<IHouseholdLibraryAccessRepository, TestLibraryVisibility.NoHouseholdLibraries>();
        builder.Services.AddSingleton<LibraryVisibilityRule>();
        builder.Services.AddSingleton<IRequestAuthorityResolver>(new FixedAuthorityResolver(authority));
        builder.Services.AddSingleton<IAccountAccessDecisionService>(new LibraryAccess(_library));
        builder.Services.AddSingleton<MediaEngine.Domain.Contracts.IAuthorizationEvaluator>(new EntityEvaluator(_deniedAssets));
        builder.Services.AddScoped<CatalogueResourceAuthorizationService>();
        builder.Services.AddSingleton<IArtworkPaletteService, MediaEngine.Providers.Services.ArtworkPaletteService>();

        // The outside world: nothing here reaches a provider, the network or a file.
        builder.Services.RemoveAll<IFileWriteQueue>();
        builder.Services.AddSingleton<IFileWriteQueue>(_fileWrites);
        builder.Services.RemoveAll<IEventPublisher>();
        builder.Services.AddSingleton<IEventPublisher>(_published);
        builder.Services.RemoveAll<IHydrationPipelineService>();
        builder.Services.AddSingleton<IHydrationPipelineService>(_hydration);
        builder.Services.RemoveAll<IExternalLookupGuard>();
        builder.Services.AddSingleton<IExternalLookupGuard>(_lookupGuard);
        Shell<MediaEngine.Providers.Services.TmdbRetailClient>(builder.Services);
        builder.Services.RemoveAll<ILibraryFolderResolver>();
        builder.Services.AddSingleton<ILibraryFolderResolver>(new NoLibraryFolders());
        builder.Services.RemoveAll<IEnumerable<IExternalMetadataProvider>>();
        builder.Services.AddSingleton<IEnumerable<IExternalMetadataProvider>>(new List<IExternalMetadataProvider>());
        builder.Services.RemoveAll<MediaEngine.Providers.Helpers.TimelineRecorder>();
        builder.Services.AddSingleton(provider => new MediaEngine.Providers.Helpers.TimelineRecorder(provider.GetRequiredService<IEntityTimelineRepository>()));
        builder.Services.RemoveAll<MediaEngine.Ingestion.Organise.VideoOrderRenamer>();
        builder.Services.AddSingleton(provider => new MediaEngine.Ingestion.Organise.VideoOrderRenamer(
            provider.GetRequiredService<IMediaAssetRepository>(), null!, null!, null!,
            NullLogger<MediaEngine.Ingestion.Organise.VideoOrderRenamer>.Instance));
        builder.Services.RemoveAll<EditorSeriesGuard>();
        builder.Services.AddSingleton(provider => new EditorSeriesGuard(provider.GetRequiredService<IDatabaseConnection>(), new StubNavigation(_seriesWorks)));
        builder.Services.RemoveAll<IProviderAudienceGate>();
        builder.Services.AddSingleton<IProviderAudienceGate>(new OpenAudienceGate());
        builder.Services.RemoveAll<IVideoOnlineLookup>();
        builder.Services.AddSingleton<IVideoOnlineLookup>(new NoOnlineLookup());
        Shell<MediaEngine.Providers.Workers.CoverArtWorker>(builder.Services);
        Shell<MediaEngine.Providers.Services.ProviderApiClient>(builder.Services);
        Shell<MediaEngine.Providers.Services.MusicBrainzReleaseClient>(builder.Services);
        Shell<MediaEngine.Providers.Services.AppleRetailClient>(builder.Services);
        Shell<MediaEngine.Providers.Services.RetailMatchPreviewService>(builder.Services);
        Shell<MediaEngine.Providers.Services.WikidataMatchPreviewService>(builder.Services);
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
        app.MapItemCanonicalEndpoints();
        await app.StartAsync();
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>();
        return new TestApplication(app, new Uri(addresses!.Addresses.Single()));
    }

    // A provider client the covered routes never reach: present so the route can be built, empty so reaching it would throw.
    private static void Shell<T>(IServiceCollection services) where T : class
    {
        services.RemoveAll<T>();
        services.AddSingleton(_ => (T)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(T)));
    }

    public void Dispose()
    {
        TestTemp.ReleaseSqlitePool(_databasePath);
        try { _database.Dispose(); } catch (ObjectDisposedException) { /* Already closed by the pool sweep. */ }
        try { File.Delete(_databasePath); } catch (IOException) { /* The OS temp sweep removes a handle SQLite releases late. */ }
        try { Directory.Delete(_configDirectory, recursive: true); } catch (IOException) { /* The OS temp sweep removes it later. */ }
    }

    private sealed class FixedAuthorityResolver(RequestAuthority authority) : IRequestAuthorityResolver
    {
        public ValueTask<RequestAuthority> ResolveAsync(HttpContext context, CancellationToken ct = default) =>
            ValueTask.FromResult(authority);
    }

    private sealed class LibraryAccess(Guid libraryId) : IAccountAccessDecisionService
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
            ValueTask.FromResult(AuthorizationDecision.Allow());
    }

    /// <summary>Allows everything except the files it was told to hide, so a test can pass the route's own check and refuse a later one.</summary>
    private sealed class EntityEvaluator(HashSet<Guid> denied) : MediaEngine.Domain.Contracts.IAuthorizationEvaluator
    {
        public ValueTask<AuthorizationDecision> EvaluateAsync(
            RequestAuthority authority,
            AuthorizationRequirement requirement,
            ResourceAuthorizationContext? resource,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(resource is not null && Guid.TryParse(resource.ResourceId, out var id) && denied.Contains(id)
                ? AuthorizationDecision.Deny(AuthorizationDenialReason.DisabledPrincipal)
                : AuthorizationDecision.Allow());
    }

    private sealed class TestAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
            Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(
                new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "item-canonical-pin-test")], Scheme.Name)),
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

    private sealed class SpyFileWrites : IFileWriteQueue
    {
        public List<(Guid Asset, string Trigger)> Queued { get; } = [];

        public bool Fail { get; set; }

        public Task EnqueueAssetAsync(Guid assetId, string trigger, CancellationToken ct = default)
        {
            if (Fail)
            {
                throw new InvalidOperationException("The write list is unavailable.");
            }

            Queued.Add((assetId, trigger));
            return Task.CompletedTask;
        }

        public Task EnqueueAssetsAsync(IReadOnlyCollection<Guid> assetIds, string trigger, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task EnqueueViewItemAsync(Guid localItemId, string trigger, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class SpyPublisher : IEventPublisher
    {
        public List<(string Name, object Payload)> Messages { get; } = [];

        public Task PublishAsync<TPayload>(string eventName, TPayload payload, CancellationToken ct = default)
            where TPayload : notnull
        {
            Messages.Add((eventName, payload));
            return Task.CompletedTask;
        }
    }

    private sealed class SpyHydration : IHydrationPipelineService
    {
        public List<HarvestRequest> Requests { get; } = [];

        public ValueTask<Guid> EnqueueAsync(HarvestRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return ValueTask.FromResult(Guid.NewGuid());
        }

        public Task<HydrationResult> RunSynchronousAsync(HarvestRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class SpyLookupGuard : IExternalLookupGuard
    {
        public HashSet<Guid> Blocked { get; } = [];

        public bool BlocksLibrary(string? libraryId) => false;

        public IReadOnlyCollection<string> GetBlockedLibraryIds() => [];

        public Task<bool> BlocksEntityAsync(Guid entityId, CancellationToken ct = default) =>
            Task.FromResult(Blocked.Contains(entityId));
    }

    private sealed class OpenAudienceGate : IProviderAudienceGate
    {
        public Task<bool> MayAskAboutItemAsync(string providerName, Guid assetOrWorkId, CancellationToken ct = default) => Task.FromResult(true);

        public Task<bool> MayAskAboutLibraryAsync(string providerName, string? libraryId, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class NoOnlineLookup : IVideoOnlineLookup
    {
        public Task<VideoOnlineInfo?> LookupAsync(string youtubeVideoId, CancellationToken ct = default) => Task.FromResult<VideoOnlineInfo?>(null);
    }

    /// <summary>Answers that a work is a Series (a container with a child) for the works it was told about, and that nothing else is.</summary>
    private sealed class StubNavigation(HashSet<Guid> seriesWorks) : IMediaEditorNavigationReadService
    {
        public Task<MediaEditorNavigatorEnvelope?> GetNavigatorAsync(Guid entityId, CancellationToken ct, bool structureOnly = false)
        {
            if (!seriesWorks.Contains(entityId))
            {
                return Task.FromResult<MediaEditorNavigatorEnvelope?>(null);
            }

            var node = new MediaEditorNavigatorNodeEnvelope(
                entityId, null, entityId, "scope", "series", "Series", "Dune Chronicles", null, null, 0, true, false, true, null, null, [], true, true, false, 0);
            return Task.FromResult<MediaEditorNavigatorEnvelope?>(
                new MediaEditorNavigatorEnvelope(true, "Books", entityId, entityId, "Series", "Dune Chronicles", null, [node]));
        }
    }

    private sealed class NoLibraryFolders : ILibraryFolderResolver
    {
        public LibraryFolderEntry? ResolveById(string libraryId) => null;

        public LibraryFolderEntry? ResolveForPath(string absolutePath) => null;

        public ResolvedLibrarySource? ResolveSourceForPath(string absolutePath) => null;

        public string? ResolveSourcePath(string absolutePath) => null;
    }
}
