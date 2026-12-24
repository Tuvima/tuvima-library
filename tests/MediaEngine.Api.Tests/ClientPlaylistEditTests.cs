using System.Net;
using System.Net.Http.Json;
using MediaEngine.Contracts.Collections;

namespace MediaEngine.Api.Tests;

public sealed partial class CollectionClientEndpointsTests
{
    private const string EditPath = "/api/v1/playlists/edit";

    [Theory]
    [InlineData("playlists.write")]
    [InlineData("library.read")]
    public async Task PlaylistEdit_RequiresBothGrants(string denied)
    {
        await using var app = await StartAsync(denyScope: denied);
        using var response = await app.Client.PostAsJsonAsync(EditPath,
            new PlaylistEditRequest(Me, "create", Guid.NewGuid(), Name: "Private", WorkIds: [], Rules: []));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task PlaylistEdit_RefusesWrongProfileOtherOwnersSharedAndUnavailableSongs()
    {
        var other = AddPlaylist("Secret", "Playlist", [], profile: OtherProfile);
        var shared = AddPlaylist("Shared", "Playlist", [], audience: "Everyone");
        await using var app = await StartAsync();
        using var switched = await app.Client.PostAsJsonAsync(EditPath, new PlaylistEditRequest(OtherProfile, "load", other));
        Assert.Equal(HttpStatusCode.Forbidden, switched.StatusCode);
        foreach (var id in new[] { other, shared, _privateList, Guid.NewGuid() })
        {
            using var response = await app.Client.PostAsJsonAsync(EditPath, new PlaylistEditRequest(Me, "load", id));
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        var create = new PlaylistEditRequest(Me, "create", Guid.NewGuid(), Name: "Hidden", WorkIds: [Guid.NewGuid()], Rules: []);
        using var unavailable = await app.Client.PostAsJsonAsync(EditPath, create);
        Assert.Equal(HttpStatusCode.NotFound, unavailable.StatusCode);
        using var missing = await app.Client.PostAsJsonAsync(EditPath, create with { Action = "load" });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task PlaylistEdit_RetriesReorderConflictReloadDeleteAndRestore()
    {
        var a = AddWork("Music", "First", "G", _alpha, ".flac");
        var b = AddWork("Music", "Second", "G", _alpha, ".flac");
        await using var app = await StartAsync();
        async Task<PlaylistEditResponse> Send(PlaylistEditRequest request)
        {
            using var response = await app.Client.PostAsJsonAsync(EditPath, request);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<PlaylistEditResponse>())!;
        }

        var create = new PlaylistEditRequest(Me, "create", Guid.NewGuid(), Name: "Original", WorkIds: [a, b, a], Rules: []);
        var first = await Send(create);
        Assert.Equal(first.Revision, (await Send(create)).Revision);
        Assert.Equal(new[] { a, b, a }, first.Songs.Select(row => row.Id));
        var save = create with { Action = "save", Revision = first.Revision, Name = "Edited", WorkIds = [b, a] };
        var edited = await Send(save);
        Assert.NotEqual(first.Revision, edited.Revision);
        Assert.Equal(edited.Revision, (await Send(save)).Revision);
        using var stale = await app.Client.PostAsJsonAsync(EditPath, save with { Name = "Stale" });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var loaded = await Send(new PlaylistEditRequest(Me, "load", first.Id));
        Assert.Equal("Edited", loaded.Name);
        Assert.Equal(new[] { b, a }, loaded.Songs.Select(row => row.Id));
        var delete = new PlaylistEditRequest(Me, "delete", loaded.Id, loaded.Revision);
        var deleted = await Send(delete);
        Assert.True(deleted.Deleted);
        Assert.Equal(deleted.Revision, (await Send(delete)).Revision);
        using var hidden = await app.Client.PostAsJsonAsync(EditPath, delete with { Action = "load" });
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        var restored = await Send(delete with { Action = "restore", Revision = deleted.Revision });
        Assert.False(restored.Deleted);
        Assert.Equal(edited.Songs, restored.Songs);
    }

    [Fact]
    public async Task PlaylistEdit_SmartRulesRoundTripAndRejectUnsafeFields()
    {
        await using var app = await StartAsync();
        var create = new PlaylistEditRequest(Me, "create", Guid.NewGuid(), Name: "By year", WorkIds: [],
            Rules: [new PlaylistCondition("year", "gte", "1980")]);
        using var response = await app.Client.PostAsJsonAsync(EditPath, create);
        response.EnsureSuccessStatusCode();
        using var reload = await app.Client.PostAsJsonAsync(EditPath, create with { Action = "load" });
        Assert.Equal(create.Rules, (await reload.Content.ReadFromJsonAsync<PlaylistEditResponse>())!.Rules);
        using var invalid = await app.Client.PostAsJsonAsync(EditPath, create with
        {
            Id = Guid.NewGuid(),
            Rules = [new PlaylistCondition("library_id", "eq", "private")],
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }
}
