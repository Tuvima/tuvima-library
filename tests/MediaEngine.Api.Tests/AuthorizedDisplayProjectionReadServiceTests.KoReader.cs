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
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task KoboWireless_RequiresSelectedDeliveredEditionAndSeparateGrant(bool deletions, bool highlights)
    {
        var devices = new ClientAuthorizationService(
            new ClientAuthorizationRepository(_database), _accounts, _applications, new PermissionRegistry(), TimeProvider.System);
        var account = Guid.NewGuid();
        await CreateHumanAsync(account, EveryFeature, new HashSet<Guid>());
        var profile = ProfileOf(account);
        var paired = Assert.IsType<ReaderPairingResponse>(await devices.PairReaderAsync("Kobo", account, profile, default, koboSync: true, koboDeletions: deletions, koboHighlights: highlights));
        var other = Assert.IsType<ReaderPairingResponse>(await devices.PairReaderAsync("Reader", account, profile, default, koReaderProgress: true));
        await using var host = await StartOpdsAsync(null, devices);
        using var client = host.Client;
        client.DefaultRequestHeaders.Authorization = Basic("tuvima", paired.Password);
        using var book = HighlightEdition("Morning sun.", "Evening sky.");
        var asset = await AddPublicationAsync(host, Guid.NewGuid(), "Test", ".epub", book.ToArray());
        var path = Path.Combine(host.Files.FullName, asset.ToString("N") + ".epub");
        var hash = (await new AssetHasher().ComputeAsync(path)).Hex;
        using var connection = _database.CreateConnection();
        connection.Execute("UPDATE media_assets SET content_hash=@hash WHERE id=@asset", new { hash, asset });
        var shelves = new ReaderShelfRepository(_database);
        var owner = new ReaderShelfOwner(paired.DeviceId, account, profile);
        var url = $"/read/{asset:D}/file.epub";
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url)).StatusCode);
        Assert.True(await shelves.SetAsync(owner, new(asset, null, true), hash, DateTimeOffset.UtcNow, default));
        using var head = await client.SendAsync(new(HttpMethod.Head, url));
        head.EnsureSuccessStatusCode();
        var digest = head.Headers.ETag!.Tag.Trim('"');
        var exchange = $"/read/{asset:D}/kobo/{digest}";
        Assert.Equal(HttpStatusCode.NoContent, (await client.GetAsync(exchange)).StatusCode);
        var copy = await client.GetByteArrayAsync(url);
        Assert.Equal(digest, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(copy)));
        Assert.Equal(book.ToArray(), await File.ReadAllBytesAsync(path));
        using var archive = new ZipArchive(new MemoryStream(copy));
        using var text = new StreamReader(archive.GetEntry("OEBPS/s1.xhtml")!.Open());
        Assert.Contains("kobo.1.1", await text.ReadToEndAsync());
        for (var i = 0; i < 100 && (await client.GetAsync(exchange)).StatusCode == HttpStatusCode.NoContent; i++)
        {
            await Task.Delay(10);
        }

        async Task<HttpStatusCode> Put(object body) =>
            (await client.PutAsync(exchange, new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"))).StatusCode;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await Put(new { chapter = "s1.xhtml", span = "kobo.1.2", percent = 60 }));
        Assert.Equal(HttpStatusCode.OK, await Put(new { chapter = "s1.xhtml", span = "kobo.1.1", percent = 60 }));
        var marks = new[] { new { id = "abc", file = "OEBPS/s1.xhtml", start = "kobo.1.1", end = "kobo.1.1",
            startChar = 0, endChar = 7, text = "Evening", note = "Private" } };
        Assert.Equal(HttpStatusCode.OK, await Put(new { marks }));
        Assert.Equal(HttpStatusCode.OK, await Put(new { marks }));
        using var state = JsonDocument.Parse(await client.GetStringAsync(exchange));
        Assert.Equal("s1.xhtml", state.RootElement.GetProperty("position").GetProperty("chapter").GetString());
        Assert.Equal(1, state.RootElement.GetProperty("notes").GetArrayLength());
        var item = Assert.Single(new NotebookRepository(_database).List(profile, default));
        Assert.Equal("epubcfi(/6/4!/4/2,/1:0,/1:7)", item.Original.Position?.Cfi);
        var notebook = new NotebookService(new NotebookRepository(_database));
        async Task<MediaEngine.Contracts.Reading.NotebookView> ViewAsync() =>
            await notebook.ReadAsync(profile, [new(asset, Guid.NewGuid(), "Test", "Book", [])], default);
        async Task<JsonElement> GetAsync()
        {
            using var response = JsonDocument.Parse(await client.GetStringAsync(exchange));
            return response.RootElement.Clone();
        }
        Task<HttpStatusCode> UpdateNote(string note) => Put(new { marks = new[] { marks[0] with { note = note } } });
        var remove = new { deleted = new[] { "abc" } };
        Assert.Equal(deletions, state.RootElement.GetProperty("allowDeletes").GetBoolean());
        Assert.False(state.RootElement.GetProperty("hasRemovals").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, await UpdateNote("From Kobo"));
        var single = Assert.Single((await ViewAsync()).Items);
        Assert.Equal(item.Id, single.Id);
        Assert.Equal("From Kobo", single.Details.Note);
        Assert.Equal(NotebookWriteStatus.Saved, await notebook.EditAsync(profile, asset, single.Id,
            new(single.Origin, single.Revision, single.Details with { Note = "Library edit" }), default));
        Assert.Equal(HttpStatusCode.OK, await UpdateNote("Offline"));
        Assert.Equal(HttpStatusCode.OK, await UpdateNote("Offline"));
        Assert.True((await GetAsync()).GetProperty("annotationsHeld").GetBoolean());
        var conflict = Assert.Single((await ViewAsync()).Reviews!);
        Assert.Equal("Kobo", conflict.Reader);
        Assert.Equal("Offline", conflict.ReaderNote);
        Assert.Equal("Library edit", conflict.LibraryNote);
        Assert.False(await notebook.DecideAsync(profile, asset, item.Id,
            new("kobo", single.Revision, conflict.Receipt, conflict.Version), default));
        Assert.True(await notebook.DecideAsync(profile, asset, item.Id,
            new("kobo", conflict.Revision, conflict.Receipt, conflict.Version), default));
        Assert.Equal("Offline", Assert.Single((await ViewAsync()).Items).Details.Note);
        Assert.Equal(HttpStatusCode.BadRequest, await Put(new { marks, remove.deleted }));
        Assert.Equal(HttpStatusCode.Conflict, await Put(new { acknowledged = "stale" }));
        if (deletions)
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, await Put(new { deleted = new[] { "unknown" } }));
            var edited = Assert.Single((await ViewAsync()).Items);
            Assert.Equal(NotebookWriteStatus.Saved, await notebook.EditAsync(profile, asset, edited.Id,
                new(edited.Origin, edited.Revision, edited.Details with { Note = "Do not lose" }), default));
            Assert.Equal(HttpStatusCode.OK, await Put(remove));
            var missing = Assert.Single((await ViewAsync()).Reviews!);
            Assert.True(missing.ReaderDeleted);
            Assert.Equal("Do not lose", missing.LibraryNote);
            Assert.True(await notebook.DecideAsync(profile, asset, item.Id,
                new("library", missing.Revision, missing.Receipt, missing.Version), default));
            var restored = await GetAsync();
            Assert.False(restored.GetProperty("annotationsHeld").GetBoolean());
            Assert.Equal("Do not lose", restored.GetProperty("notes")[0].GetProperty("mark").GetProperty("note").GetString());
            Assert.Equal(HttpStatusCode.OK, await Put(new { acknowledged = restored.GetProperty("annotationRevision").GetString() }));
            Assert.Equal(HttpStatusCode.OK, await Put(remove));
            Assert.Equal(HttpStatusCode.OK, await Put(remove));
            Assert.Empty((await ViewAsync()).Items);
            Assert.Equal(HttpStatusCode.OK, await UpdateNote("Recreated"));
            var recreated = Assert.Single((await ViewAsync()).Reviews!);
            Assert.True(recreated.LibraryDeleted);
            Assert.True(await notebook.DecideAsync(profile, asset, item.Id,
                new("kobo", recreated.Revision, recreated.Receipt, recreated.Version), default));
            var recovered = Assert.Single((await ViewAsync()).Items);
            Assert.Equal("Recreated", recovered.Details.Note);
            Assert.True(await notebook.DecideAsync(profile, asset, item.Id, new("delete", recovered.Revision), default));
            var empty = await GetAsync();
            Assert.True(empty.GetProperty("hasRemovals").GetBoolean());
            Assert.Empty(empty.GetProperty("notes").EnumerateArray());
            Assert.Equal(HttpStatusCode.OK, await Put(new { acknowledged = empty.GetProperty("annotationRevision").GetString() }));
            Assert.False((await GetAsync()).GetProperty("hasRemovals").GetBoolean());
        }
        else
        {
            Assert.Equal(HttpStatusCode.BadRequest, await Put(remove));
            Assert.Single((await ViewAsync()).Items);
        }
        var orphan = marks[0] with { id = "unknown", text = "Other text" };
        Assert.Equal(HttpStatusCode.OK, await Put(new { marks = new[] { orphan } }));
        Assert.Contains(new NotebookRepository(_database).List(profile, default),
            note => note.Original.Excerpt == "Other text" && note.Placement == null);
        var reader = new ReaderHighlightRepository(_database);
        async Task<Guid> AddNative(string quote, string spine)
        {
            var id = Guid.NewGuid();
            await reader.InsertAsync(new MediaEngine.Domain.Entities.ReaderHighlight
            {
                Id = id,
                UserId = profile.ToString("D"),
                AssetId = asset,
                CfiRange = $"epubcfi(/6/2[{spine}]!/4/2,/1:0,/1:7)",
                SelectedText = quote,
                NoteText = "Attached",
                EndOffset = 7,
                CreatedAt = DateTime.UtcNow,
            });
            return id;
        }

        var native = await AddNative("Morning", "s0");
        await AddNative("Morning", "s1");
        await AddNative("Changed", "s0");
        var sent = await GetAsync();
        var projected = sent.GetProperty("notes").EnumerateArray().Select(n => n.GetProperty("mark"))
            .Where(m => m.GetProperty("note").GetString() == "Attached").ToArray();
        Assert.Equal(highlights ? 1 : 0, projected.Length);
        if (highlights)
        {
            var mark = Assert.Single(projected);
            var key = mark.GetProperty("id").GetString()!;
            Assert.NotEqual(native.ToString("D"), key);
            Assert.Equal("OEBPS/s0.xhtml", mark.GetProperty("file").GetString());
            Assert.Equal("kobo.1.1", mark.GetProperty("start").GetString());
            Assert.Equal(7, mark.GetProperty("endChar").GetInt32());
            Assert.Equal(HttpStatusCode.OK, await Put(new { acknowledged = sent.GetProperty("annotationRevision").GetString() }));
            var echo = marks[0] with { id = key, file = "OEBPS/s0.xhtml", text = "Morning", note = "Updated on Kobo" };
            Assert.Equal(HttpStatusCode.OK, await Put(new { marks = new[] { echo } }));
            var changed = Assert.Single((await ViewAsync()).Items, i => i.Details.Note == "Updated on Kobo");
            Assert.Equal(native, changed.Id);
            Assert.Equal("highlight", changed.Origin);
            await reader.DeleteAsync(native);
            var after = await GetAsync();
            Assert.Equal(deletions, after.GetProperty("hasRemovals").GetBoolean());
            Assert.Equal(!deletions, after.GetProperty("annotationsHeld").GetBoolean());
        }

        var states = new UserStateRepository(_database);
        var saved = (await states.GetAsync(profile, asset))!;
        Assert.Equal("epubcfi(/6/4!/4/2/1:0)", saved.ExtendedProperties["cfi"]);
        saved.ExtendedProperties = new() { ["cfi"] = "epubcfi(/6/2[s0]!/4/2/1:3)" };
        saved.ProgressPct = 15;
        await states.SaveAsync(saved);
        using var rewind = JsonDocument.Parse(await client.GetStringAsync(exchange));
        Assert.Equal("s0.xhtml", rewind.RootElement.GetProperty("position").GetProperty("chapter").GetString());
        Assert.Equal(HttpStatusCode.OK, await Put(new { chapter = "s1.xhtml", span = "kobo.1.1", percent = 60 }));
        Assert.Equal(15, (await states.GetAsync(profile, asset))!.ProgressPct);
        client.DefaultRequestHeaders.Authorization = Basic("tuvima", other.Password);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(exchange)).StatusCode);
        client.DefaultRequestHeaders.Authorization = Basic("tuvima", paired.Password);
        await File.AppendAllTextAsync(path, "changed");
        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync(exchange)).StatusCode);
    }

    private static MemoryStream HighlightEdition(params string[] paragraphs) => EditionIn("", paragraphs);

    private static MemoryStream EditionIn(string language, params string[] paragraphs)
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
        Write("content.opf", $"<package><metadata><dc:language xmlns:dc='http://purl.org/dc/elements/1.1/'>{language}</dc:language></metadata><manifest>{manifest}</manifest><spine>{spine}</spine></package>");
        return file;
    }

    [Fact]
    public void ImportedExcerptRequiresUniqueCompleteWordsAcrossVisibleParagraphs()
    {
        const string first = "Lanterns lit the harbour";
        const string last = "while fishing boats returned at dusk.";
        const string quote = first + " " + last;
        const string body = first + "</p><p><em>" + last + "</em>";
        using var book = HighlightEdition(body);
        var hit = KoReaderEpubPoint.FindExcerpt(book, quote, default);
        Assert.Equal($"epubcfi(/6/2!/4,/2/1:0,/4/2/1:{last.Length})", hit?.Locator);
        Assert.Equal(first + "\n" + last, hit?.ChangedText);
        using var repeated = HighlightEdition(body, quote);
        Assert.Null(KoReaderEpubPoint.FindExcerpt(repeated, quote, default));
        Assert.Null(KoReaderEpubPoint.FindExcerpt(book, first, default));
        Assert.Null(KoReaderEpubPoint.FindExcerpt(book, quote.Replace("fishing", "larger", StringComparison.Ordinal), default));
    }

    [Fact]
    public void MultiParagraphHighlightCanSplitAndJoinButNeverSkipHiddenContent()
    {
        const string intro = "At dawn we saw ";
        const string a = "lanterns along the rocky shoreline.";
        const string b = "Fishing boats were returning home";
        const string tail = " before the fog arrived.";
        using var split = HighlightEdition(intro + a + "</p><p>" + b + tail);
        using var joined = HighlightEdition("Preface", intro + a + " " + b + tail);
        var range = $"epubcfi(/6/2!/4,/2/1:{intro.Length},/4/1:{b.Length})";
        var single = $"epubcfi(/6/4!/4/2,/1:{intro.Length},/1:{intro.Length + a.Length + 1 + b.Length})";
        var match = NotebookEquivalent.Locate(joined, split, single, default);
        Assert.Equal(range, match?.Locator);
        Assert.Equal(a + "\n" + b, match?.ChangedText);
        Assert.Equal(single, NotebookEquivalent.Locate(split, joined, range, default)?.Locator);
        var request = new LensRequest(Guid.NewGuid(), Locator: $"epubcfi(/6/2!/4/4/1:{b.Length})");
        Assert.True(PrivateWorldService.Reached(new("text", 0, range), request));
        Assert.False(PrivateWorldService.Reached(new("text", 0, range),
            request with { Locator = $"epubcfi(/6/2!/4/4/1:{b.Length - 1})" }));
        using var hidden = HighlightEdition(intro + a + "</p><p hidden='hidden'>Secret</p><p>" + b + tail);
        Assert.Null(NotebookEquivalent.Locate(joined, hidden, single, default));
        using var separate = HighlightEdition(intro + a, b + tail);
        var cross = $"epubcfi(/6,/2!/4/2/1:{intro.Length},/4!/4/2/1:{b.Length})";
        Assert.Equal(cross, NotebookEquivalent.Locate(joined, separate, single, default)?.Locator);
        Assert.Equal(single, NotebookEquivalent.Locate(separate, joined, cross, default)?.Locator);
        Assert.Equal(cross, KoReaderEpubPoint.FindExcerpt(separate, a + " " + b, default)?.Locator);
        Assert.False(PrivateWorldService.Reached(new("text", 0, cross), request));
        Assert.False(PrivateWorldService.Reached(new("text", 0, cross),
            request with { Locator = $"epubcfi(/6/4!/4/2/1:{b.Length - 1})" }));
        Assert.True(PrivateWorldService.Reached(new("text", 0, cross),
            request with { Locator = $"epubcfi(/6/4!/4/2/1:{b.Length})" }));
        using var blocked = HighlightEdition(intro + a, "<span hidden='hidden'>Secret</span>", b + tail);
        Assert.Null(NotebookEquivalent.Locate(joined, blocked, single, default));
    }

    [Fact]
    public void HeavyRewriteRequiresDetailsSpreadAcrossBothChaptersInOrder()
    {
        const string before = "Beyond the harbour wall ";
        const string after = " before the tide turned.";
        const string source = "Captain Tobias lifted a lantern above his shoulders and called towards the lighthouse near Brighton";
        const string first = "Young Tobias raised one lantern high";
        const string last = "then shouted for help from lighthouse keepers outside Brighton";
        using var original = HighlightEdition(before + source + after);
        using var revised = HighlightEdition(before + first, last + after);
        var cfi = $"epubcfi(/6/2!/4/2,/1:{before.Length},/1:{before.Length + source.Length})";
        var cross = $"epubcfi(/6,/2!/4/2/1:{before.Length},/4!/4/2/1:{last.Length})";
        var match = NotebookEquivalent.Locate(original, revised, cfi, default);
        Assert.Equal(cross, match?.Locator);
        Assert.Equal(first + "\n" + last, match?.ChangedText);
        Assert.Equal(cfi, NotebookEquivalent.Locate(revised, original, cross, default)?.Locator);
        using var reordered = HighlightEdition(before + last, first + after);
        Assert.Null(NotebookEquivalent.Locate(original, reordered, cfi, default));
        using var clustered = HighlightEdition(before + "Tobias lantern lighthouse Brighton. Everyone went away without further discussion" + after);
        Assert.Null(NotebookEquivalent.Locate(original, clustered, cfi, default));
        using var duplicate = HighlightEdition(before + first, last + after, before + first, last + after);
        Assert.Null(NotebookEquivalent.Locate(original, duplicate, cfi, default));
    }

    [Fact]
    public void NotebookTranslationKeepsWrappedLinesAndStopsAtRepeatedNames()
    {
        const string fr = "Le Dr. Émile Laurent rejoint\nClara Moreau et Gabriel Lambert au festival.";
        const string en = "During the festival Dr. Emile Laurent joined Clara Moreau and Gabriel Lambert.";
        const string extra = " Clara Moreau spoke next.";
        using var original = EditionIn("fr", fr);
        using var target = EditionIn("en", en + extra);
        var from = $"epubcfi(/6/2!/4/2,/1:0,/1:{fr.Length})";
        var to = $"epubcfi(/6/2!/4/2,/1:0,/1:{en.Length})";
        var match = NotebookEquivalent.Locate(original, target, from, default);
        Assert.Equal(to, match?.Locator);
        Assert.Equal(en, match?.ChangedText);
        Assert.Equal(from, NotebookEquivalent.Locate(target, original, to, default)?.Locator);
        using var reversed = EditionIn("en", en.Replace("Clara Moreau", "Moreau Clara", StringComparison.Ordinal));
        using var repeated = EditionIn("en", en, en);
        using var conflict = EditionIn("en", en.Replace("festival", "festival 1975", StringComparison.Ordinal));
        Assert.Null(NotebookEquivalent.Locate(original, reversed, from, default));
        Assert.Null(NotebookEquivalent.Locate(original, repeated, from, default));
        Assert.Null(NotebookEquivalent.Locate(original, conflict, from, default));
    }

    [Fact]
    public void NotebookTranslationAllowsAJoinedSentenceOnlyWithEvidenceOnBothSides()
    {
        const string fr = "Le train longe Valencia et Alicante. Il continue vers Tarragona et Barcelona.";
        const string en = "The train passes Valencia and Alicante before going to Tarragona and Barcelona.";
        using var source = EditionIn("fr", fr);
        using var target = EditionIn("en", en);
        var from = $"epubcfi(/6/2!/4/2,/1:0,/1:{fr.Length})";
        var to = $"epubcfi(/6/2!/4/2,/1:0,/1:{en.Length})";
        Assert.Equal(to, NotebookEquivalent.Locate(source, target, from, default)?.Locator);
        Assert.Equal(from, NotebookEquivalent.Locate(target, source, to, default)?.Locator);
        using var extra = EditionIn("en", "A distant mountain appeared; " + en);
        Assert.Null(NotebookEquivalent.Locate(source, extra, from, default));
        const string additional = " Une autre phrase.";
        using var partial = EditionIn("fr", fr + additional);
        Assert.Null(NotebookEquivalent.Locate(partial, target, $"epubcfi(/6/2!/4/2,/1:0,/1:{fr.Length + additional.Length})", default));
    }

    [Theory]
    [InlineData("en", "First light. One mariner rescued some kid near his vessel off that beacon.")]
    [InlineData("es-MX", "El marinero salvó al niño del barco junto al faro al amanecer.")]
    [InlineData("fra", "À l’aube le marin a sauvé l’enfant du navire près du phare.")]
    [InlineData("de", "Bei Sonnenaufgang rettete der Seemann das Kind vom Schiff am Leuchtturm.")]
    [InlineData("it", "All’alba il marinaio salvò il bambino dalla nave vicino al faro.")]
    [InlineData("pt", "Ao amanhecer o marinheiro salvou a criança do navio junto ao farol.")]
    public void NotebookSceneFindsRewordedOrTranslatedSentencesInBothDirections(string language, string replacement)
    {
        const string source = "At dawn the sailor saved a child from the ship beside the lighthouse.";
        const string intro = "A new beginning. ";
        using var original = EditionIn("en", source);
        using var alternate = EditionIn(language, intro + replacement + " More follows.");
        var from = $"epubcfi(/6/2!/4/2,/1:0,/1:{source.Length})";
        var to = $"epubcfi(/6/2!/4/2,/1:{intro.Length},/1:{intro.Length + replacement.Length})";
        var match = NotebookEquivalent.Locate(original, alternate, from, default);
        Assert.Equal(to, match?.Locator);
        Assert.Equal(replacement, match?.ChangedText);
        Assert.Equal(from, NotebookEquivalent.Locate(alternate, original, to, default)?.Locator);
        Assert.Null(KoReaderEpubPoint.FindExcerpt(alternate, source, default));
    }

    [Fact]
    public void NotebookSceneUsesInlineLanguageAndPreservesTranslatedChapterBoundaries()
    {
        const string source = "Por la mañana en la estación 12 la madre leyó la carta.";
        const string opening = "Le matin à la gare";
        const string closing = "la mère a lu la lettre";
        using var original = EditionIn("es", source);
        using var alternate = EditionIn("de", $"<span xml:lang='fr'>{opening}</span>",
            $"<span lang='fr'>12 {closing}.</span>");
        var from = $"epubcfi(/6/2!/4/2,/1:0,/1:{source.Length})";
        var to = $"epubcfi(/6,/2!/4/2/2/1:0,/4!/4/2/2/1:{closing.Length + 4})";
        var match = NotebookEquivalent.Locate(original, alternate, from, default);
        Assert.Equal(to, match?.Locator);
        Assert.Equal(opening + "\n12 " + closing + ".", match?.ChangedText);
        Assert.Equal(from, NotebookEquivalent.Locate(alternate, original, to, default)?.Locator);
        using var changed = EditionIn("fr", opening + " 37 " + closing + ".");
        Assert.Null(NotebookEquivalent.Locate(original, changed, from, default));
    }

    [Theory]
    [InlineData("es", "ceramista", "abrillanta", "porcelana")]
    [InlineData("en", "potter", "buffs", "chinaware")]
    public void NotebookSceneLearnsOnlyUniqueTermsFromIndependentPassages(string language, string artist,
        string action, string material)
    {
        static string Examples(string who, string verb, string what) =>
            $"At Avalon 41 {who}. At Brighton 42 {who} {verb}. At Camden 43 {who} {what}. " +
            $"At Dundee 44 {verb}. At Exeter 45 {verb} {what}. At Falmouth 46 {what}. ";
        const string text = "The ceramicist burnishes the porcelain.";
        var replacement = language == "es" ? $"El {artist} {action} la {material}." : $"Our {artist} {action} exquisite {material}.";
        var a = Examples("ceramicist", "burnishes", "porcelain");
        var b = Examples(artist, action, material);
        using var original = EditionIn("en", a + text);
        using var translated = EditionIn(language, replacement + " " + b);
        var from = $"epubcfi(/6/2!/4/2,/1:{a.Length},/1:{a.Length + text.Length})";
        var to = $"epubcfi(/6/2!/4/2,/1:0,/1:{replacement.Length})";
        var match = NotebookEquivalent.Locate(original, translated, from, default);
        Assert.Equal(to, match?.Locator);
        Assert.Equal(replacement, match?.ChangedText);
        Assert.Equal(from, NotebookEquivalent.Locate(translated, original, to, default)?.Locator);

        using var repeated = EditionIn(language, b + replacement + " " + replacement);
        using var tie = EditionIn(language, Examples(artist + " assistant", action, material) + replacement);
        using var negated = EditionIn(language, b + "No " + replacement);
        using var reversed = EditionIn(language, b + $"{material} {action} {artist}.");
        using var sparse = EditionIn(language, replacement);
        // The only candidate is itself one of the six reference sentences.
        static string Circular(string who, string verb, string what, string extra) =>
            $"At Avalon Grove {extra}{who} {verb} {what}. At Brighton Pier {who} {verb}. At Camden Market {who} {what}. " +
            $"At Dundee Park {verb}. At Exeter Hall {what}. At Falmouth Square crowds gathered.";
        using var reference = EditionIn("en", text + " " + Circular("ceramicist", "burnishes", "porcelain", "found "));
        using var self = EditionIn(language, Circular(artist, action, material, ""));
        Assert.Null(NotebookEquivalent.Locate(reference, self, $"epubcfi(/6/2!/4/2,/1:0,/1:{text.Length})", default));
        Assert.Null(NotebookEquivalent.Locate(original, repeated, from, default));
        Assert.Null(NotebookEquivalent.Locate(original, tie, from, default));
        Assert.Null(NotebookEquivalent.Locate(original, negated, from, default));
        Assert.Null(NotebookEquivalent.Locate(original, reversed, from, default));
        Assert.Null(NotebookEquivalent.Locate(original, sparse, from, default));
    }

    [Fact]
    public void NotebookSceneRecognizesDistinctiveNamesAndNumbersAcrossTwoChapters()
    {
        const string text = "In Zürich Marisol consulted Nestor about manuscript 1842.";
        const string opening = "En Zürich Marisol habló";
        const string closing = "con Nestor sobre el manuscrito 1842.";
        using var original = EditionIn("en", text);
        using var translated = EditionIn("es", opening, closing);
        var from = $"epubcfi(/6/2!/4/2,/1:0,/1:{text.Length})";
        var to = $"epubcfi(/6,/2!/4/2/1:0,/4!/4/2/1:{closing.Length})";
        var match = NotebookEquivalent.Locate(original, translated, from, default);
        Assert.Equal(to, match?.Locator);
        Assert.Equal(opening + "\n" + closing, match?.ChangedText);
        Assert.Equal(from, NotebookEquivalent.Locate(translated, original, to, default)?.Locator);
        using var reordered = EditionIn("es", "En Zürich Nestor habló con Marisol sobre el manuscrito 1842.");
        using var changed = EditionIn("es", opening, "con Nestor sobre el manuscrito 1843.");
        Assert.Null(NotebookEquivalent.Locate(original, reordered, from, default));
        Assert.Null(NotebookEquivalent.Locate(original, changed, from, default));
    }

    [Fact]
    public void NotebookSceneRefusesConflictsAmbiguityAndPartialSelections()
    {
        const string source = "At dawn the sailor saved a child from the ship beside the lighthouse.";
        const string translated = "Al amanecer el marinero salvó al niño del barco junto al faro.";
        using var original = EditionIn("en", source);
        var from = $"epubcfi(/6/2!/4/2,/1:0,/1:{source.Length})";
        using var alternate = EditionIn("es", translated);
        using var duplicate = EditionIn("es", translated, translated);
        using var repeated = EditionIn("en", source, "At sunrise a mariner rescued the kid off the vessel near the beacon.");
        using var negated = EditionIn("es", translated.Replace("salvó", "no salvó", StringComparison.Ordinal));
        using var changed = EditionIn("es", translated.Replace("salvó", "capturó", StringComparison.Ordinal));
        using var wrong = EditionIn("fr", translated);
        using var swapped = EditionIn("es", "Al amanecer el niño salvó al marinero del barco junto al faro.");
        Assert.Null(NotebookEquivalent.Locate(original, swapped, from, default));
        Assert.Null(NotebookEquivalent.Locate(original, duplicate, from, default));
        Assert.Null(NotebookEquivalent.Locate(repeated, alternate, from, default));
        Assert.Null(NotebookEquivalent.Locate(original, negated, from, default));
        Assert.Null(NotebookEquivalent.Locate(original, changed, from, default));
        Assert.Null(NotebookEquivalent.Locate(original, wrong, from, default));
        Assert.Null(NotebookEquivalent.Locate(original, alternate, $"epubcfi(/6/2!/4/2,/1:3,/1:{source.Length})", default));
    }

    [Fact]
    public void NotebookRewritesNeedTwoBoundariesAndIndependentOrderedEvidence()
    {
        const string intro = "As the storm cleared ";
        const string tail = " across the western bay.";
        const string source = "Mira carried the silver lantern along the harbour wall and waved to the rescue crew";
        const string first = "She lifted the silver lantern beside the harbour wall";
        const string last = "then signalled the rescue team";
        var location = $"epubcfi(/6/2!/4/2,/1:{intro.Length},/1:{intro.Length + source.Length})";
        using var original = HighlightEdition(intro + source + tail);
        var rewrite = intro + first + "</p><p><em>" + last + "</em>" + tail;
        using var revised = HighlightEdition(rewrite);
        var result = NotebookEquivalent.Locate(original, revised, location, default);
        Assert.Equal(first + "\n" + last, result?.ChangedText);
        Assert.Equal($"epubcfi(/6/2!/4,/2/1:{intro.Length},/4/2/1:{last.Length})", result?.Locator);
        Assert.Equal(location, NotebookEquivalent.Locate(revised, original, result!.Locator, default)?.Locator);
        using var twice = HighlightEdition(rewrite, rewrite);
        Assert.Null(NotebookEquivalent.Locate(original, twice, location, default));
        using var unrelated = HighlightEdition(intro + "a dozen people watched the sunset and nobody spoke again" + tail);
        Assert.Null(NotebookEquivalent.Locate(original, unrelated, location, default));
        using var missingEnd = HighlightEdition(intro + first + " " + last + " outside.");
        Assert.Null(NotebookEquivalent.Locate(original, missingEnd, location, default));
    }

    [Fact]
    public void NotebookMovesOnlyUniqueUnchangedChaptersAndPreservesBothEndpoints()
    {
        const string chapter = "The ship entered the harbour at dawn.";
        using var original = HighlightEdition(chapter);
        using var moved = HighlightEdition("A <em>new</em> preface", chapter);
        using var duplicate = HighlightEdition("Preface", chapter, chapter);
        using var altered = HighlightEdition("Preface", chapter + " Another sentence.");
        const string range = "epubcfi(/6/2[s0]!/4/2,/1:4,/1:8)";
        Assert.Equal("epubcfi(/6/4!/4/2,/1:4,/1:8)", NotebookEquivalent.Equivalent(original, moved, range, default));
        Assert.Equal("epubcfi(/6/2!/4/2/1:5)", NotebookEquivalent.Equivalent(moved, original, "epubcfi(/6/4!/4/2/1:5)", default));
        Assert.Null(NotebookEquivalent.Equivalent(original, duplicate, range, default));
        Assert.Null(NotebookEquivalent.Equivalent(duplicate, original, "epubcfi(/6/4!/4/2/1:5)", default));
        Assert.Null(NotebookEquivalent.Locate(original, altered, range, default));

        using var formatted = HighlightEdition("A new foreword", "The <em>sh</em>ip entered the harbour at dawn.");
        const string split = "epubcfi(/6/4!/4/2,/2/1:0,/3:2)";
        var relocated = NotebookEquivalent.Locate(original, formatted, range, default);
        Assert.Equal(split, relocated?.Locator);
        Assert.Null(relocated?.ChangedText);
        Assert.Equal("epubcfi(/6/2!/4/2,/1:4,/1:8)", NotebookEquivalent.Locate(formatted, original, split, default)?.Locator);

        const string quote = "the lantern beside the shattered window";
        const string before = "At sunrise Mira found ";
        const string after = " under a painted arch.";
        using var first = HighlightEdition(before + quote + after);
        var selected = $"epubcfi(/6/2!/4/2,/1:{before.Length},/1:{before.Length + quote.Length})";
        const string replacement = "the lantern beside the broken window";
        using var revised = HighlightEdition("Yesterday. " + before + "<i>" + replacement + "</i>" + after);
        var result = NotebookEquivalent.Locate(first, revised, selected, default);
        Assert.Equal(replacement, result?.ChangedText);
        Assert.Equal($"epubcfi(/6/2!/4/2/2,/1:0,/1:{replacement.Length})", result?.Locator);
        using var repeated = HighlightEdition(before + replacement + after, before + replacement + after);
        Assert.Null(NotebookEquivalent.Locate(first, repeated, selected, default));
        using var unrelated = HighlightEdition("Someone reported " + replacement + " on the shore.");
        Assert.Null(NotebookEquivalent.Locate(first, unrelated, selected, default));
        using var hidden = HighlightEdition(before + "<span hidden='hidden'>" + quote + "</span>" + after);
        Assert.Null(NotebookEquivalent.Locate(first, hidden, selected, default));
        using var omitted = HighlightEdition(before + "nothing" + after);
        Assert.Null(NotebookEquivalent.Locate(first, omitted, selected, default));
    }

    [Fact]
    public async Task KoReader_UsesSparseBinarySamples()
    {
        using var file = new MemoryStream(Enumerable.Range(0, 7000).Select(n => (byte)(n % 251)).ToArray());
        Assert.Equal("5b0d78ea442dac69d258c776cc8d0155", await KoReaderHttpHandler.DocumentAsync(file, default));
    }

    [Fact]
    public void Readest_MapsIndexedRunsAndBlockStartsWithoutGuessing()
    {
        using var file = new MemoryStream();
        file.Write(EpubBuilder.Create("Book", "Author", "0000000000000", 2026, "Example"));
        file.Position = 0;
        using (var archive = new ZipArchive(file, ZipArchiveMode.Update, leaveOpen: true))
        {
            archive.GetEntry("OEBPS/chapter1.xhtml")!.Delete();
            using var writer = new StreamWriter(archive.CreateEntry("OEBPS/chapter1.xhtml").Open());
            writer.Write("""<html xmlns="http://www.w3.org/1999/xhtml"><head/><body><p>Before <em>here</em> after</p></body></html>""");
        }
        const string path = "/body/DocFragment/body/p";
        const string after = "epubcfi(/6/2!/4/2/3:4)";
        Assert.Equal(after, KoReaderEpubPoint.Exchange(file, path + "/text()[2].4", true)?.Cfi);
        Assert.Equal(path + "/text()[2].4", KoReaderEpubPoint.Exchange(file, after, false)?.XPointer);
        Assert.Equal("epubcfi(/6/2!/4/2/1:0)", KoReaderEpubPoint.Exchange(file, path, true)?.Cfi);
        Assert.Equal("epubcfi(/6/2!/4/2/2/1:2)", KoReaderEpubPoint.Exchange(file, path + "/em/text().2", true)?.Cfi);
        Assert.Null(KoReaderEpubPoint.Exchange(file, path + "/text().2", true));
        Assert.Null(KoReaderEpubPoint.Exchange(file, path + "/text()[3].0", true));
        Assert.Null(KoReaderEpubPoint.Map(file, after, false));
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
    [InlineData(".epub", "/body[1]/DocFragment[1]/body[1]/p[2]/text()[1].3", "epubcfi(/6/2!/4/6/1:3)", "epubcfi(/6/2!/4/4/1:1)", "/body/DocFragment/body/p[1]/text().1")]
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
