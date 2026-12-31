using System.Net;
using System.Text.Json.Nodes;
using Dapper;
using MediaEngine.Api.Services.ReadServices;
using MediaEngine.Application.Display;
using MediaEngine.Application.ReadServices;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;
using MediaEngine.Storage.Display;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace MediaEngine.Api.Tests;

/// <summary>
/// The Dashboard's Universe page read (<c>GET /universe/{qid}/overview</c>) and the "Part of" line, run through the same
/// real host, display projection and data store as the helper-app Universe read it is built on.
/// </summary>
public sealed partial class CollectionClientEndpointsTests
{
    private const string GraphActions = "/api/v1/graph-actions";
    private const string BetaSeriesQid = "Q9000";

    private int _projectionLoads;

    [Theory]
    [InlineData("One", true)]
    [InlineData("Two", false)]
    public async Task Universe_AudioEditionRequiresMatchingIdentityAndTitle(string audioTitle, bool linked)
    {
        SeedUniverse("Q7009", "Reader", [("Books", "One"), ("Audiobooks", audioTitle)], oneSeries: true);
        using (var connection = _database.CreateConnection())
        {
            connection.Execute("""
                UPDATE works SET wikidata_qid = 'Q7010'
                WHERE collection_id IN (SELECT id FROM collections WHERE parent_collection_id IN
                    (SELECT id FROM collections WHERE wikidata_qid = 'Q7009'));
                """);
        }

        await using var app = await StartAsync(mapGraphActions: true);
        var page = await GetJsonAsync(app, $"{GraphActions}/universe/Q7009/overview");
        Assert.Equal(linked, page.ToJsonString().Contains("audio-edition", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Overview_UsesTheSameShelfOrderAndCountsAsTheHelperAppRead()
    {
        SeedCast();
        AddRelationship("Q8100", "based_on", "Q8101");
        await using var app = await StartAsync(mapGraphActions: true);

        var overview = await GetJsonAsync(app, $"{GraphActions}/universe/{UniverseQid}/overview");
        var helperRead = await GetJsonAsync(app, $"/api/v1/universe/{UniverseQid}");

        // The page's detail is the helper-app answer, field for field: same shelves in the same order, same counts. Each card's
        // sort timestamp can fall back to the moment of the read, so it is left out of the comparison (two reads, two moments).
        // The one difference: the page leaves cast and adaptations empty, because it reads those rows (with their sources)
        // from connections.
        WithoutSortTimestamps(helperRead);
        WithoutSortTimestamps(overview["detail"]);
        var helperCast = helperRead["cast"]!.AsArray().Select(row => row!.DeepClone()).ToList();
        var helperAdaptations = helperRead["adaptations"]!.AsArray().Select(row => row!.DeepClone()).ToList();
        Assert.NotEmpty(helperCast);
        var helperWithoutLists = (JsonObject)helperRead.DeepClone();
        helperWithoutLists["cast"] = new JsonArray();
        helperWithoutLists["adaptations"] = new JsonArray();
        Assert.True(
            JsonNode.DeepEquals(helperWithoutLists, overview["detail"]),
            $"The page detail differs from the helper-app read.\npage:   {overview["detail"]!.ToJsonString()}\nhelper: {helperRead.ToJsonString()}");
        Assert.Empty(overview["detail"]!["cast"]!.AsArray());
        Assert.Empty(overview["detail"]!["adaptations"]!.AsArray());
        // The connections carry the very same rows, in the same order.
        var connections = overview["connections"]!;
        Assert.Equal(
            helperCast.Select(row => row.ToJsonString()),
            connections["cast"]!.AsArray().Select(row => row!["member"]!.ToJsonString()));
        Assert.Equal(
            helperAdaptations.Select(row => row.ToJsonString()),
            connections["adaptations"]!.AsArray().Select(row => row!["adaptation"]!.ToJsonString()));
        Assert.Equal(
            helperRead["shelves"]!.AsArray().Select(shelf => shelf!["collection_id"]!.GetValue<Guid>()),
            overview["detail"]!["shelves"]!.AsArray().Select(shelf => shelf!["collection_id"]!.GetValue<Guid>()));
        Assert.Equal(helperRead["item_count"]!.GetValue<int>(), overview["detail"]!["item_count"]!.GetValue<int>());
        Assert.Equal(helperRead["series_count"]!.GetValue<int>(), overview["detail"]!["series_count"]!.GetValue<int>());
        // Hero, Villain, Hidden Villain and the three works' things are the entities the profile can see here.
        Assert.Equal(6, overview["graph_entity_count"]!.GetValue<int>());
        Assert.Equal(1, overview["graph_relationship_count"]!.GetValue<int>());
        Assert.Null(overview["standalone"]);
    }

    private static void WithoutSortTimestamps(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                obj.Remove("sortTimestamp");
                foreach (var child in obj.Select(pair => pair.Value).ToList())
                {
                    WithoutSortTimestamps(child);
                }

                break;
            case JsonArray array:
                foreach (var child in array)
                {
                    WithoutSortTimestamps(child);
                }

                break;
        }
    }

    [Fact]
    public async Task Overview_IsNotFound_ForAProfileThatCannotSeeTheUniverse()
    {
        // The adult Universe holds only R-rated items; a limited profile gets the same answer as for a Universe that does not exist.
        SetContentLimit("PG");
        await using var app = await StartAsync(mapGraphActions: true);

        var hidden = await SnapshotAsync(app, $"{GraphActions}/universe/Q5000/overview");
        var unknown = await SnapshotAsync(app, $"{GraphActions}/universe/Q999999/overview");
        var notAQid = await SnapshotAsync(app, $"{GraphActions}/universe/not-a-qid/overview");

        Assert.Equal(HttpStatusCode.NotFound, hidden.Status);
        Assert.Equal(unknown, hidden);
        Assert.Equal(HttpStatusCode.NotFound, notAQid.Status);

        SetContentLimit(null);
        using var adult = await app.Client.GetAsync($"{GraphActions}/universe/Q5000/overview");
        Assert.Equal(HttpStatusCode.OK, adult.StatusCode);
    }

    [Fact]
    public async Task MissingEntries_AreOmitted_UntilTheProfileTicksShowMissingForTheSeries()
    {
        SeedBetaManifest();
        await using var app = await StartAsync(mapGraphActions: true);

        // A Series always starts unticked: the count is still told, the entries are not listed.
        var untouched = BetaMissing(await GetJsonAsync(app, $"{GraphActions}/universe/{UniverseQid}/overview"));
        Assert.False(untouched["show_missing"]!.GetValue<bool>());
        Assert.Equal(1, untouched["missing_count"]!.GetValue<int>());
        Assert.Empty(untouched["items"]!.AsArray());

        // The profile ticks this Series: its missing entries are listed.
        await new ProfileSequencePreferencesRepository(_database)
            .SaveAsync(MediaEngine.Domain.Aggregates.Profile.SeedProfileId, "books", BetaSeriesQid, showMissing: true);
        var ticked = BetaMissing(await GetJsonAsync(app, $"{GraphActions}/universe/{UniverseQid}/overview"));
        Assert.True(ticked["show_missing"]!.GetValue<bool>());

        // Unticking again is the profile's own choice too.
        await new ProfileSequencePreferencesRepository(_database)
            .SaveAsync(MediaEngine.Domain.Aggregates.Profile.SeedProfileId, "books", BetaSeriesQid, showMissing: false);
        var unticked = BetaMissing(await GetJsonAsync(app, $"{GraphActions}/universe/{UniverseQid}/overview"));
        Assert.False(unticked["show_missing"]!.GetValue<bool>());
        Assert.Equal(1, unticked["missing_count"]!.GetValue<int>());
        Assert.Empty(unticked["items"]!.AsArray());
    }

    [Fact]
    public async Task MissingEntries_AreListed_WhenTheProfileTicksShowMissing()
    {
        var (betaOne, _) = SeedBetaManifest();
        await using var app = await StartAsync(mapGraphActions: true);

        await new ProfileSequencePreferencesRepository(_database)
            .SaveAsync(MediaEngine.Domain.Aggregates.Profile.SeedProfileId, "books", BetaSeriesQid, showMissing: true);
        var shown = BetaMissing(await GetJsonAsync(app, $"{GraphActions}/universe/{UniverseQid}/overview"));
        Assert.True(shown["show_missing"]!.GetValue<bool>());
        Assert.Equal(1, shown["missing_count"]!.GetValue<int>());
        // Only the main-sequence entry is listed (the supplementary one is not), placed after the work it follows.
        var item = Assert.Single(shown["items"]!.AsArray())!;
        Assert.Equal("Beta Missing", item["label"]!.GetValue<string>());
        Assert.Equal("2", item["raw_ordinal"]!.GetValue<string>());
        Assert.Equal(2.0, item["parsed_ordinal"]!.GetValue<double>());
        Assert.Equal("Q9002", item["item_qid"]!.GetValue<string>());
        Assert.Equal(betaOne, item["after_work_id"]!.GetValue<Guid>());
    }

    [Theory]
    // tick stored under the collection id, tick stored under the QID, expected
    [InlineData(null, null, false)]
    [InlineData(true, null, true)]
    [InlineData(false, null, false)]
    [InlineData(null, true, true)]
    [InlineData(null, false, false)]
    // The Series panel keys a local Series' tick by its collection id first: it wins over a tick stored under the QID.
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    public async Task MissingEntries_FollowTheProfilesOwnTick_ForEveryWayItCanBeStored(
        bool? byCollectionId, bool? byQid, bool expected)
    {
        SeedBetaManifest();
        var preferences = new ProfileSequencePreferencesRepository(_database);
        if (byCollectionId is { } collectionChoice)
        {
            await preferences.SaveAsync(MediaEngine.Domain.Aggregates.Profile.SeedProfileId, "books", _beta.ToString("D"), collectionChoice);
        }

        if (byQid is { } qidChoice)
        {
            await preferences.SaveAsync(MediaEngine.Domain.Aggregates.Profile.SeedProfileId, "books", BetaSeriesQid, qidChoice);
        }

        await using var app = await StartAsync(mapGraphActions: true);

        var missing = BetaMissing(await GetJsonAsync(app, $"{GraphActions}/universe/{UniverseQid}/overview"));

        Assert.Equal(expected, missing["show_missing"]!.GetValue<bool>());
        Assert.Equal(expected ? 1 : 0, missing["items"]!.AsArray().Count);
        Assert.Equal(1, missing["missing_count"]!.GetValue<int>());
    }

    [Fact]
    public void TheSharedRule_NamesTheSamePolicyEntryForEveryWayAMediaTypeIsWritten()
    {
        Assert.Equal("books", MediaEngine.Domain.Services.SeriesMissingItemVisibility.PolicyKey("Books"));
        Assert.Equal("books", MediaEngine.Domain.Services.SeriesMissingItemVisibility.PolicyKey("Book"));
        Assert.Equal("movies", MediaEngine.Domain.Services.SeriesMissingItemVisibility.PolicyKey("Movie"));
        Assert.Equal("tv", MediaEngine.Domain.Services.SeriesMissingItemVisibility.PolicyKey("TV"));
        Assert.Equal("audiobooks", MediaEngine.Domain.Services.SeriesMissingItemVisibility.PolicyKey("Audiobooks"));
        Assert.Equal("comics", MediaEngine.Domain.Services.SeriesMissingItemVisibility.PolicyKey("Comic"));
        Assert.Equal("music", MediaEngine.Domain.Services.SeriesMissingItemVisibility.PolicyKey("Music"));
        Assert.Null(MediaEngine.Domain.Services.SeriesMissingItemVisibility.PolicyKey("Unknown"));
        var id = Guid.NewGuid();
        Assert.Equal([id.ToString("D"), "Q9"], MediaEngine.Domain.Services.SeriesMissingItemVisibility.OverrideKeys(id, " Q9 "));
    }

    [Fact]
    public async Task Overview_ListsWorksThatBelongDirectlyToTheUniverse_AsStandalone()
    {
        AddWork("Movies", "Standalone Film", "PG", _universe, ".mkv");
        await using var app = await StartAsync(mapGraphActions: true);

        var overview = await GetJsonAsync(app, $"{GraphActions}/universe/{UniverseQid}/overview");

        var standalone = overview["standalone"]!;
        Assert.Equal("Standalone", standalone["title"]!.GetValue<string>());
        Assert.Equal(
            ["Standalone Film"],
            standalone["items"]!.AsArray().Select(card => card!["title"]!.GetValue<string>()).ToArray());
        // It is not counted as a Series, and the Series shelves are unchanged.
        Assert.Equal(3, overview["detail"]!["series_count"]!.GetValue<int>());
    }

    [Fact]
    public async Task Overview_CountsStandaloneWorksInTheHeroTotals_ButTheHelperAppReadStaysAsItWas()
    {
        AddWork("Music", "Standalone Song", "G", _universe, ".mp3");
        await using var app = await StartAsync(mapGraphActions: true);

        var overview = await GetJsonAsync(app, $"{GraphActions}/universe/{UniverseQid}/overview");
        var helperRead = await GetJsonAsync(app, $"/api/v1/universe/{UniverseQid}");

        // 7 works across two formats in the Series, as the helper apps see them; the page adds the standalone song and its format.
        Assert.Equal(7, helperRead["item_count"]!.GetValue<int>());
        Assert.Equal(2, helperRead["media_types"]!.AsArray().Count);
        Assert.Equal(8, overview["detail"]!["item_count"]!.GetValue<int>());
        Assert.Equal(3, overview["detail"]!["media_types"]!.AsArray().Count);
        Assert.Equal(3, overview["detail"]!["series_count"]!.GetValue<int>());
    }

    [Fact]
    public async Task Overview_OpensAUniverseWhoseOnlyVisibleWorksAreStandalone_WhileTheHelperAppReadStillHasNothingToShow()
    {
        SeedUniverse("Q7100", "Lone World", [], standalone: [("Movies", "Only Film")]);
        await using var app = await StartAsync(mapGraphActions: true);

        var overview = await GetJsonAsync(app, $"{GraphActions}/universe/Q7100/overview");

        Assert.Empty(overview["detail"]!["shelves"]!.AsArray());
        Assert.Equal(0, overview["detail"]!["series_count"]!.GetValue<int>());
        Assert.Equal(1, overview["detail"]!["item_count"]!.GetValue<int>());
        Assert.Equal(
            ["Only Film"],
            overview["standalone"]!["items"]!.AsArray().Select(card => card!["title"]!.GetValue<string>()).ToArray());
        // Helper apps list Series; a Universe with none is still not theirs to open.
        using var helper = await app.Client.GetAsync("/api/v1/universe/Q7100");
        Assert.Equal(HttpStatusCode.NotFound, helper.StatusCode);
        // And a Universe with nothing visible at all is still not found.
        SeedUniverse("Q7101", "Empty World", [], standalone: []);
        using var empty = await app.Client.GetAsync($"{GraphActions}/universe/Q7101/overview");
        Assert.Equal(HttpStatusCode.NotFound, empty.StatusCode);
    }

    [Fact]
    public async Task Overview_ReportsHowFarEnrichmentHasGot()
    {
        await using var app = await StartAsync(mapGraphActions: true);

        var before = (await GetJsonAsync(app, $"{GraphActions}/universe/{UniverseQid}/overview"))["enrichment"]!;
        Assert.Equal("not_started", before["state"]!.GetValue<string>());
        Assert.Equal(0, before["enriched_work_count"]!.GetValue<int>());
        var workCount = before["work_count"]!.GetValue<int>();
        Assert.True(workCount >= 2);

        // Partial coverage alone does not mean a job is running.
        MarkEnriched("Alpha One");
        var partway = (await GetJsonAsync(app, $"{GraphActions}/universe/{UniverseQid}/overview"))["enrichment"]!;
        Assert.Equal("partial", partway["state"]!.GetValue<string>());
        Assert.Equal(1, partway["enriched_work_count"]!.GetValue<int>());
        Assert.Equal(workCount, partway["work_count"]!.GetValue<int>());

        MarkEveryWorkEnriched();
        var done = (await GetJsonAsync(app, $"{GraphActions}/universe/{UniverseQid}/overview"))["enrichment"]!;
        Assert.Equal("ready", done["state"]!.GetValue<string>());
        Assert.Equal(workCount, done["enriched_work_count"]!.GetValue<int>());
    }

    [Fact]
    public async Task UniverseLink_Appears_ForEveryUniverseTheProfileCanOpen()
    {
        // One Series in one format: the Universe icon still shows, because the page opens.
        SeedUniverse("Q7001", "Lonely World", [("Movies", "Lonely One")]);
        // Two Series in one format.
        SeedUniverse("Q7002", "Paired World", [("Movies", "Paired One"), ("Movies", "Paired Two")]);
        // One Series holding two formats.
        SeedUniverse("Q7003", "Mixed World", [("Movies", "Mixed Film"), ("Books", "Mixed Novel")], oneSeries: true);
        // One Series in one format, plus a standalone work of another format: the Universe holds two formats.
        SeedUniverse("Q7004", "Spread World", [("Movies", "Spread One")], standalone: [("Books", "Spread Novel")]);
        await using var app = await StartAsync(mapGraphActions: true);

        Assert.Equal("Lonely World", (await GetJsonAsync(app, "/test/universe-link/Q7001"))["link"]!["name"]!.GetValue<string>());
        Assert.Equal("Spread World", (await GetJsonAsync(app, "/test/universe-link/Q7004"))["link"]!["name"]!.GetValue<string>());
        var paired = (await GetJsonAsync(app, "/test/universe-link/Q7002"))["link"]!;
        Assert.Equal("Q7002", paired["qid"]!.GetValue<string>());
        Assert.Equal("Paired World", paired["name"]!.GetValue<string>());
        Assert.Equal("Mixed World", (await GetJsonAsync(app, "/test/universe-link/Q7003"))["link"]!["name"]!.GetValue<string>());

        // Nothing is linked for a QID that is no Universe, or one the profile cannot see.
        Assert.Null((await GetJsonAsync(app, "/test/universe-link/Q4243"))["link"]);
        Assert.Null((await GetJsonAsync(app, "/test/universe-link/not-a-qid"))["link"]);
        SetContentLimit("PG");
        Assert.Null((await GetJsonAsync(app, "/test/universe-link/Q5000"))["link"]);
    }

    [Fact]
    public async Task ThePartOfCheck_IsRemembered_SoASecondPageOfTheSameUniverseDoesNotReloadTheLibrary()
    {
        SeedUniverse("Q7002", "Paired World", [("Movies", "Paired One"), ("Movies", "Paired Two")]);
        await using var app = await StartAsync(mapGraphActions: true);

        var first = await GetJsonAsync(app, "/test/universe-link/Q7002?onlyLink=true");
        var loadsAfterTheFirstPage = Volatile.Read(ref _projectionLoads);
        var second = await GetJsonAsync(app, "/test/universe-link/Q7002?onlyLink=true");

        Assert.True(loadsAfterTheFirstPage > 0, "The first page has to read the library to decide.");
        Assert.Equal(loadsAfterTheFirstPage, Volatile.Read(ref _projectionLoads));
        Assert.Equal(first.ToJsonString(), second.ToJsonString());
        // Another Universe is a different question, and its answer is remembered too.
        SeedUniverse("Q7001", "Lonely World", [("Movies", "Lonely One")]);
        await GetJsonAsync(app, "/test/universe-link/Q7001?onlyLink=true");
        var loadsAfterTheOtherUniverse = Volatile.Read(ref _projectionLoads);
        Assert.True(loadsAfterTheOtherUniverse > loadsAfterTheFirstPage);
        Assert.Equal("Lonely World", (await GetJsonAsync(app, "/test/universe-link/Q7001?onlyLink=true"))["link"]!["name"]!.GetValue<string>());
        Assert.Equal(loadsAfterTheOtherUniverse, Volatile.Read(ref _projectionLoads));
    }

    [Fact]
    public async Task ASingleSeries_OfABroaderUniverse_OpensAUniversePage_WithoutAStoredUniverseShelf()
    {
        SeedShelflessSeries("Q8800", "Lone Universe", "Q8801", "Lone Series");
        await using var app = await StartAsync(mapGraphActions: true);

        var link = (await GetJsonAsync(app, "/test/universe-link/Q8800"))["link"]!;
        Assert.Equal("Lone Universe", link["name"]!.GetValue<string>());

        var detail = await GetJsonAsync(app, "/api/v1/universe/Q8800");
        Assert.Equal("Lone Universe", detail["name"]!.GetValue<string>());
        Assert.Equal(1, detail["series_count"]!.GetValue<int>());
        Assert.Equal("Lone Series Film", detail["shelves"]![0]!["shelf"]!["items"]![0]!["title"]!.GetValue<string>());

        // Nothing is written: Collections does not gain a Universe for it.
        using var connection = _database.CreateConnection();
        Assert.Equal(0, connection.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM collections WHERE collection_type = 'Universe' AND wikidata_qid = 'Q8800';"));
    }

    [Fact]
    public async Task ASeries_ThatIsItsOwnUniverse_GetsNoUniversePage()
    {
        // The Series' own QID is the Universe's QID: nothing wider named it, so it is just a Series.
        SeedShelflessSeries("Q8810", "Own Series", "Q8810", "Own Series");
        await using var app = await StartAsync(mapGraphActions: true);

        Assert.Null((await GetJsonAsync(app, "/test/universe-link/Q8810"))["link"]);
    }

    [Theory]
    [InlineData("Character", true, null)]
    [InlineData("Character", false, "Q8819")]
    [InlineData("Q8813", false, null)]
    public async Task SelfRootedSeries_IgnoresSupplementalSpoilerAndUnresolvedLinks(string label, bool supplemental, string? spoiler)
    {
        SeedShelflessSeries("Q8811", "Own Series", "Q8811", "Own Series");
        using var conn = _database.CreateConnection();
        var work = WorkIdByTitle("Own Series Film");
        conn.Execute("UPDATE works SET wikidata_qid='Q8812' WHERE id=@work", new { work });
        var id = AddEntity("Q8811", "Q8813", label, "Character");
        LinkEntityTyped(id, "Q8812", "appears_in");
        conn.Execute("UPDATE fictional_entity_work_links SET is_supplemental=@supplemental, spoiler_for_work_qid=@spoiler WHERE entity_id=@id",
            new { supplemental, spoiler, id });
        await using var app = await StartAsync(mapGraphActions: true);
        Assert.Null((await GetJsonAsync(app, "/test/universe-link/Q8811"))["link"]);
    }

    [Fact]
    public async Task SelfRootedSeries_WithAnOwnedCharacter_CanOpenWithoutCreatingACollection()
    {
        SeedShelflessSeries("Q8811", "Own Series", "Q8811", "Own Series");
        using var conn = _database.CreateConnection();
        var work = WorkIdByTitle("Own Series Film");
        conn.Execute("UPDATE works SET wikidata_qid='Q8812' WHERE id=@work", new { work });
        var id = AddEntity("Q8811", "Q8813", "Character", "Character");
        LinkEntityTyped(id, "Q8812", "appears_in");
        await using var app = await StartAsync(mapGraphActions: true);
        var overview = await GetJsonAsync(app, $"{GraphActions}/universe/Q8811/overview");
        Assert.Equal(1, overview["graph_entity_count"]!.GetValue<int>());
        Assert.Equal(0, conn.ExecuteScalar<int>("SELECT COUNT(*) FROM collections WHERE collection_type='Universe' AND wikidata_qid='Q8811'"));
    }

    [Fact]
    public async Task MembershipSummary_CountsOnlyWhatTheProfileCanSee()
    {
        await using var app = await StartAsync(mapGraphActions: true);

        var everything = (await GetJsonAsync(app, $"/test/universe-link/{UniverseQid}"))["summary"]!;
        Assert.Equal(3, everything["series"]!.GetValue<int>());
        Assert.Equal(2, everything["formats"]!.GetValue<int>());
        Assert.Equal("Test Universe", everything["name"]!.GetValue<string>());

        // The R-rated items go away, but every Series and both formats keep at least one visible item.
        SetContentLimit("PG");
        var limited = (await GetJsonAsync(app, $"/test/universe-link/{UniverseQid}"))["summary"]!;
        Assert.Equal(3, limited["series"]!.GetValue<int>());
        Assert.Equal(2, limited["formats"]!.GetValue<int>());
        Assert.Null((await GetJsonAsync(app, "/test/universe-link/Q5000"))["summary"]);
    }

    // A test-only route that runs the Universe read behind the item page's "Part of" line inside a real request, because the
    // display projection it reads is scoped to the request's profile.
    private static void MapUniverseMembershipProbe(WebApplication app) =>
        app.MapGet("/test/universe-link/{qid}", async (
            string qid,
            bool? onlyLink,
            HttpContext http,
            IProfileRepository profiles,
            UniverseClientReadService universes,
            CancellationToken ct) =>
        {
            var profile = await ActiveProfileResolver.ResolveActiveProfileAsync(http, profiles, ct);
            var link = await universes.GetUniverseLinkAsync(qid, profile, ct);
            var summary = onlyLink == true ? null : await universes.GetMembershipSummaryAsync(qid, profile, ct);
            return Results.Ok(new
            {
                link = link is null ? null : new { qid = link.Qid, name = link.Name },
                summary = summary is { } s ? new { series = s.SeriesCount, formats = s.FormatCount, name = s.Name } : null,
            });
        });


    // Seeds ------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Series Beta (books) gets a manifest: Beta One owned at 1, a main-sequence entry missing at 2, Beta Two owned at 3,
    /// and a supplementary entry that is missing too (never part of the numbered run). Returns the two owned works.
    /// </summary>
    private (Guid BetaOne, Guid BetaTwo) SeedBetaManifest()
    {
        var betaOne = WorkIdByTitle("Beta One");
        var betaTwo = WorkIdByTitle("Beta Two");
        using var connection = _database.CreateConnection();
        connection.Execute(
            """
            INSERT INTO series_manifest_hydrations (series_qid, collection_id, series_label, last_hydrated_at)
            VALUES (@seriesQid, @beta, 'Beta Series', '2026-01-01 00:00:00');
            INSERT INTO series_manifest_items (id, collection_id, series_qid, item_qid, item_label, raw_ordinal, parsed_ordinal, sort_order,
                                               membership_scope, order_source, ownership_state, linked_work_id, last_hydrated_at)
            VALUES (@i1, @beta, @seriesQid, 'Q9001', 'Beta One', '1', 1, 1, 'MainSequence', 'test', 'Owned', @betaOne, '2026-01-01 00:00:00'),
                   (@i2, @beta, @seriesQid, 'Q9002', 'Beta Missing', '2', 2, 2, 'MainSequence', 'test', 'Missing', NULL, '2026-01-01 00:00:00'),
                   (@i3, @beta, @seriesQid, 'Q9003', 'Beta Two', '3', 3, 3, 'MainSequence', 'test', 'Owned', @betaTwo, '2026-01-01 00:00:00'),
                   (@i4, @beta, @seriesQid, 'Q9004', 'Beta Side Story', NULL, NULL, 4, 'Supplementary', 'test', 'Missing', NULL, '2026-01-01 00:00:00');
            """,
            new
            {
                seriesQid = BetaSeriesQid,
                beta = _beta,
                betaOne,
                betaTwo,
                i1 = Guid.NewGuid(),
                i2 = Guid.NewGuid(),
                i3 = Guid.NewGuid(),
                i4 = Guid.NewGuid(),
            });
        return (betaOne, betaTwo);
    }

    private Guid WorkIdByTitle(string title)
    {
        using var connection = _database.CreateConnection();
        return connection.QuerySingle<Guid>(
            "SELECT entity_id FROM canonical_values WHERE key = 'title' AND value = @title AND entity_id IN (SELECT id FROM works);",
            new { title });
    }

    private void MarkEnriched(string title)
    {
        var work = WorkIdByTitle(title);
        using var connection = _database.CreateConnection();
        connection.Execute(
            "INSERT INTO canonical_values (entity_id, key, value, last_scored_at) VALUES (@work, 'stage3_enriched_at', '2026-01-01T00:00:00.0000000+00:00', CURRENT_TIMESTAMP);",
            new { work });
    }

    private void MarkEveryWorkEnriched()
    {
        using var connection = _database.CreateConnection();
        connection.Execute(
            """
            INSERT OR REPLACE INTO canonical_values (entity_id, key, value, last_scored_at)
            SELECT id, 'stage3_enriched_at', '2026-01-01T00:00:00.0000000+00:00', CURRENT_TIMESTAMP FROM works;
            """);
    }

    /// <summary>A new root Universe whose Series each hold the listed works: one Series per work, or all in one.</summary>
    private string SeedUniverse(
        string qid,
        string name,
        (string MediaType, string Title)[] works,
        bool oneSeries = false,
        (string MediaType, string Title)[]? standalone = null)
    {
        var universe = Guid.NewGuid();
        using (var connection = _database.CreateConnection())
        {
            connection.Execute(
                """
                INSERT INTO collections (id, display_name, collection_type, scope, resolution, is_enabled, wikidata_qid, parent_collection_id)
                VALUES (@universe, @name, 'Universe', 'library', 'materialized', 1, @qid, NULL);
                """,
                new { universe, name, qid });
        }

        foreach (var (mediaType, title) in standalone ?? [])
        {
            AddWork(mediaType, title, "G", universe, mediaType == "Books" ? ".epub" : ".mkv");
        }

        Guid? shared = null;
        foreach (var (mediaType, title) in works)
        {
            var series = shared ?? Guid.NewGuid();
            if (shared is null)
            {
                using var connection = _database.CreateConnection();
                connection.Execute(
                    """
                    INSERT INTO collections (id, display_name, collection_type, scope, resolution, is_enabled, parent_collection_id)
                    VALUES (@series, @title, 'Series', 'library', 'query', 1, @universe);
                    """,
                    new { series, title = $"{title} Series", universe });
                if (oneSeries)
                {
                    shared = series;
                }
            }

            AddWork(mediaType, title, "G", series, mediaType == "Books" ? ".epub" : ".mkv");
        }

        return qid;
    }

    /// <summary>A Series shelf that names a Universe (by <c>universe_qid</c>) while no Universe shelf exists for it.</summary>
    private void SeedShelflessSeries(string universeQid, string universeName, string seriesQid, string title)
    {
        var series = Guid.NewGuid();
        using (var connection = _database.CreateConnection())
        {
            connection.Execute(
                """
                INSERT OR IGNORE INTO narrative_roots (qid, label, level, parent_qid, created_at)
                VALUES (@universeQid, @universeName, 'Universe', NULL, '2026-01-01T00:00:00Z');
                INSERT INTO collections (id, display_name, collection_type, scope, resolution, is_enabled, wikidata_qid, universe_qid, parent_collection_id)
                VALUES (@series, @title, 'Series', 'library', 'query', 1, @seriesQid, @universeQid, NULL);
                """,
                new { series, title, seriesQid, universeQid, universeName });
        }

        AddWork("Movies", $"{title} Film", "G", series, ".mkv");
    }

    /// <summary>Counts how often the authorised projection is read, to prove a repeated question is answered from memory.</summary>
    private sealed class CountingProjection(IDisplayProjectionReadService inner, Action loaded) : IDisplayProjectionReadService
    {
        public Task<IReadOnlyList<DisplayWorkRow>> LoadWorksAsync(CancellationToken ct)
        {
            loaded();
            return inner.LoadWorksAsync(ct);
        }

        public Task<IReadOnlyList<DisplayWorkRow>> LoadDetailWorksAsync(Guid id, CancellationToken ct) => inner.LoadDetailWorksAsync(id, ct);

        public Task<IReadOnlyList<DisplayWorkRow>> LoadHomeWorksAsync(CancellationToken ct) => inner.LoadHomeWorksAsync(ct);

        public Task<IReadOnlyList<DisplayJourneyRow>> LoadJourneyAsync(Guid? profileId, string? lane, CancellationToken ct) =>
            inner.LoadJourneyAsync(profileId, lane, ct);

        public Task<IReadOnlyList<DisplayJourneyRow>> LoadStatesAsync(Guid? profileId, string? lane, CancellationToken ct) =>
            inner.LoadStatesAsync(profileId, lane, ct);

        public Task<IReadOnlySet<Guid>> LoadFavoriteWorkIdsAsync(Guid? profileId, CancellationToken ct) =>
            inner.LoadFavoriteWorkIdsAsync(profileId, ct);

        public Task<IReadOnlyList<DisplayHomeCollectionRow>> LoadHomeCollectionsAsync(Guid? profileId, CancellationToken ct) =>
            inner.LoadHomeCollectionsAsync(profileId, ct);

        public Task<DisplayLibraryScope> LoadLibraryScopeAsync(CancellationToken ct) => inner.LoadLibraryScopeAsync(ct);

        public Task<DisplayLibraryAccess> LoadLibraryAccessAsync(CancellationToken ct) => inner.LoadLibraryAccessAsync(ct);

        public Task<IReadOnlyList<DisplayWorkRow>> LoadWorkLibraryRowsAsync(CancellationToken ct) => inner.LoadWorkLibraryRowsAsync(ct);
    }

    private static JsonNode BetaMissing(JsonObject overview)
    {
        var missing = overview["missing"]!.AsArray();
        return Assert.Single(missing)!;
    }

    /// <summary>The library preferences file, as the Engine reads it; everything else about configuration is empty.</summary>
    private sealed class LibraryPreferencesLoader(Func<LibraryPreferencesSettings?> preferences) : IConfigurationLoader
    {
        public string ConfigDirectoryPath => string.Empty;
        public CoreConfiguration LoadCore() => new();
        public void SaveCore(CoreConfiguration config) { }
        public ScoringSettings LoadScoring() => new();
        public void SaveScoring(ScoringSettings settings) { }
        public MaintenanceSettings LoadMaintenance() => new();
        public void SaveMaintenance(MaintenanceSettings settings) { }
        public HydrationSettings LoadHydration() => new();
        public void SaveHydration(HydrationSettings settings) { }
        public PipelineConfiguration LoadPipelines() => new();
        public void SavePipelines(PipelineConfiguration config) { }
        public DisambiguationSettings LoadDisambiguation() => new();
        public void SaveDisambiguation(DisambiguationSettings settings) { }
        public MediaTypeConfiguration LoadMediaTypes() => new();
        public void SaveMediaTypes(MediaTypeConfiguration config) { }
        public LibrariesConfiguration LoadLibraries() => new();
        public TranscodingSettings LoadTranscoding() => new();
        public void SaveTranscoding(TranscodingSettings settings) { }
        public FieldPriorityConfiguration LoadFieldPriorities() => new();
        public void SaveFieldPriorities(FieldPriorityConfiguration config) { }
        public ProviderConfiguration? LoadProvider(string name) => null;
        public void DeleteProvider(string name) { }
        public void SaveProvider(ProviderConfiguration config) { }
        public IReadOnlyList<ProviderConfiguration> LoadAllProviders() => [];

        public T? LoadConfig<T>(string subdirectory, string name) where T : class =>
            typeof(T) == typeof(LibraryPreferencesSettings) && subdirectory == "ui" && name == "library-preferences"
                ? preferences() as T
                : null;

        public void SaveConfig<T>(string subdirectory, string name, T config) where T : class { }
        public T? LoadAi<T>() where T : class => default;
        public void SaveAi<T>(T settings) where T : class { }
        public PaletteConfiguration LoadPalette() => new();
        public void SavePalette(PaletteConfiguration palette) { }
    }
}
