#if DEBUG
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using MediaEngine.Api.DevSupport;
using MediaEngine.Application.Enrichment.WorldDrafts;
using MediaEngine.Application.Reading;
using MediaEngine.Contracts.Details;
using MediaEngine.Contracts.Reading;
using MediaEngine.Domain;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;
using MediaEngine.TestSupport;

namespace MediaEngine.Api.Tests;

public sealed class PrivateWorldBookTests
{
    // Invented sentences for testing. No novel passages or provider prose.
    [Theory]
    [InlineData("Beloved", "Q971767", "9780307388629", "Sethe", "Cincinnati", "said", "arrived in")]
    [InlineData("Norwegian Wood", "Q751348", "9780307762719", "Naoko", "Tokyo", "said", "arrived in")]
    [InlineData("Test", "Q751348", "9780307762719", "Inès", "Lyon", "répondit", "arriva à")]
    [InlineData("Test", "Q751348", "9780307762719", "Ángela", "Tenerife", "preguntó", "vivía en")]
    public async Task EarlierBookMentionsStayLocalAndDoNotProveAnAppearance(
        string title, string qid, string isbn, string speaker, string place, string speech, string location)
    {
        var crowd = string.Concat(Enumerable.Range(0, 130).Select(i =>
            $"<p>Reader{(char)('a' + i / 26)}{(char)('a' + i % 26)} said hello.</p>"));
        var book = Book(title, isbn, $"""
            <p>{speaker} {speech} nothing about the purple test card.</p>
            <p>They {location} {place}.</p><p>Now.</p>
            <p>“Test,” replied <em>{speaker}</em>.</p>
            <p>They walked through <span><strong>{place}</strong></span>.</p><p>Later.</p>
            <p hidden="hidden">{speaker} said something.</p>
            <p>Future said hello to {speaker}.</p>
            {crowd}
            <p>Juno murmured softly.</p><p>“Yes,” murmured Juno.</p><p>End.</p>
            """);
        var hash = Convert.ToHexStringLower(SHA256.HashData(book));
        DapperConfiguration.Configure();
        var path = Path.Combine(Path.GetTempPath(), $"lens-epub-{Guid.NewGuid():N}.db");
        try
        {
            using var database = new DatabaseConnection(path);
            database.InitializeSchema();
            using var sql = database.CreateConnection();
            var asset = Guid.NewGuid();
            var args = new
            {
                asset,
                work = Guid.NewGuid(),
                edition = Guid.NewGuid(),
                library = Guid.NewGuid().ToString(),
                hash,
                qid,
                description = $"{speaker}, {place}, Future and Unseen.",
                wiki = WellKnownProviders.Wikidata,
            };
            sql.Execute("""
                INSERT INTO works(id,media_type,wikidata_qid) VALUES(@work,'Books',@qid);
                INSERT INTO editions(id,work_id) VALUES(@edition,@work);
                INSERT INTO media_assets(id,edition_id,library_id,content_hash,file_path_root)
                    VALUES(@asset,@edition,@library,@hash,'synthetic');
                INSERT INTO canonical_values(entity_id,key,value,last_scored_at,winning_provider_id) VALUES
                    (@asset,'wikidata_qid',@qid,CURRENT_TIMESTAMP,@wiki),
                    (@asset,'description',@description,CURRENT_TIMESTAMP,@wiki);
                """, args);
            var service = new PrivateWorldService(database);
            var request = new LensRequest(Guid.NewGuid(), Locator: "epubcfi(/6/2[ch1]!/4/6/1:0)",
                Recall: true, IncludePassages: true, Selection: speaker);
            var loads = 0;
            var bytes = book;
            Task<LensView?> Read(LensRequest input, SpoilerLevel level = SpoilerLevel.Everything, bool allowed = true) =>
                service.LensAsync(asset, input, () => Task.FromResult(allowed), () => Task.FromResult(level),
                    default, loadBook: (_, digest, locator) =>
                    {
                        loads++;
                        return Task.FromResult(KoReaderEpubPoint.Earlier(bytes, digest, locator, default));
                    });
            Assert.Null(await Read(request, allowed: false));
            Assert.Empty((await Read(request with { IncludePassages = false }))!.Links);
            Assert.Empty((await Read(request with { FollowDevice = "device" }))!.Links);
            Assert.Empty((await Read(request with { Recall = false }))!.Links);
            Assert.Equal(0, loads);

            var view = (await Read(request))!;
            Assert.Contains(view.Links, x => x.Forward && x.Label == "Possible character" && x.Target == speaker);
            Assert.Contains(view.Links, x => x.Forward && x.Label == "Possible setting" && x.Target == place);
            Assert.Equal(4, view.Links.Length);
            var mention = Assert.Single(view.Memory!.Encounters);
            Assert.Equal("Mention", mention.Kind);
            Assert.Equal("epubcfi(/6/2!/4/2/1:0)", mention.Position.Locator);
            Assert.Empty(view.Memory.Timeline);
            var serialized = JsonSerializer.Serialize(view);
            Assert.DoesNotContain("purple", serialized);
            Assert.DoesNotContain("Future", serialized);
            Assert.DoesNotContain("Unseen", serialized);
            Assert.Empty((await Read(request, SpoilerLevel.Strict))!.Links);
            Assert.Empty((await Read(request, SpoilerLevel.UpToProgress))!.Links);
            var selection = request with { Locator = "epubcfi(/6/2!/4/6,/1:0,/1:3)" };
            Assert.Equal(4, (await Read(selection))!.Links.Length);
            var checks = 0;
            Assert.Null(await service.LensAsync(asset, request, () => Task.FromResult(++checks == 1),
                () => Task.FromResult(SpoilerLevel.Everything), default, loadBook: (_, digest, locator) =>
                    Task.FromResult(KoReaderEpubPoint.Earlier(book, digest, locator, default))));
            var later = request with { Locator = "epubcfi(/6/2!/4/16/1:3)" };
            var repeated = (await Read(later, SpoilerLevel.Strict))!;
            Assert.Equal(4, repeated.Links.Length);
            Assert.Equal(2, repeated.Memory!.Encounters.Length);
            Assert.All(repeated.Memory.Encounters, x => Assert.Equal("Mention", x.Kind));
            Assert.Empty((await Read(later with { Selection = "Future" }))!.Memory!.Encounters);
            var late = (await Read(request with { Selection = "juno", Locator = "epubcfi(/6/2!/4/282/1:0)" }, SpoilerLevel.Strict))!;
            Assert.Equal("Juno", late.Links.First(x => x.Forward).Target);
            Assert.Equal(2, late.Memory!.Encounters.Length);
            sql.Execute("UPDATE canonical_values SET needs_review=1 WHERE key='description'");
            Assert.Empty((await Read(request))!.Links);
            sql.Execute("UPDATE canonical_values SET needs_review=0 WHERE key='description'");
            sql.Execute("UPDATE canonical_values SET needs_review=1 WHERE key='wikidata_qid'");
            Assert.Empty((await Read(request))!.Links);
            var other = Guid.NewGuid();
            const string range = "epubcfi(/6/2!/4/4,/1:0,/1:4)";
            var details = new NotebookDetails(Note: "Private", Correction: new(asset, hash, new(Cfi: range)));
            sql.Execute("""
                INSERT INTO editions(id,work_id) VALUES(@edition,@work);
                INSERT INTO media_assets(id,edition_id,library_id,content_hash,file_path_root)
                    VALUES(@other,@edition,@library,'old','other.epub');
                INSERT INTO reader_highlights(id,user_id,asset_id,chapter_index,start_offset,end_offset,
                    cfi_range,selected_text,notebook,notebook_hash)
                    VALUES(@id,@profile,@other,0,0,4,'epubcfi(/6/2!/4/2,/1:0,/1:4)','Port',@overlay,'old');
                """, new
            {
                args.work,
                args.library,
                other,
                edition = Guid.NewGuid(),
                profile = request.Profile.ToString("D"),
                id = Guid.NewGuid(),
                overlay = JsonSerializer.Serialize(details),
            });
            async Task<LensMemory> Recall(LensRequest input, params Guid[] visible) =>
                (await service.LensAsync(asset, input, () => Task.FromResult(true),
                    () => Task.FromResult(SpoilerLevel.Strict), default,
                    notebookCopies: _ => Task.FromResult<IReadOnlySet<Guid>>(visible.ToHashSet())))!.Memory!;
            var query = request with { Selection = "Port" };
            var memory = await Recall(query, asset, other);
            Assert.Equal(range, Assert.Single(memory.Encounters).Position.Locator);
            Assert.Equal("Port", Assert.Single(memory.Timeline).Label);
            Assert.DoesNotContain("Private", JsonSerializer.Serialize(memory));
            Assert.Empty((await Recall(query, asset)).Timeline);
            Assert.Empty((await Recall(query with { Locator = "epubcfi(/6/2!/4/4/1:3)" }, asset, other)).Timeline);
            Assert.Empty((await Recall(query with { FollowDevice = "other" }, asset, other)).Timeline);
            Assert.Empty((await Recall(query with { Profile = Guid.NewGuid() }, asset, other)).Timeline);
            sql.Execute("UPDATE media_assets SET content_hash='replacement' WHERE id=@asset", new { asset });
            Assert.Empty((await Recall(query, asset, other)).Timeline);
            sql.Execute("UPDATE media_assets SET content_hash=@hash WHERE id=@asset", new { asset, hash });
            sql.Execute("""
                INSERT INTO households(id,name,created_at) VALUES(@home,'Home',datetime('now'));
                INSERT INTO profiles(id,display_name,created_at,household_id) VALUES(@profile,'Reader',datetime('now'),@home);
                INSERT INTO notebook_annotations(id,profile_id,asset_id,original_hash,source_json,created_at)
                    VALUES(@id,@profile,@asset,@hash,@save,datetime('now'));
                """, new
            {
                id = Guid.NewGuid(),
                home = Guid.NewGuid(),
                profile = request.Profile,
                asset,
                hash,
                save = """{"Kind":"region","Position":{"Page":7,"Region":{"Left":0,"Top":0,"Width":0.1,"Height":0.2}},"Label":"Port map"}""",
            });
            var page = query with { Page = 6, Locator = null };
            Assert.Empty((await Recall(page, asset)).Encounters);
            var map = Assert.Single((await Recall(page with { Page = 7 }, asset)).Encounters);
            Assert.Equal(new PortableWorldPlacement("page", 7), map.Position);
            bytes = [.. book, 0];
            Assert.Empty((await Read(later))!.Memory!.Encounters);
        }
        finally
        {
            TestTemp.ReleaseSqlitePool(path);
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                File.Delete(path + suffix);
            }
        }
    }

    [Fact]
    public void EarlierSpineItemsUseTheirOwnPathsAndStopBeforeHiddenAndFutureText()
    {
        using var stream = new MemoryStream();
        stream.Write(Book("Test", "", "<div><p>Opening.</p></div><p hidden='hidden'>Hidden.</p>"));
        stream.Position = 0;
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            var package = archive.GetEntry("OEBPS/content.opf")!;
            string xml;
            using (var reader = new StreamReader(package.Open()))
            {
                xml = reader.ReadToEnd();
            }
            package.Delete();
            using (var writer = new StreamWriter(archive.CreateEntry("OEBPS/content.opf").Open()))
            {
                writer.Write(xml.Replace("</manifest>",
                    "<item id='next' href='next.xhtml' media-type='application/xhtml+xml'/></manifest>", StringComparison.Ordinal)
                    .Replace("</spine>", "<itemref idref='next'/></spine>", StringComparison.Ordinal));
            }
            using var next = new StreamWriter(archive.CreateEntry("OEBPS/next.xhtml").Open());
            next.Write("<html xmlns='http://www.w3.org/1999/xhtml'><head/><body><p>Before Future</p><p>After</p></body></html>");
        }
        var bytes = stream.ToArray();
        var rows = KoReaderEpubPoint.Earlier(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)), "epubcfi(/6/4[next]!/4/2/1:9)", default);
        Assert.Equal(["Opening.", "Before "], rows.Select(x => x.Text));
        Assert.Equal(["epubcfi(/6/2!/4/2/2/1:0)", "epubcfi(/6/4!/4/2/1:0)"], rows.Select(x => x.Locator));
        foreach (var row in rows)
        {
            Assert.NotNull(KoReaderEpubPoint.Map(new MemoryStream(bytes), row.Locator, false));
        }
    }

    [Fact]
    public void FormattedNamesKeepRealTextAnchorsAndStopInsideTheSelection()
    {
        var bytes = Book("Test", "", """
            <p><em>Na</em>oko said hello.</p>
            <p>They <span hidden="hidden">returned to London</span> today.</p>
            <p>They arrived in <strong><i>Tokyo</i></strong>. Next Se<em>the</em> replied.</p>
            <p>Future.</p>
            """);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        BookParagraph[] Read(string suffix) =>
            [.. KoReaderEpubPoint.Earlier(bytes, hash, $"epubcfi(/6/2!/4/6{suffix})", default)];
        var rows = Read("/4/1:2");
        Assert.Equal(["Naoko said hello.", "They arrived in Tokyo. Next "], rows.Select(x => x.Text));
        Assert.Equal(["epubcfi(/6/2!/4/2/2/1:0)", "epubcfi(/6/2!/4/6/1:0)"], rows.Select(x => x.Locator));
        Assert.Equal("They arrived in ", Read("/2/2/1:3")[1].Text);
        Assert.Equal("They arrived in Tokyo. ", Read("/3:4")[1].Text);
        Assert.Empty(Read("/7:1"));
        Assert.Empty(Read("/2:0"));
        Assert.Null(KoReaderEpubPoint.Map(new MemoryStream(bytes), rows[0].Locator, false));
    }

    [Fact]
    public void NoFallbackForAnUnverifiedLocatorOrDamagedArchive()
    {
        var file = Book("Test", "", "<p>Earlier.</p><p>Later.</p>");
        var hash = Convert.ToHexStringLower(SHA256.HashData(file));
        Assert.Empty(KoReaderEpubPoint.Earlier(file, hash, "epubcfi(/6/2[other]!/4/4/1:1)", default));
        Assert.Empty(KoReaderEpubPoint.Earlier(file, hash, "epubcfi(/6/2!/4/4/1:999)", default));
        byte[] damaged = [0];
        Assert.Empty(KoReaderEpubPoint.Earlier(damaged, Convert.ToHexStringLower(SHA256.HashData(damaged)), "epubcfi(/6/2!/4/4/1:0)", default));
    }

    private static byte[] Book(string title, string isbn, string body)
    {
        using var memory = new MemoryStream();
        memory.Write(EpubBuilder.Create(title, "Test", isbn, 2026, "Sample"));
        memory.Position = 0;
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Update, leaveOpen: true))
        {
            const string path = "OEBPS/chapter1.xhtml";
            zip.GetEntry(path)!.Delete();
            using var writer = new StreamWriter(zip.CreateEntry(path).Open());
            writer.Write($"<html xmlns=\"http://www.w3.org/1999/xhtml\"><head/><body>{body}</body></html>");
        }
        return memory.ToArray();
    }
}
#endif
