#if DEBUG
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Dapper;
using MediaEngine.Api.DevSupport;
using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Domain.Authorization;
using MediaEngine.Ingestion;
using MediaEngine.Storage;
using SkiaSharp;

namespace MediaEngine.Api.Tests;

public sealed partial class AuthorizedDisplayProjectionReadServiceTests
{
    [Fact]
    public async Task ReaderCopies_UpdateTitlesAndCoversWithoutMovingTheOriginalOrItsSavedPositions()
    {
        var devices = new ClientAuthorizationService(
            new ClientAuthorizationRepository(_database), _accounts, _applications, new PermissionRegistry(), TimeProvider.System);
        var account = Guid.NewGuid();
        await CreateHumanAsync(account, EveryFeature, new HashSet<Guid>());
        var profile = ProfileOf(account);
        var reader = Assert.IsType<ReaderPairingResponse>(await devices.PairReaderAsync("Reader", account, profile, default, koReaderProgress: true));
        var other = Assert.IsType<ReaderPairingResponse>(await devices.PairReaderAsync("Other", account, profile, default));
        var deliveries = new ReaderDeliveryRepository(_database);
        Assert.False(await deliveries.EnableCopiesAsync(reader.DeviceId, Guid.NewGuid(), default));
        Assert.True(await deliveries.EnableCopiesAsync(reader.DeviceId, profile, default));
        Assert.False(deliveries.PrefersCopies(other.DeviceId, profile));
        await using var host = await StartOpdsAsync(null, devices);
        using var client = host.Client;
        var original = EpubBuilder.Create("Raw title", "Raw author", "0000000000000", 2026, "Sample");
        var asset = await AddPublicationAsync(host, Guid.NewGuid(), "Approved title", ".epub", original);
        var path = Path.Combine(host.Files.FullName, asset.ToString("N") + ".epub");
        var hash = (await new AssetHasher().ComputeAsync(path)).Hex;
        var cover = Path.Combine(host.Files.FullName, "selected.png");
        var art = Guid.NewGuid();
        using (var connection = _database.CreateConnection())
        {
            connection.Execute("""
                UPDATE media_assets SET content_hash=@hash WHERE id=@asset;
                INSERT INTO canonical_values(entity_id,key,value,last_scored_at) VALUES
                    (@asset,'author','Approved author',CURRENT_TIMESTAMP);
                INSERT INTO artwork_assets(id,content_hash,original_path,width_px,height_px,aspect_class,source_provider,created_at)
                    VALUES(@art,'cover1',@cover,120,180,'Poster','user_upload',CURRENT_TIMESTAMP);
                INSERT INTO entity_artwork_links(id,entity_id,entity_type,artwork_asset_id,role,context,source_asset_type,is_preferred,created_at)
                    SELECT @link,edition_id,'Edition',@art,'Primary','','CoverArt',1,CURRENT_TIMESTAMP FROM media_assets WHERE id=@asset;
                """, new { asset, hash, art, cover, link = Guid.NewGuid() });
        }

        void ChooseCover(SKColor color)
        {
            using var bitmap = new SKBitmap(120, 180);
            bitmap.Erase(color);
            using var image = SKImage.FromBitmap(bitmap);
            using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(cover, encoded.ToArray());
        }

        async Task<string> CheckDeliveryAsync(byte[] bytes)
        {
            var document = await KoReaderHttpHandler.DocumentAsync(new MemoryStream(bytes), default);
            for (var attempt = 0; attempt < 100 && deliveries.Find(reader.DeviceId, profile, document) is null; attempt++)
            {
                await Task.Delay(20);
            }
            var delivery = Assert.IsType<ReaderDelivery>(deliveries.Find(reader.DeviceId, profile, document));
            Assert.Equal(ReaderDelivery.EpubSameSpine, delivery.LocatorMapping);
            Assert.True(delivery.MatchesSource(hash, ".epub"));
            Assert.False(delivery.MatchesSource(hash, ".pdf"));
            Assert.NotEqual(hash, delivery.FullHash);
            return document;
        }

        var route = $"/read/{asset:D}/file.epub";
        ChooseCover(SKColors.Blue);
        client.DefaultRequestHeaders.Authorization = Basic("tuvima", other.Password);
        Assert.Equal(original, await client.GetByteArrayAsync(route));
        client.DefaultRequestHeaders.Authorization = Basic("tuvima", reader.Password);
        using var firstResponse = await client.GetAsync(route);
        firstResponse.EnsureSuccessStatusCode();
        var first = await firstResponse.Content.ReadAsByteArrayAsync();
        Assert.Equal(first, await client.GetByteArrayAsync(route));
        var firstDocument = await CheckDeliveryAsync(first);
        Assert.NotEqual(await KoReaderHttpHandler.DocumentAsync(new MemoryStream(original), default), firstDocument);
        using var before = new ZipArchive(new MemoryStream(original), ZipArchiveMode.Read);
        using var after = new ZipArchive(new MemoryStream(first), ZipArchiveMode.Read);
        Assert.Equal("mimetype", after.Entries[0].FullName);
        static byte[] ReadEntry(ZipArchive archive, string name)
        {
            using var stream = archive.GetEntry(name)!.Open();
            using var output = new MemoryStream();
            stream.CopyTo(output);
            return output.ToArray();
        }
        foreach (var entry in before.Entries.Where(entry => entry.FullName != "OEBPS/content.opf"))
        {
            Assert.Equal(ReadEntry(before, entry.FullName), ReadEntry(after, entry.FullName));
        }
        var package = XDocument.Parse(Encoding.UTF8.GetString(ReadEntry(after, "OEBPS/content.opf")));
        Assert.Equal("Approved title", package.Descendants().Single(n => n.Name.LocalName == "title").Value);
        Assert.Equal("Approved author", package.Descendants().Single(n => n.Name.LocalName == "creator").Value);
        var picture = package.Descendants().Single(n => (string?)n.Attribute("properties") == "cover-image");
        Assert.Equal("image/jpeg", (string?)picture.Attribute("media-type"));
        using var selected = SKBitmap.Decode(ReadEntry(after, "OEBPS/" + (string?)picture.Attribute("href")));
        Assert.True(selected.GetPixel(12, 12).Blue > 200);

        const string position = "/body/DocFragment/body/p[2]/text().3";
        const string sync = "/read/kosync/syncs/progress";
        client.DefaultRequestHeaders.Authorization = null;
        client.DefaultRequestHeaders.Add("x-auth-user", "tuvima");
        client.DefaultRequestHeaders.Add("x-auth-key", ClientAuthorizationService.ReaderSyncKey(reader.Password));
        var body = JsonSerializer.Serialize(new { document = firstDocument, progress = position, percentage = 0.7 });
        using var pushed = await client.PutAsync(sync, new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, pushed.StatusCode);

        ChooseCover(SKColors.Green);
        client.DefaultRequestHeaders.Authorization = Basic("tuvima", reader.Password);
        using var secondResponse = await client.GetAsync(route);
        secondResponse.EnsureSuccessStatusCode();
        Assert.NotEqual(firstResponse.Headers.ETag, secondResponse.Headers.ETag);
        var secondDocument = await CheckDeliveryAsync(await secondResponse.Content.ReadAsByteArrayAsync());
        Assert.NotEqual(firstDocument, secondDocument);

        using (var connection = _database.CreateConnection())
        {
            connection.Execute("UPDATE canonical_values SET value='Updated title' WHERE entity_id=@asset AND key='title'", new { asset });
        }
        using var resumed = new HttpRequestMessage(HttpMethod.Get, route);
        resumed.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 10);
        resumed.Headers.IfRange = new System.Net.Http.Headers.RangeConditionHeaderValue(secondResponse.Headers.ETag!);
        using var updated = await client.SendAsync(resumed);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var thirdDocument = await CheckDeliveryAsync(await updated.Content.ReadAsByteArrayAsync());
        Assert.NotEqual(secondDocument, thirdDocument);
        client.DefaultRequestHeaders.Authorization = null;
        foreach (var document in new[] { firstDocument, secondDocument, thirdDocument })
        {
            using var response = JsonDocument.Parse(await client.GetStringAsync(sync + "/" + document));
            Assert.Equal(position, response.RootElement.GetProperty("progress").GetString());
        }
        Assert.Equal(original, await File.ReadAllBytesAsync(path));
        var state = await new UserStateRepository(_database).GetAsync(profile, asset);
        Assert.Equal(1, state!.Revision);
        Assert.Equal("epubcfi(/6/2!/4/6/1:3)", state.ExtendedProperties["cfi"]);

        // An edition match and a local cache file alone do not grant artwork delivery rights.
        // The publication still receives the selected metadata, with its original resources intact.
        client.DefaultRequestHeaders.Authorization = Basic("tuvima", reader.Password);
        foreach (var (provider, url) in new[] { ("retail", ""), ("user_upload", "https://example.invalid/cover") })
        {
            using (var connection = _database.CreateConnection())
            {
                connection.Execute("UPDATE artwork_assets SET source_provider=@provider,source_url=@url WHERE id=@art",
                    new { provider, url, art });
            }
            using var copy = new ZipArchive(new MemoryStream(await client.GetByteArrayAsync(route)), ZipArchiveMode.Read);
            Assert.Equal(before.Entries.Select(e => e.FullName).Order(), copy.Entries.Select(e => e.FullName).Order());
            Assert.Contains("Updated title", Encoding.UTF8.GetString(ReadEntry(copy, "OEBPS/content.opf")));
            foreach (var entry in before.Entries.Where(e => e.FullName != "OEBPS/content.opf"))
            {
                Assert.Equal(ReadEntry(before, entry.FullName), ReadEntry(copy, entry.FullName));
            }
        }
    }

    [Fact]
    public async Task ReaderCopies_SignedAndUnrecognizedFormatsAreNeverConverted()
    {
        using var signed = new MemoryStream();
        signed.Write(EpubBuilder.Create("Title", "Example", "0000000000000", 2026, "Sample"));
        signed.Position = 0;
        using (var archive = new ZipArchive(signed, ZipArchiveMode.Update, leaveOpen: true))
        {
            archive.CreateEntry("META-INF/signatures.xml");
        }
        foreach (var bytes in new[] { signed.ToArray(), DocumentFixtures.Pdf("Example"), CbzBuilder.Create("Issue") })
        {
            using var source = new MemoryStream(bytes, writable: false);
            using var destination = new MemoryStream();
            Assert.False(await EpubMetadataTagger.TryWriteDeliveryCopyAsync(source, destination,
                new Dictionary<string, string> { ["title"] = "Correction" }, null, default));
            Assert.Equal(0, destination.Length);
            Assert.Equal(bytes, source.ToArray());
        }
    }
}
#endif
