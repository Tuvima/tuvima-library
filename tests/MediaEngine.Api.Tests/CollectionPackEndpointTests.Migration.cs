using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dapper;
using MediaEngine.Application.Import;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Import;

namespace MediaEngine.Api.Tests;

// Use the same isolated catalogue, authorized display projection and HTTP host as the collection pack tests.
public sealed partial class CollectionPackEndpointTests
{
    [Theory]
    [InlineData("plex", "4")]
    [InlineData("local.plex", "0")]
    [InlineData("local.jellyfin", "0")]
    [InlineData("jellyfin", "8")]
    public async Task MigrationPreview_ReplaysTheSameFile_AndNeverApplies(string source, string ambiguous)
    {
        var library = NewLibrary();
        await using var app = await library.StartAsync();
        using var db = library.Database.CreateConnection();
        db.Execute("""
            INSERT INTO canonical_values (entity_id, key, value, last_scored_at)
                SELECT entity_id, 'imdb_id', 'tt9900001', CURRENT_TIMESTAMP FROM canonical_values WHERE key='title' AND value='A1';
            INSERT INTO bridge_ids (id, entity_id, id_type, id_value)
                SELECT @id, entity_id, 'tmdb_id', '9900002' FROM canonical_values WHERE key='title' AND value='B1';
            """, new { id = Guid.NewGuid() });
        var before = db.ExecuteScalar<int>("PRAGMA data_version");
        var file = EngineStartupSources.Read($"tests/MediaEngine.Api.Tests/Fixtures/Migration/{source}.json");
        var request = new ImportRecogniseRequest
        {
            FileName = source + ".json",
            ContentBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(file)),
            ProfileId = Guid.NewGuid(), // Cannot substitute an identity for the authorized request.
        };
        var preview = await RecogniseAsync(app, request);
        var replay = await RecogniseAsync(app, request);
        Assert.Equal(JsonSerializer.Serialize(preview), JsonSerializer.Serialize(replay));
        Assert.True(preview.Recognised);
        Assert.False(preview.CanApply);
        Assert.Equal(ImportKinds.MigrationPreview, preview.Kind);
        var native = source.StartsWith("local.", StringComparison.Ordinal);
        var other = native ? "0" : "1";
        Assert.Equal(new[] { "2", ambiguous, other, other, "0" }, preview.Facts.Take(5).Select(f => f.Value));
        if (native)
        {
            Assert.Equal("1", Fact(preview, "Marked watched"));
            Assert.Equal("1", Fact(preview, "Resume positions"));
            Assert.Equal("Unassigned", Fact(preview, "Source profiles"));
            Assert.Contains(preview.Notes, n => n.Contains("00:01:30.125"));
            Assert.DoesNotContain(preview.Notes, n => n.Contains("slots free"));
        }

        Assert.Contains("rows", preview.Facts.Last().Value);
        Assert.DoesNotContain("source title", JsonSerializer.Serialize(preview));
        Assert.DoesNotContain("sample-", JsonSerializer.Serialize(preview));
        Assert.DoesNotContain("990000", JsonSerializer.Serialize(preview));
        Assert.DoesNotContain("mkv", JsonSerializer.Serialize(preview));

        using var response = await app.Client.PostAsJsonAsync("/import/apply", new ImportApplyRequest
        {
            Kind = preview.Kind,
            FileName = request.FileName,
            ContentBase64 = request.ContentBase64,
        });
        response.EnsureSuccessStatusCode();
        Assert.False((await response.Content.ReadFromJsonAsync<ImportApplyResultDto>())!.Applied);
        Assert.Equal(before, db.ExecuteScalar<int>("PRAGMA data_version"));
    }

    private static string Fact(ImportPreviewDto preview, string label) => preview.Facts.Single(f => f.Label == label).Value;

    [Theory]
    [InlineData(5, true, true)]
    [InlineData(6, true, false)]
    [InlineData(8, true, false)]
    [InlineData(8, false, false)]
    public async Task MigrationPreview_CloudWatchStateDoesNotGrantProfilesOrInventProgress(int size, bool administrator, bool fits)
    {
        var library = NewLibrary();
        using var db = library.Database.CreateConnection();
        var household = Guid.NewGuid();
        db.Execute("""
            INSERT INTO households (id, name, created_at) VALUES (@household, 'Test', CURRENT_TIMESTAMP);
            UPDATE profiles SET household_id = @household WHERE id = @profile;
            INSERT INTO accounts (id, profile_id, sign_in_name, normalized_sign_in_name, created_at, updated_at)
                VALUES (@account, @profile, 'sample', 'sample', CURRENT_TIMESTAMP, CURRENT_TIMESTAMP);
            INSERT INTO canonical_values (entity_id, key, value, last_scored_at)
                SELECT entity_id, 'imdb_id', 'tt9900001', CURRENT_TIMESTAMP FROM canonical_values WHERE key='title' AND value='A1';
            """, new { household, profile = library.Profile, account = library.Account });
        for (var i = 1; i < size; i++)
        {
            db.Execute("""
                INSERT INTO profiles (id, display_name, household_id, created_at)
                    VALUES (@id, @name, @household, CURRENT_TIMESTAMP);
                """, new { id = Guid.NewGuid(), name = $"Person {i}", household });
        }

        await using var app = await library.StartAsync(administrator);
        var before = db.ExecuteScalar<int>("PRAGMA data_version");
        var preview = await RecogniseAsync(app, new ImportRecogniseRequest
        {
            Text = EngineStartupSources.Read("tests/MediaEngine.Api.Tests/Fixtures/Migration/cloud.json"),
            ProfileId = Guid.NewGuid(),
        });
        Assert.True(preview.Recognised);
        Assert.False(preview.CanApply);
        Assert.Equal("1 selected of 3", Fact(preview, "Source profiles"));
        Assert.Equal("1", Fact(preview, "Marked watched"));
        Assert.Equal("0", Fact(preview, "Resume positions"));
        Assert.Contains(preview.Notes, n => n.Contains("Plex cloud"));
        Assert.Equal(administrator, preview.Notes.Any(n => n.Contains($"{8 - size} of 8 profile slots free")));
        Assert.Equal(administrator && !fits, preview.Notes.Any(n => n.Contains("would not all fit")));
        Assert.DoesNotContain("Sam", JsonSerializer.Serialize(preview));
        Assert.DoesNotContain("example.invalid", JsonSerializer.Serialize(preview));
        Assert.Equal(before, db.ExecuteScalar<int>("PRAGMA data_version"));
    }

    [Fact]
    public async Task MigrationPreview_InvalidProgressAndSplitVersionsAreHeld()
    {
        await using var app = await NewLibrary().StartAsync();
        var preview = await RecogniseAsync(app, new ImportRecogniseRequest
        {
            Text = """
                {"format":"tuvima-migration-preview-v1","sourceUser":"a","origin":"cloud","response":{"MediaContainer":{"Metadata":[
                {"ratingKey":"1","type":"movie","title":"A1","file":"{tmdb-1}","viewOffset":1,"duration":2},
                {"ratingKey":"2","type":"movie","title":"A1","Media":[{"Part":[{"file":"{tmdb-1}"},{"file":"{tmdb-2}"}]}]},
                {"ratingKey":"3","type":"movie","title":"A1","file":"{tmdb-1}","sourceUser":"b","viewCount":1}]}}}
                """,
        });
        Assert.Equal("2", Fact(preview, "Ambiguous"));
        Assert.Equal("1", Fact(preview, "Denied"));
        Assert.Equal("0", Fact(preview, "Marked watched"));
        Assert.Equal("0", Fact(preview, "Resume positions"));

        var invalid = await RecogniseAsync(app, new ImportRecogniseRequest
        {
            Text = """
                {"format":"tuvima-migration-preview-v1","sourceUser":"a","response":{"Items":[
                {"Id":"1","Name":"A1","Type":"Movie","ProviderIds":{"Imdb":"tt9900001"},"RunTimeTicks":42,"UserData":{"PlaybackPositionTicks":42}},
                {"Id":"2","Name":"A1","Type":"Movie","ProviderIds":{"Imdb":"tt9900001"},"UserData":{"PlaybackPositionTicks":-1}},
                {"Id":"3","Name":"A1","Type":"Movie","ProviderIds":{"Imdb":"tt9900001"},"UserData":{"PlaybackPositionTicks":9223372036854775808}},
                {"Id":"4","Name":"A1","Type":"Movie","ProviderIds":{"Imdb":"tt9900001"},"UserData":{"ItemId":"5","Played":true}},
                {"Id":"5","Name":"A1","Type":"Movie","ProviderIds":{"Imdb":"tt9900001"},"PartCount":2}]}}
                """,
        });
        Assert.Equal("5", Fact(invalid, "Ambiguous"));
        Assert.Equal("0", Fact(invalid, "Resume positions"));
    }

    [Fact]
    public async Task MigrationPreview_NeverCountsAnOutOfScopeOrVaultFilm()
    {
        var library = NewLibrary();
        using var db = library.Database.CreateConnection();
        var asset = db.QuerySingle<Guid>("SELECT entity_id FROM canonical_values WHERE key='title' AND value='A1'");
        var work = db.QuerySingle<Guid>("SELECT work_id FROM editions e JOIN media_assets ma ON ma.edition_id=e.id WHERE ma.id=@asset", new { asset });
        var libraryId = db.QuerySingle<string>("SELECT library_id FROM media_assets WHERE id=@asset", new { asset });
        db.Execute("INSERT INTO bridge_ids (id,entity_id,id_type,id_value) VALUES (@id,@asset,'imdb_id','tt9900001')", new { id = Guid.NewGuid(), asset });
        var handler = new MigrationPreviewHandler(library.Database);
        var file = new ImportSource("test.json", """
            {"format":"tuvima-migration-preview-v1","sourceUser":"a","Items":[
            {"sourceUser":"a","Id":"1","Type":"Movie","Name":"A1","ProviderIds":{"Imdb":"tt9900001"}}]}
            """u8.ToArray());
        var viewer = new ViewerCatalogue([new ViewerCatalogueFile(work, asset, DateTimeOffset.UtcNow, libraryId)]);
        var visible = new ImportContext(null, viewer.WorkIds) { LoadMigrationScope = _ => Task.FromResult(new MigrationScope(viewer)) };

        var matched = await handler.PreviewAsync(file, visible, default);
        Assert.Equal("1", matched.Facts[0].Value);
        var empty = new ImportContext(null, ViewerCatalogue.Nothing.WorkIds)
        {
            LoadMigrationScope = _ => Task.FromResult(new MigrationScope(ViewerCatalogue.Nothing)),
        };
        var hidden = await handler.PreviewAsync(file, empty, default);
        Assert.Equal("1", hidden.Facts[2].Value);
        var denied = await handler.PreviewAsync(file, new ImportContext(null, null), default);
        Assert.Equal("1", denied.Facts[3].Value);

        db.Execute("""
            INSERT INTO vault_libraries (library_id, adults_confirmed_at, created_at, updated_at)
            VALUES (@libraryId, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP);
            """, new { libraryId });
        var vault = await handler.PreviewAsync(file, visible, default);
        Assert.Equal(JsonSerializer.Serialize(hidden), JsonSerializer.Serialize(vault));
    }

    [Fact]
    public async Task MigrationPreview_ConflictsAndManualCorrectionsStayUnresolved()
    {
        var library = NewLibrary();
        await using var app = await library.StartAsync();
        using var db = library.Database.CreateConnection();
        db.Execute("""
            INSERT INTO canonical_values (entity_id, key, value, last_scored_at)
                SELECT entity_id, 'imdb_id', 'tt9900001', CURRENT_TIMESTAMP FROM canonical_values WHERE key='title' AND value='A1';
            UPDATE canonical_values SET value='Manually corrected' WHERE key='title' AND value='A1';
            """);
        var preview = await RecogniseAsync(app, new ImportRecogniseRequest
        {
            Text = """
                {"format":"tuvima-migration-preview-v1","sourceUser":"a","Items":[
                {"sourceUser":"a","Id":"1","Type":"Movie","Name":"A1","ProviderIds":{"Imdb":"tt9900001"}},
                {"sourceUser":"a","Id":"2","Type":"Movie","Name":"Manually corrected","ProductionYear":1989,"ProviderIds":{"Imdb":"tt9900001"}},
                {"sourceUser":"a","Id":"3","Type":"Movie","Name":"Manually corrected","ProviderIds":{"Imdb":"tt9900001"}},
                {"sourceUser":"a","Id":"3","Type":"Movie","Name":"Another film","ProviderIds":{"Imdb":"tt9900002"}},
                {"sourceUser":"a","Id":"4","Type":"Movie","Name":"Manually corrected","Path":"A {imdb-tt9900001}/B [imdbid-tt9900002].mkv"},
                {"sourceUser":"a","Id":"5","Type":"Movie","Name":"Manually corrected","Path":"A {imdb-tt9900001}/A (1981) - Final Cut.mkv"}]}
                """,
        });
        Assert.Equal("6", preview.Facts[1].Value);
        Assert.Equal(1, db.ExecuteScalar<int>("SELECT COUNT(*) FROM canonical_values WHERE value='Manually corrected'"));
    }

    [Fact]
    public async Task MigrationPreview_NativeFilesRequireTheRightSuffixAndStayWithinTheBatchLimit()
    {
        var handler = new MigrationPreviewHandler(NewLibrary().Database);
        var bytes = Encoding.UTF8.GetBytes(EngineStartupSources.Read("tests/MediaEngine.Api.Tests/Fixtures/Migration/local.plex.json"));
        Assert.False(handler.Detect(new ImportSource("list.json", bytes)));
        var wrong = new ImportSource("test.jellyfin.json", bytes);
        Assert.True(handler.Detect(wrong));
        Assert.False((await handler.PreviewAsync(wrong, new ImportContext(null, null), default)).Recognised);

        var tooMany = new ImportSource("test.jellyfin.json", JsonSerializer.SerializeToUtf8Bytes(new { Items = Enumerable.Repeat(new { }, 501) }));
        Assert.False((await handler.PreviewAsync(tooMany, new ImportContext(null, null), default)).Recognised);
    }

    [Theory]
    [InlineData("""{"format":"tuvima-migration-preview-v1","sourceUser":"a","vault":true,"Items":[{}]}""")]
    [InlineData("""{"format":"tuvima-migration-preview-v1","sourceUser":"a","sourceUser":"b","Items":[{}]}""")]
    [InlineData("""{"format":"tuvima-migration-preview-v1","sourceUser":"a","Items":[],"MediaContainer":{}}""")]
    [InlineData("""{"format":"tuvima-migration-preview-v1","sourceUser":"a","Items":[""")]
    [InlineData("""{"format":"tuvima-migration-preview-v1","sourceUser":"a","profiles":[{"id":"a"},{"id":"a"}],"Items":[{}]}""")]
    [InlineData("""{"format":"tuvima-migration-preview-v1","sourceUser":"a","profiles":[{"id":"A","name":"a"}],"Items":[{}]}""")]
    [InlineData("""{"format":"tuvima-migration-preview-v1","profiles":[{"id":"a"}],"Items":[{}]}""")]
    [InlineData("""{"format":"tuvima-migration-preview-v1","sourceUser":"a","profiles":[{"id":"a"},{"name":"a"}],"Items":[{}]}""")]
    public async Task MigrationPreview_BrokenEnvelopeIsNotACollectionList(string text)
    {
        var handler = new MigrationPreviewHandler(NewLibrary().Database);
        var source = new ImportSource("test.json", Encoding.UTF8.GetBytes(text));
        Assert.True(handler.Detect(source));
        var preview = await handler.PreviewAsync(source, new ImportContext(null, null), default);
        Assert.False(preview.Recognised);
        Assert.False(preview.CanApply);
        Assert.Empty(preview.Facts);
    }

    private static async Task<ImportPreviewDto> RecogniseAsync(TestApplication app, ImportRecogniseRequest request)
    {
        using var response = await app.Client.PostAsJsonAsync("/import/recognise", request);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ImportPreviewDto>())!;
    }
}
