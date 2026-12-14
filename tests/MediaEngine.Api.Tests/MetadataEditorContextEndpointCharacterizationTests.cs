using System.Text.Json;
using Dapper;
using MediaEngine.Domain;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Services;
using MediaEngine.Storage;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Pins what <c>GET /metadata/{entityId}/editor-context</c> answers today (health pass WP19, decision D2: a move changes nothing): the
/// scopes of an item, what each may do, and the fields, locks, credits and display overrides each scope shows. Each test runs the real
/// route handler over a real temp data store, so it holds wherever the logic lives.
/// </summary>
public sealed class MetadataEditorContextEndpointCharacterizationTests : IDisposable
{
    private const string Route = $"{MetadataEndpointHost.MetadataPrefix}/{{entityId:guid}}/editor-context";
    private readonly MetadataEndpointHost _host = new();

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task EditorContext_OfABook_NamesTheOneScope_ItsTabs_AndWhatEachTabMayDo()
    {
        var (workId, assetId) = _host.AddBook("Dune");
        _host.World.Canonical(workId, "year", "1965");
        _host.World.Canonical(assetId, "title", "Dune");
        _host.World.Canonical(assetId, "year", "1965");

        var response = await _host.GetAsync(Route, new { entityId = workId });

        Assert.Equal(200, response.Status);
        using var body = response.Json();
        var root = body.RootElement;
        Assert.Equal(workId, root.GetProperty("launch_entity_id").GetGuid());
        Assert.Equal("Work", root.GetProperty("launch_entity_kind").GetString());
        Assert.Equal("Books", root.GetProperty("media_type").GetString());
        Assert.Equal("singular", root.GetProperty("editor_mode").GetString());
        Assert.Equal(["details", "artwork", "links", "file", "history"], Strings(root.GetProperty("available_tabs")));
        Assert.True(root.GetProperty("supports_file_tab").GetBoolean());
        Assert.Equal("Not synced", root.GetProperty("file_metadata_sync_status").GetString());
        Assert.Equal("book", root.GetProperty("initial_scope").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("content_tab_label").ValueKind);
        Assert.Empty(root.GetProperty("field_lock_map").EnumerateObject());
        Assert.Equal(DetailDisplayOverrideCatalog.AllowedKeys.ToList(), Strings(root.GetProperty("display_override_keys")));
        var target = root.GetProperty("current_target_summary");
        Assert.Equal("Book", target.GetProperty("label").GetString());
        Assert.Equal("Dune", target.GetProperty("title").GetString());
        Assert.Equal("Dune", target.GetProperty("subtitle").GetString());
        Assert.True(root.TryGetProperty("identity_status", out _));
        Assert.True(root.TryGetProperty("header", out _));

        var scope = Assert.Single(root.GetProperty("scopes").EnumerateArray());
        Assert.Equal("book", scope.GetProperty("scope_id").GetString());
        Assert.Equal("Book", scope.GetProperty("label").GetString());
        Assert.Equal(0, scope.GetProperty("order").GetInt32());
        Assert.Equal(workId, scope.GetProperty("field_entity_id").GetGuid());
        Assert.Equal("Work", scope.GetProperty("field_entity_kind").GetString());
        Assert.Equal(workId, scope.GetProperty("artwork_owner_entity_id").GetGuid());
        Assert.Equal("Dune", scope.GetProperty("display_title").GetString());
        Assert.Equal("Dune", scope.GetProperty("display_subtitle").GetString());
        Assert.Equal("book_identity", scope.GetProperty("canonical_target_group").GetString());
        Assert.Equal("Book metadata and owned artwork live here.", scope.GetProperty("scope_summary").GetString());
        Assert.Equal(JsonValueKind.Null, scope.GetProperty("read_only_hint").ValueKind);
        Assert.True(scope.GetProperty("can_edit_fields").GetBoolean());
        Assert.True(scope.GetProperty("can_edit_artwork").GetBoolean());
        Assert.Equal(["CoverArt", "Background", "Logo"], Strings(scope.GetProperty("artwork_slots")));
        Assert.Equal("single", scope.GetProperty("artwork_presentation").GetString());
        Assert.Equal(["details", "artwork", "links", "file", "history"], Strings(scope.GetProperty("available_tabs")));
        Assert.Equal("owned", scope.GetProperty("retail_identity_mode").GetString());
        Assert.Equal("owned", scope.GetProperty("canonical_identity_mode").GetString());
        Assert.False(scope.GetProperty("identity_match_optional").GetBoolean());
        Assert.Equal("owned", scope.GetProperty("artwork_mode").GetString());
        Assert.Equal("item", scope.GetProperty("files_mode").GetString());
        Assert.Equal("book", scope.GetProperty("history_owner_scope_id").GetString());
        var snapshot = scope.GetProperty("field_snapshot");
        Assert.Equal(DetailDisplayOverrideCatalog.AllowedKeys.ToList(), Strings(snapshot.GetProperty("allowed_override_keys")));
        Assert.Equal(JsonValueKind.Null, snapshot.GetProperty("parent_field_scope_id").ValueKind);
    }

    [Fact]
    public async Task EditorContext_ListsEachScopesFields_WithTheProviderAndLock_TheCreditsWithTheirLocalPeople_AndTheDisplayOverrides()
    {
        var (workId, assetId) = _host.AddBook("Dune");
        var apple = new MetadataEndpointHost.StubProvider("apple_books");
        _host.Providers.Add(apple);
        var other = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        using (var connection = _host.Database.CreateConnection())
        {
            connection.Execute("INSERT OR IGNORE INTO metadata_providers (id, name, version) VALUES (@id, 'apple_books', '1');", new { id = apple.ProviderId });
            connection.Execute("INSERT OR IGNORE INTO metadata_providers (id, name, version) VALUES (@id, 'other', '1');", new { id = other });
            connection.Execute(
                "UPDATE works SET display_overrides_json = @json WHERE id = @workId;",
                new { workId, json = "{\"title\":\"Dune!\",\"not_allowed\":\"x\"}" });
        }

        await new CanonicalValueRepository(_host.Database).UpsertBatchAsync(
        [
            new CanonicalValue { EntityId = workId, Key = "title", Value = "Dune", LastScoredAt = now, WinningProviderId = apple.ProviderId },
            new CanonicalValue { EntityId = workId, Key = "blank", Value = " ", LastScoredAt = now },
            new CanonicalValue { EntityId = assetId, Key = "isbn", Value = "9780441172719", LastScoredAt = now, WinningProviderId = other },
            new CanonicalValue { EntityId = workId, Key = "rating", Value = "5", LastScoredAt = now, WinningProviderId = other },
        ]);
        await new MetadataClaimRepository(_host.Database).InsertBatchAsync(
        [
            new MetadataClaim { Id = Guid.NewGuid(), EntityId = workId, ProviderId = apple.ProviderId, ClaimKey = "title", ClaimValue = "dune", ClaimedAt = now, IsUserLocked = true },
            new MetadataClaim { Id = Guid.NewGuid(), EntityId = workId, ProviderId = apple.ProviderId, ClaimKey = "rating", ClaimValue = "5", ClaimedAt = now, IsUserLocked = true },
            new MetadataClaim { Id = Guid.NewGuid(), EntityId = workId, ProviderId = other, ClaimKey = "rating", ClaimValue = "5", ClaimedAt = now, IsUserLocked = false },
        ]);
        var person = await new PersonRepository(_host.Database).CreateAsync(new Person { Name = "Frank Herbert", WikidataQid = "Q7934" });
        await new CanonicalValueArrayRepository(_host.Database).SetValuesAsync(
            workId, "author", [new CanonicalArrayEntry { Ordinal = 1, Value = "Second", ValueQid = null }, new CanonicalArrayEntry { Ordinal = 0, Value = "Frank Herbert", ValueQid = "Q7934" }]);
        await new CanonicalValueArrayRepository(_host.Database).SetValuesAsync(
            workId, "genre", [new CanonicalArrayEntry { Ordinal = 0, Value = "classic" }]);

        var response = await _host.GetAsync(Route, new { entityId = workId });

        Assert.Equal(200, response.Status);
        using var body = response.Json();
        var scope = Assert.Single(body.RootElement.GetProperty("scopes").EnumerateArray());
        var snapshot = scope.GetProperty("field_snapshot");
        var fields = snapshot.GetProperty("canonical_fields").EnumerateArray().ToList();
        Assert.Equal(
            ["isbn|MediaAsset", "rating|Work", "title|Work"],
            fields.Select(field => $"{field.GetProperty("key").GetString()}|{field.GetProperty("owner_entity_kind").GetString()}"));
        var byKey = fields.ToDictionary(field => field.GetProperty("key").GetString()!);
        Assert.Equal("apple_books", byKey["title"].GetProperty("provider_name").GetString());
        // A lock counts only when the provider that wrote the claim is the one whose value is shown, and the claim says what the field says.
        Assert.True(byKey["title"].GetProperty("is_user_locked").GetBoolean());
        Assert.Equal(workId, byKey["title"].GetProperty("owner_entity_id").GetGuid());
        Assert.Equal(assetId, byKey["isbn"].GetProperty("owner_entity_id").GetGuid());
        Assert.Equal(JsonValueKind.Null, byKey["isbn"].GetProperty("provider_name").ValueKind);
        Assert.False(byKey["rating"].GetProperty("is_user_locked").GetBoolean());

        var arrays = snapshot.GetProperty("canonical_arrays").EnumerateArray().ToList();
        Assert.Equal(["author", "genre"], arrays.Select(array => array.GetProperty("key").GetString()));
        var author = arrays[0];
        Assert.Equal(workId, author.GetProperty("owner_entity_id").GetGuid());
        Assert.Equal("Work", author.GetProperty("owner_entity_kind").GetString());
        var entries = author.GetProperty("entries").EnumerateArray().ToList();
        Assert.Equal(["Frank Herbert", "Second"], entries.Select(entry => entry.GetProperty("value").GetString()));
        Assert.Equal(person.Id, entries[0].GetProperty("local_person_id").GetGuid());
        Assert.Equal("Q7934", entries[0].GetProperty("value_qid").GetString());
        Assert.Equal(JsonValueKind.Null, entries[1].GetProperty("local_person_id").ValueKind);
        Assert.All(arrays[1].GetProperty("entries").EnumerateArray(), entry => Assert.Equal(JsonValueKind.Null, entry.GetProperty("local_person_id").ValueKind));

        var overrides = snapshot.GetProperty("display_overrides").EnumerateObject().ToList();
        Assert.Equal("title", Assert.Single(overrides).Name);
        Assert.Equal("Dune!", overrides[0].Value.GetString());
        // The context itself carries the stored overrides as they are; only each scope's snapshot drops a key the editor may not set.
        Assert.Equal(["not_allowed", "title"], body.RootElement.GetProperty("display_overrides").EnumerateObject().Select(item => item.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task EditorContext_OfAnAlbumTrack_GivesTheAlbumAndTheTrackScopes_TheTrackInheritingTheAlbumsArtworkAndAnswers()
    {
        var album = _host.World.Work("Music", "parent", "Heroes");
        var track = _host.World.Work("Music", "child", "Sound and Vision", parent: album, ordinal: 1);
        _host.AddFile(track, "02.flac");

        var response = await _host.GetAsync(Route, new { entityId = track });

        Assert.Equal(200, response.Status);
        using var body = response.Json();
        var root = body.RootElement;
        Assert.Equal("singular", root.GetProperty("editor_mode").GetString());
        Assert.Equal("track", root.GetProperty("initial_scope").GetString());
        var scopes = root.GetProperty("scopes").EnumerateArray().ToDictionary(scope => scope.GetProperty("scope_id").GetString()!);
        Assert.Equal(["album", "track"], scopes.Keys.OrderBy(key => key, StringComparer.Ordinal));
        var trackScope = scopes["track"];
        Assert.Equal(track, trackScope.GetProperty("field_entity_id").GetGuid());
        Assert.Equal(JsonValueKind.Null, trackScope.GetProperty("artwork_owner_entity_id").ValueKind);
        Assert.False(trackScope.GetProperty("can_edit_artwork").GetBoolean());
        Assert.Equal("inherited", trackScope.GetProperty("artwork_mode").GetString());
        Assert.Equal("album", trackScope.GetProperty("artwork_owner_scope_id").GetString());
        Assert.Equal("shared", trackScope.GetProperty("canonical_identity_mode").GetString());
        Assert.Equal("album", trackScope.GetProperty("canonical_identity_owner_scope_id").GetString());
        Assert.True(trackScope.GetProperty("identity_match_optional").GetBoolean());
        Assert.Equal("album", trackScope.GetProperty("history_owner_scope_id").GetString());
        Assert.Equal("album", trackScope.GetProperty("field_snapshot").GetProperty("parent_field_scope_id").GetString());
        Assert.Equal(["details", "links", "file"], Strings(trackScope.GetProperty("available_tabs")));
        var albumScope = scopes["album"];
        Assert.Equal(album, albumScope.GetProperty("field_entity_id").GetGuid());
        Assert.Equal("single", albumScope.GetProperty("artwork_presentation").GetString());
        Assert.Equal(["details", "artwork", "links", "file", "history"], Strings(albumScope.GetProperty("available_tabs")));
    }

    private static List<string> Strings(JsonElement array) => array.EnumerateArray().Select(item => item.GetString()!).ToList();
}
