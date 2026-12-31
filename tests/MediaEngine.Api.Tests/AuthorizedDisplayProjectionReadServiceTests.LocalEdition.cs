#if DEBUG
using System.Net;
using System.Text;
using System.Text.Json;
using Dapper;
using MediaEngine.Api.DevSupport;
using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Application.Enrichment.WorldDrafts;
using MediaEngine.Application.Reading;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Details;
using MediaEngine.Contracts.Reading;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Models;
using MediaEngine.Ingestion;
using MediaEngine.Storage;

namespace MediaEngine.Api.Tests;

public sealed partial class AuthorizedDisplayProjectionReadServiceTests
{
    [Fact]
    public async Task LocalEditionsKeepNotebookLensAndPairedProgressWithoutAnEditionQid()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "tools", "published-editions.json")))
        {
            root = root.Parent;
        }
        using var labels = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(root!.FullName, "tools", "published-editions.json")));
        var books = labels.RootElement.EnumerateArray().Where(b => !b.TryGetProperty("edition", out _)).ToArray();
        Assert.NotEmpty(books);
        var account = Guid.NewGuid();
        var library = Guid.NewGuid();
        await CreateHumanAsync(account, EveryFeature, new HashSet<Guid>());
        var profile = ProfileOf(account);
        var devices = new ClientAuthorizationService(new ClientAuthorizationRepository(_database),
            _accounts, _applications, new PermissionRegistry(), TimeProvider.System);
        var paired = Assert.IsType<ReaderPairingResponse>(await devices.PairReaderAsync("Reader", account, profile, default, koReaderProgress: true));
        await using var host = await StartOpdsAsync(null, devices);
        using var client = host.Client;
        var deliveries = new ReaderDeliveryRepository(_database);
        var states = new UserStateRepository(_database);
        var notebook = new NotebookService(new NotebookRepository(_database));
        var lens = new PrivateWorldService(_database);
        const string point = "/body/DocFragment/body/p[2]/text().3";
        const string progress = "/read/kosync/syncs/progress";
        foreach (var book in books)
        {
            var title = book.GetProperty("title").GetString()!;
            var isbn = book.GetProperty("isbn").GetString()!;
            var qid = book.GetProperty("work").GetString()!;
            var bytes = EpubBuilder.Create(title, book.GetProperty("author").GetString()!, isbn, 2026, "Sample");
            var asset = await AddPublicationAsync(host, library, title, bytes: bytes, mediaType: "Books");
            var hash = (await new AssetHasher().ComputeAsync(Path.Combine(host.Files.FullName, asset.ToString("N") + ".epub"))).Hex;
            using var db = _database.CreateConnection();
            var work = db.QuerySingle<Guid>("SELECT work_id FROM editions e JOIN media_assets a ON a.edition_id=e.id WHERE a.id=@asset", new { asset });
            db.Execute("""
                UPDATE works SET wikidata_qid=@qid WHERE id=@work;
                UPDATE media_assets SET content_hash=@hash WHERE id=@asset;
                INSERT INTO canonical_values(entity_id,key,value,last_scored_at)
                    VALUES(@asset,'wikidata_qid',@qid,CURRENT_TIMESTAMP),(@asset,'isbn',@isbn,CURRENT_TIMESTAMP);
                INSERT INTO canonical_value_arrays(entity_id,key,ordinal,value,value_qid)
                    VALUES(@work,'main_subject',0,'Sample topic','Q101');
                """, new { asset, hash, qid, isbn, work });

            client.DefaultRequestHeaders.Clear();
            client.DefaultRequestHeaders.Authorization = Basic("tuvima", paired.Password);
            var feed = await BrowseAsync(client, new Uri(client.BaseAddress!, "/read/opds?q=" + Uri.EscapeDataString(title)));
            var href = LinkTo(Assert.Single(feed.Elements(Atom + "entry")), Acquisition);
            Assert.Equal($"{asset:D}/file.epub", href);
            Assert.Equal(bytes, await client.GetByteArrayAsync("/read/" + href));
            var document = await KoReaderHttpHandler.DocumentAsync(new MemoryStream(bytes), default);
            for (var i = 0; i < 100 && deliveries.Find(paired.DeviceId, profile, document) is null; i++)
            {
                await Task.Delay(20);
            }
            Assert.Equal(asset, deliveries.Find(paired.DeviceId, profile, document)!.AssetId);
            Assert.Null(await states.GetAsync(profile, asset));
            client.DefaultRequestHeaders.Authorization = null;
            client.DefaultRequestHeaders.Add("x-auth-user", "tuvima");
            client.DefaultRequestHeaders.Add("x-auth-key", ClientAuthorizationService.ReaderSyncKey(paired.Password));
            var json = JsonSerializer.Serialize(new { document, progress = point, percentage = 0.8 });
            using var pushed = await client.PutAsync(progress, new StringContent(json, Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.OK, pushed.StatusCode);
            var saved = (await states.GetAsync(profile, asset))!;

            var passage = new NotebookSave("text", new(Cfi: "epubcfi(/6/2!/4/4,/1:0,/1:2)"),
                Excerpt: "By", Source: "Reader", ExternalId: "1", Details: new(Note: "Private note"));
            var batch = new NotebookBatch(hash, [passage]);
            Assert.Equal(1, (await notebook.AddAsync(profile, asset, batch, default)).Count);
            Assert.Equal(0, (await notebook.AddAsync(profile, asset, batch, default)).Count);
            var entry = Assert.Single((await NotebookAsync(account)).Items, x => x.AssetId == asset);
            Assert.Equal(hash, entry.Placement!.ContentHash);
            Assert.Equal("Private note", entry.Details.Note);
            Assert.Equal(work, entry.WorkId);
            var request = new LensRequest(profile, Recall: true, Selection: "By", IncludePassages: true, Source: new("confirmed"));
            var view = await lens.LensAsync(asset, request, () => Task.FromResult(true),
                () => Task.FromResult(SpoilerLevel.Everything), default);
            Assert.Equal("Reader", view!.Position!.Device);
            Assert.Contains(view.Links, link => link.Forward && link.Relation == "Subject");
            Assert.Equal("By", Assert.Single(view.Memory!.Timeline).Label);
            Assert.Equal("Mention", Assert.Single(view.Memory.Encounters).Kind);
            Assert.DoesNotContain("Private note", JsonSerializer.Serialize(view));
            var atDevice = await lens.LensAsync(asset, request, () => Task.FromResult(true),
                () => Task.FromResult(SpoilerLevel.UpToProgress), default,
                loadBook: (_, digest, locator) => Task.FromResult(KoReaderEpubPoint.Earlier(bytes, digest, locator, default)));
            Assert.Contains(atDevice!.Memory!.Encounters, x => x.Source == "Book text" && x.Kind == "Mention");
            Assert.Equal(saved.Revision, (await states.GetAsync(profile, asset))!.Revision);

            saved.ExtendedProperties = new() { ["cfi"] = "epubcfi(/6/2!/4/4/1:1)" };
            saved.ProgressPct = 20;
            await states.SaveAsync(saved);
            using var pulled = JsonDocument.Parse(await client.GetStringAsync(progress + "/" + document));
            Assert.Equal("/body/DocFragment/body/p[1]/text().1", pulled.RootElement.GetProperty("progress").GetString());
            Assert.Equal(0.2, pulled.RootElement.GetProperty("percentage").GetDouble());
            Assert.Null(await lens.LensAsync(asset, request, () => Task.FromResult(true),
                () => Task.FromResult(SpoilerLevel.Everything), default));
        }
        Assert.Equal(books.Length, (await NotebookAsync(account)).Items.Length);
    }
}
#endif
