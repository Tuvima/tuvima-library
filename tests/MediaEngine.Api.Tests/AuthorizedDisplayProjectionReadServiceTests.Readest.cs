#if DEBUG
using System.Net;
using System.Text;
using System.Text.Json;
using Dapper;
using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Application.Reading;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Entities;
using MediaEngine.Ingestion;
using MediaEngine.Storage;

namespace MediaEngine.Api.Tests;

public sealed partial class AuthorizedDisplayProjectionReadServiceTests
{
    [Fact]
    public async Task ReadestNotes_RequiresGrantAndSelectedDeliveryAndKeepsEditsPrivate()
    {
        var devices = new ClientAuthorizationService(
            new ClientAuthorizationRepository(_database), _accounts, _applications, new PermissionRegistry(), TimeProvider.System);
        var account = Guid.NewGuid();
        await CreateHumanAsync(account, EveryFeature, new HashSet<Guid>());
        var profile = ProfileOf(account);
        var paired = Assert.IsType<ReaderPairingResponse>(await devices.PairReaderAsync("Notes", account, profile, default, readestNotes: true));
        var other = Assert.IsType<ReaderPairingResponse>(await devices.PairReaderAsync("Reader", account, profile, default, koReaderProgress: true));
        await using var host = await StartOpdsAsync(null, devices);
        using var client = host.Client;
        using var epub = HighlightEdition("Morning sun.", "Evening sky.");
        var bytes = epub.ToArray();
        var asset = await AddPublicationAsync(host, Guid.NewGuid(), "Test", ".epub", bytes);
        var path = Path.Combine(host.Files.FullName, asset.ToString("N") + ".epub");
        var hash = (await new AssetHasher().ComputeAsync(path)).Hex;
        using var connection = _database.CreateConnection();
        connection.Execute("UPDATE media_assets SET content_hash=@hash WHERE id=@asset", new { hash, asset });
        var shelves = new ReaderShelfRepository(_database);
        var owner = new ReaderShelfOwner(paired.DeviceId, account, profile);
        var document = await KoReaderHttpHandler.DocumentAsync(new MemoryStream(bytes), default);
        const string root = "/read/kosync/plugin/";
        client.DefaultRequestHeaders.Authorization = null;
        client.DefaultRequestHeaders.Add("x-auth-user", "tuvima");
        client.DefaultRequestHeaders.Add("x-auth-key", ClientAuthorizationService.ReaderSyncKey(other.Password));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(root + "version")).StatusCode);
        client.DefaultRequestHeaders.Remove("x-auth-key");
        client.DefaultRequestHeaders.Add("x-auth-key", ClientAuthorizationService.ReaderSyncKey(paired.Password));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(root + "version")).StatusCode);
        Task<HttpResponseMessage> Post(string route, object book) => client.PostAsync(root + route,
            new StringContent(JsonSerializer.Serialize(new { books = new[] { book } }), Encoding.UTF8, "application/json"));
        var match = new { hash = document };
        Assert.True(await shelves.SetAsync(owner, new(asset, null, true), hash, DateTimeOffset.UtcNow, default));
        Assert.Equal(HttpStatusCode.NotFound, (await Post("match-check", match)).StatusCode);
        client.DefaultRequestHeaders.Authorization = Basic("tuvima", paired.Password);
        Assert.Equal(bytes, await client.GetByteArrayAsync($"/read/{asset:D}/file.epub"));
        client.DefaultRequestHeaders.Authorization = null;
        var deliveries = new ReaderDeliveryRepository(_database);
        for (var i = 0; i < 100 && deliveries.Find(paired.DeviceId, profile, document) is null; i++)
        {
            await Task.Delay(20);
        }
        Assert.Equal(HttpStatusCode.OK, (await Post("match-check", match)).StatusCode);
        await new ReaderHighlightRepository(_database).InsertAsync(new ReaderHighlight
        {
            Id = Guid.NewGuid(),
            UserId = profile.ToString("D"),
            AssetId = asset,
            CfiRange = "epubcfi(/6/4!/4/2,/1:0,/1:7)",
            SelectedText = "Evening",
            NoteText = "From Library",
            EndOffset = 7,
            CreatedAt = DateTime.UtcNow,
        });

        const string pos = "/body/DocFragment[1]/body/p/text().";
        const string datetime = "2026-12-30 10:00:00";
        var key = ClientAuthorizationService.ReaderSyncKey(datetime + "|" + pos + "0");
        Task<HttpResponseMessage> Sync(string? note) => Post("annotations/exchange", new
        {
            hash = document,
            keys = new[] { new { k = key, dt = datetime } },
            changes = note == null ? [] : new[] { new { datetime, posFormat = "xpointer", pos0 = pos + "0", pos1 = pos + "7", text = "Morning", note, color = "green" } },
        });
        async Task<JsonElement> Apply(string? note)
        {
            using var response = await Sync(note);
            response.EnsureSuccessStatusCode();
            using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return payload.RootElement.GetProperty("results")[0].GetProperty("toApply").Clone();
        }
        async Task Ack(JsonElement row)
        {
            var applied = new[] { new { serverId = row.GetProperty("serverId").GetInt64(), version = row.GetProperty("version").GetInt64(), status = "applied" } };
            Assert.Equal(HttpStatusCode.OK, (await Post("annotations/exchange-ack", new { hash = document, applied })).StatusCode);
        }
        var add = Assert.Single((await Apply("From reader")).GetProperty("add").EnumerateArray());
        Assert.Equal("From Library", add.GetProperty("note").GetString());
        Assert.Equal("Evening", add.GetProperty("text").GetString());
        await Ack(add);
        var native = new ReaderHighlightRepository(_database);
        var sent = Assert.Single(await native.ListByAssetAsync(profile.ToString("D"), asset));
        var originalKey = add.GetProperty("key").GetString();
        using var edited = await Post("annotations/exchange", new
        {
            hash = document,
            keys = new[] { new { k = originalKey } },
            changes = new[]
            {
                new
                {
                    datetime = add.GetProperty("datetime").GetString(),
                    posFormat = "xpointer",
                    pos0 = add.GetProperty("pos0").GetString(),
                    pos1 = add.GetProperty("pos1").GetString(),
                    text = "Evening",
                    note = "New note",
                    color = "blue",
                },
            },
        });
        edited.EnsureSuccessStatusCode();
        Assert.Equal("New note", (await native.FindByIdAsync(sent.Id))?.NoteText);
        await native.UpdateAsync(sent.Id, null, "Reader updated");
        Assert.Equal("Reader updated", Assert.Single(new NotebookRepository(_database).List(profile, default),
            i => i.Origin == "highlight").Details.Note);
        Assert.Empty((await Apply("Reader edit")).GetProperty("add").EnumerateArray());
        var repo = new NotebookRepository(_database);
        var entry = Assert.Single(repo.List(profile, default), i => i.Origin == "annotation");
        Assert.Equal("Reader edit", entry.Details.Note);
        Assert.Equal("epubcfi(/6/2!/4/2,/1:0,/1:7)", entry.Placement?.Position.Cfi);
        var notebook = new NotebookService(repo);
        Assert.Equal(NotebookWriteStatus.Saved, await notebook.EditAsync(profile, asset, entry.Id,
            new(entry.Origin, entry.Revision, entry.Details with { Note = "Library edit" }), default));
        Assert.Equal(HttpStatusCode.Conflict, (await Sync("Offline edit")).StatusCode);
        var edit = Assert.Single((await Apply(null)).GetProperty("edit").EnumerateArray());
        Assert.Equal("Library edit", edit.GetProperty("note").GetString());
        await Ack(edit);
        Assert.Empty((await Apply(null)).GetProperty("edit").EnumerateArray());
        Assert.True(await shelves.SetAsync(owner, new(asset, null, false), hash, DateTimeOffset.UtcNow, default));
        Assert.Equal(HttpStatusCode.NotFound, (await Sync(null)).StatusCode);
    }
}
#endif
