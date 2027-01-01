#if DEBUG
using System.IO.Compression;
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
using MediaEngine.Domain.Authorization;
using MediaEngine.Ingestion;
using MediaEngine.Storage;

namespace MediaEngine.Api.Tests;

public sealed partial class AuthorizedDisplayProjectionReadServiceTests
{
    [Fact]
    public void NotebookMovesOnlyUniqueUnchangedChaptersAndPreservesBothEndpoints()
    {
        static MemoryStream Edition(params string[] paragraphs)
        {
            var file = new MemoryStream();
            file.Write(EpubBuilder.Create("Harbour", "Example", "0000000000000", 2026, "Example"));
            file.Position = 0;
            using var zip = new ZipArchive(file, ZipArchiveMode.Update, leaveOpen: true);
            zip.GetEntry("OEBPS/content.opf")!.Delete();
            void Write(string name, string xml)
            {
                using var writer = new StreamWriter(zip.CreateEntry("OEBPS/" + name).Open());
                writer.Write(xml);
            }
            var manifest = new StringBuilder();
            var spine = new StringBuilder();
            for (var i = 0; i < paragraphs.Length; ++i)
            {
                manifest.Append($"<item id='s{i}' href='s{i}.xhtml' media-type='application/xhtml+xml'/>");
                spine.Append($"<itemref idref='s{i}'/>");
                Write($"s{i}.xhtml", $"<html xmlns='http://www.w3.org/1999/xhtml'><head><title>{i}</title></head><body><p>{paragraphs[i]}</p></body></html>");
            }
            Write("content.opf", $"<package><metadata/><manifest>{manifest}</manifest><spine>{spine}</spine></package>");
            return file;
        }

        const string chapter = "The ship entered the harbour at dawn.";
        using var original = Edition(chapter);
        using var moved = Edition("A <em>new</em> preface", chapter);
        using var duplicate = Edition("Preface", chapter, chapter);
        using var altered = Edition("Preface", chapter + " Another sentence.");
        const string range = "epubcfi(/6/2[s0]!/4/2,/1:4,/1:8)";
        Assert.Equal("epubcfi(/6/4!/4/2,/1:4,/1:8)", NotebookEquivalent.Equivalent(original, moved, range, default));
        Assert.Equal("epubcfi(/6/2!/4/2/1:5)", NotebookEquivalent.Equivalent(moved, original, "epubcfi(/6/4!/4/2/1:5)", default));
        Assert.Null(NotebookEquivalent.Equivalent(original, duplicate, range, default));
        Assert.Null(NotebookEquivalent.Equivalent(duplicate, original, "epubcfi(/6/4!/4/2/1:5)", default));
        Assert.Null(NotebookEquivalent.Locate(original, altered, range, default));

        using var formatted = Edition("A new foreword", "The <em>sh</em>ip entered the harbour at dawn.");
        const string split = "epubcfi(/6/4!/4/2,/2/1:0,/3:2)";
        var relocated = NotebookEquivalent.Locate(original, formatted, range, default);
        Assert.Equal(split, relocated?.Locator);
        Assert.Null(relocated?.ChangedText);
        Assert.Equal("epubcfi(/6/2!/4/2,/1:4,/1:8)", NotebookEquivalent.Locate(formatted, original, split, default)?.Locator);

        const string quote = "the lantern beside the shattered window";
        const string before = "At sunrise Mira found ";
        const string after = " under a painted arch.";
        using var first = Edition(before + quote + after);
        var selected = $"epubcfi(/6/2!/4/2,/1:{before.Length},/1:{before.Length + quote.Length})";
        const string replacement = "the lantern beside the broken window";
        using var revised = Edition("Yesterday. " + before + "<i>" + replacement + "</i>" + after);
        var result = NotebookEquivalent.Locate(first, revised, selected, default);
        Assert.Equal(replacement, result?.ChangedText);
        Assert.Equal($"epubcfi(/6/2!/4/2/2,/1:0,/1:{replacement.Length})", result?.Locator);
        using var repeated = Edition(before + replacement + after, before + replacement + after);
        Assert.Null(NotebookEquivalent.Locate(first, repeated, selected, default));
        using var unrelated = Edition("Someone reported " + replacement + " on the shore.");
        Assert.Null(NotebookEquivalent.Locate(first, unrelated, selected, default));
        using var hidden = Edition(before + "<span hidden='hidden'>" + quote + "</span>" + after);
        Assert.Null(NotebookEquivalent.Locate(first, hidden, selected, default));
        using var omitted = Edition(before + "nothing" + after);
        Assert.Null(NotebookEquivalent.Locate(first, omitted, selected, default));
    }

    [Fact]
    public async Task KoReader_UsesSparseBinarySamples()
    {
        using var file = new MemoryStream(Enumerable.Range(0, 7000).Select(n => (byte)(n % 251)).ToArray());
        Assert.Equal("5b0d78ea442dac69d258c776cc8d0155", await KoReaderHttpHandler.DocumentAsync(file, default));
    }

    [Fact]
    public void KoReader_RepeatedTextUsesExactSiblingAndOffsetInEachDirection()
    {
        using var file = new MemoryStream();
        file.Write(EpubBuilder.Create("Twin", "Example", "0000000000000", 2026, "Example"));
        file.Position = 0;
        using (var archive = new ZipArchive(file, ZipArchiveMode.Update, leaveOpen: true))
        {
            archive.GetEntry("OEBPS/chapter1.xhtml")!.Delete();
            using var writer = new StreamWriter(archive.CreateEntry("OEBPS/chapter1.xhtml").Open());
            writer.Write("""<html xmlns="http://www.w3.org/1999/xhtml"><head/><body><p>Twice</p><p>Twice</p></body></html>""");
        }
        const string second = "/body/DocFragment/body/p[2]/text().3";
        var point = Assert.IsType<KoReaderEpubPoint>(KoReaderEpubPoint.Map(file, second, true));
        Assert.Equal("epubcfi(/6/2!/4/4/1:3)", point.Cfi);
        Assert.Equal(second, KoReaderEpubPoint.Map(file, point.Cfi, false)!.XPointer);
        Assert.Null(KoReaderEpubPoint.Map(file, "/body/DocFragment/body/p/text().3", true));
        Assert.Null(KoReaderEpubPoint.Map(file, "/body/DocFragment/body/p[2]/text().99", true));
        Assert.Null(KoReaderEpubPoint.Map(file, "epubcfi(/6/2!/4/4,/1:3,/1:4)", false));
        using var alternate = new MemoryStream(file.ToArray());
        Assert.True(NotebookEquivalent.SamePassage(file, alternate, point.Cfi));
        Assert.True(NotebookEquivalent.SamePassage(file, alternate, "epubcfi(/6/2!/4/4,/1:3,/1:4)"));
        Assert.False(NotebookEquivalent.SamePassage(file, alternate, "epubcfi(/6/2!/4/4,/1:3,/1:6)"));
        Assert.False(NotebookEquivalent.SamePassage(file, alternate, "epubcfi(/6/2!/4/4,/1:3,/1:1)"));
        using var changed = new MemoryStream();
        changed.Write(file.ToArray());
        changed.Position = 0;
        using (var archive = new ZipArchive(changed, ZipArchiveMode.Update, leaveOpen: true))
        {
            archive.GetEntry("OEBPS/chapter1.xhtml")!.Delete();
            using var writer = new StreamWriter(archive.CreateEntry("OEBPS/chapter1.xhtml").Open());
            writer.Write("""<html xmlns="http://www.w3.org/1999/xhtml"><head/><body><p>Extra</p><p>Twice</p></body></html>""");
        }
        Assert.False(NotebookEquivalent.SamePassage(file, changed, point.Cfi));
    }

    [Theory]
    [InlineData(".epub", "/body/DocFragment/body/p[2]/text().3", "epubcfi(/6/2!/4/6/1:3)", "epubcfi(/6/2!/4/4/1:1)", "/body/DocFragment/body/p[1]/text().1")]
    [InlineData(".pdf", "1", "1", "1", "1")]
    [InlineData(".cbz", "2", "2", "1", "1")]
    public async Task KoReader_OnlyThePairedDeviceCanSyncTheDeliveredVersion(
        string extension, string external, string expected, string earlier, string pulled)
    {
        var devices = new ClientAuthorizationService(
            new ClientAuthorizationRepository(_database), _accounts, _applications, new PermissionRegistry(), TimeProvider.System);
        var account = Guid.NewGuid();
        await CreateHumanAsync(account, EveryFeature, new HashSet<Guid>());
        var profile = ProfileOf(account);
        var readOnly = Assert.IsType<ReaderPairingResponse>(await devices.PairReaderAsync("Catalog", account, profile, default));
        var paired = Assert.IsType<ReaderPairingResponse>(await devices.PairReaderAsync("Reader", account, profile, default, koReaderProgress: true));
        var key = ClientAuthorizationService.ReaderSyncKey(paired.Password);
        Assert.Null(await devices.ValidateAccessTokenAsync("kosync:" + key));
        Assert.Null(await devices.ValidateReaderPasswordAsync(key, default));
        await using var host = await StartOpdsAsync(null, devices);
        using var client = host.Client;
        const string auth = "/read/kosync/users/auth";
        const string progress = "/read/kosync/syncs/progress";
        client.DefaultRequestHeaders.Authorization = null;
        client.DefaultRequestHeaders.Add("x-auth-user", "tuvima");
        client.DefaultRequestHeaders.Add("x-auth-key", ClientAuthorizationService.ReaderSyncKey(readOnly.Password));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(auth)).StatusCode);
        client.DefaultRequestHeaders.Remove("x-auth-key");
        client.DefaultRequestHeaders.Add("x-auth-key", key);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(auth)).StatusCode);

        var bytes = extension switch
        {
            ".pdf" => DocumentFixtures.Pdf("Sample"),
            ".cbz" => CbzBuilder.Create("Issue", pageCount: 2),
            _ => EpubBuilder.Create("Example", "Writer", "0000000000000", 2026, "Sample"),
        };
        var asset = await AddPublicationAsync(host, Guid.NewGuid(), "Example", extension, bytes);
        var path = Path.Combine(host.Files.FullName, asset.ToString("N") + extension);
        var hash = (await new AssetHasher().ComputeAsync(path)).Hex;
        using (var connection = _database.CreateConnection())
        {
            connection.Execute("UPDATE media_assets SET content_hash=@hash WHERE id=@asset", new { hash, asset });
        }

        var document = await KoReaderHttpHandler.DocumentAsync(new MemoryStream(bytes), default);
        var get = progress + "/" + document;
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(get)).StatusCode);
        client.DefaultRequestHeaders.Authorization = Basic("tuvima", paired.Password);
        Assert.Equal(bytes, await client.GetByteArrayAsync($"/read/{asset:D}/file{extension}"));
        client.DefaultRequestHeaders.Authorization = null;
        var deliveries = new ReaderDeliveryRepository(_database);
        for (var i = 0; i < 100 && deliveries.Find(paired.DeviceId, profile, document) is null; i++)
        {
            await Task.Delay(20);
        }
        var delivery = Assert.IsType<ReaderDelivery>(deliveries.Find(paired.DeviceId, profile, document));
        Assert.Null(deliveries.Find(Guid.NewGuid(), profile, document));

        async Task<HttpStatusCode> PushAsync(string point)
        {
            var body = JsonSerializer.Serialize(new { document, progress = point, percentage = 0.8, device_id = "untrusted" });
            using var response = await client.PutAsync(progress, new StringContent(body, Encoding.UTF8, "application/json"));
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.UnprocessableEntity, await PushAsync("99999"));
        Assert.Equal(HttpStatusCode.OK, await PushAsync(external));
        Assert.Equal(HttpStatusCode.OK, await PushAsync(external));
        var states = new UserStateRepository(_database);
        var saved = (await states.GetAsync(profile, asset))!;
        Assert.Equal(1, saved.Revision);
        using (var store = new PrivateWorldStore(_database))
        {
            var file = new WorldFile { Asset = asset, Media = extension == ".cbz" ? "Comics" : "Books", Hash = saved.ContentHash };
            var source = new LensRequest(profile, 99, Seconds: 50, Page: 900, Source: new("confirmed"));
            var current = PrivateWorldService.ResolvePosition(store, file, source);
            Assert.NotNull(current);
            Assert.Equal("Reader", current.Value.Label.Device);
            Assert.NotNull(current.Value.Label.Recorded);
            Assert.Null(current.Value.Request.Seconds);
            Assert.Equal(80d, current.Value.Request.Percent);
            Assert.Equal(extension == ".epub" ? "chapter" : "page", current.Value.Label.Kind);
            Assert.Null(PrivateWorldService.ResolvePosition(store, file with { Hash = "changed" }, source));
            Assert.Null(PrivateWorldService.ResolvePosition(store, file, source with { Profile = Guid.NewGuid() }));
            var manual = PrivateWorldService.ResolvePosition(store, file, source with { Source = new("page", 1) });
            Assert.NotNull(manual);
            Assert.Null(manual.Value.Request.Percent);
            Assert.Null(manual.Value.Request.Seconds);
            Assert.Null(manual.Value.Label.Device);
            Assert.Equal(1, manual.Value.Request.Page);
            Assert.Equal(1, (await states.GetAsync(profile, asset))!.Revision);
        }
        var locator = extension == ".epub" ? "cfi" : "page";
        Assert.Equal(expected, saved.ExtendedProperties[locator]);
        Assert.Equal(external, saved.ExtendedProperties["koreader_position"]);
        Assert.Equal(80, saved.ProgressPct);
        saved.ExtendedProperties = new() { [locator] = earlier };
        saved.ProgressPct = 20;
        await states.SaveAsync(saved);
        Assert.Equal(HttpStatusCode.OK, await PushAsync(external));
        using var answer = JsonDocument.Parse(await client.GetStringAsync(get));
        Assert.Equal(pulled, answer.RootElement.GetProperty("progress").GetString());
        Assert.Equal(0.2, answer.RootElement.GetProperty("percentage").GetDouble());

        if (extension == ".epub")
        {
            Assert.Equal(HttpStatusCode.OK, await PushAsync("/body/DocFragment/body/p[1]/text().2"));
            var pending = Assert.Single(await states.GetPendingAsync(profile));
            Assert.True(await states.ResolveAsync(profile, asset, pending.Id, saved.Revision, true));
            Assert.Equal(HttpStatusCode.OK, await PushAsync(external));
            Assert.Empty(await states.GetPendingAsync(profile));
            Assert.Equal(expected, (await states.GetAsync(profile, asset))!.ExtendedProperties[locator]);
        }

        await File.AppendAllTextAsync(path, "changed edition");
        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync(get)).StatusCode);
        await File.WriteAllBytesAsync(path, bytes);
        await deliveries.RecordAsync(delivery with { FullHash = "different" }, default);
        Assert.Null(deliveries.Find(paired.DeviceId, profile, document));
        Assert.Equal(HttpStatusCode.NotFound, await PushAsync(external));
        using var active = new PairedReaderStream(new MemoryStream(new byte[512 * 1024]), deliveries, paired.DeviceId, profile);
        var buffer = new byte[512 * 1024];
        Assert.Equal(256 * 1024, await active.ReadAsync(buffer));
        Assert.True(await devices.RevokeDeviceAsync(paired.DeviceId, profile));
        await Assert.ThrowsAsync<IOException>(() => active.ReadAsync(buffer).AsTask());
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(get)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await PushAsync(external));
    }
}
#endif
