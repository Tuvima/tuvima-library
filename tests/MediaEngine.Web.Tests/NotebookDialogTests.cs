using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bunit;
using MediaEngine.Contracts.Reading;
using MediaEngine.Web.Components.Reader;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

public sealed class NotebookDialogTests : AsyncBunitContext
{
    [Fact]
    public void ForeignPositionsStayUnplacedAndIdenticalRowsRemainDistinctAcrossRetries()
    {
        const string json = """
            {"documents":[{"title":"Letters","entries":[
              {"text":"Again","note":"Compare","page":5,"pos0":"xpoint"},
              {"text":"Again","note":"Compare","page":5,"pos0":"xpoint"}
            ]}]}
            """;
        var items = NotebookImport.Parse(json);
        Assert.Equal(2, items.Length);
        Assert.NotEqual(items[0].ExternalId, items[1].ExternalId);
        Assert.Equal(items, NotebookImport.Parse(json));
        Assert.All(items, item =>
        {
            Assert.Null(item.Position);
            Assert.Equal("Letters", item.Label);
            Assert.Equal("KOReader", item.Source);
            Assert.Equal("Compare", item.Details?.Note);
            Assert.Contains("xpoint", item.Reference);
        });
        Assert.Throws<JsonException>(() => NotebookImport.Parse("""{"documents":[{},{}]}"""));
    }

    [Fact]
    public void KoboImportsKeepTheNativeLocatorAndVersionWithoutMovingProgress()
    {
        var key = new string('a', 64);
        var entry = new { id = key + "." + key, text = "A line", note = "My note", pos0 = "chapter#point", startOffset = 7 };
        var json = JsonSerializer.Serialize(new { format = "tuvima-kobo-1", sha = key, title = "Book", entries = new[] { entry } });
        var item = Assert.Single(NotebookImport.Parse(json));
        Assert.Equal("Kobo", item.Source);
        Assert.Equal(key, item.ContentHash);
        Assert.Equal(entry.id, item.ExternalId);
        Assert.Equal("My note", item.Details?.Note);
        Assert.Contains("chapter#point", item.Reference);
        Assert.Contains("startOffset 7", item.Reference);
        Assert.Null(item.Position);
        Assert.Throws<JsonException>(() => NotebookImport.Parse(json.Replace(entry.id, "unknown", StringComparison.Ordinal)));
        Assert.Throws<JsonException>(() => NotebookImport.Parse(JsonSerializer.Serialize(
            new { format = "tuvima-kobo-1", sha = key, entries = new[] { entry, entry } })));
    }

    [Fact]
    public void ReadestAnnotationFileUsesTheBookTitleAndKeepsForeignRangesUnplaced()
    {
        const string json = """
            {"$format":"readest-annotations","version":1,"book":{"title":"Example"},"annotations":[
             {"type":"annotation","id":"a","text":"Morning","note":"Look again","cfi":"epubcfi(/6/2!/4/2,/1:0,/1:7)"},
             {"type":"ink","id":"b","text":"Skip"}]}
            """;
        var item = Assert.Single(NotebookImport.Parse(json));
        Assert.Equal("Example", item.Label);
        Assert.Equal("Readest", item.Source);
        Assert.Equal("Look again", item.Details?.Note);
        Assert.Null(item.Position);
        Assert.Throws<JsonException>(() => NotebookImport.Parse(json.Replace("version\":1", "version\":2", StringComparison.Ordinal)));
    }

    [Fact]
    public void ReadestReferencesAreEvidenceOnlyAndDeletedEntriesAreExcluded()
    {
        var item = Assert.Single(NotebookImport.Parse("""
            {"booknotes":[{"id":"a","text":"One","cfi":"epubcfi(/6/2!/4/1:1)"},
                          {"id":"b","text":"Two","deletedAt":123}]}
            """));
        Assert.Equal("Readest", item.Source);
        Assert.Null(item.ContentHash);
        Assert.Equal("a", item.ExternalId);
        Assert.Null(item.Position);
        Assert.Contains("epubcfi", item.Reference);
    }

    [Fact]
    public async Task SearchUsesIdentifiedPeopleAndExportUsesOnlyResultsThenSessionReplacementClearsPrivateData()
    {
        var client = new NotebookClient();
        var session = new DashboardSessionAccessor();
        var profile = Guid.NewGuid();
        var account = Guid.NewGuid();
        session.Set("first", account, profile, Guid.NewGuid(), null);
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.SetupModule("./js/app-dialog.js").Mode = JSRuntimeMode.Loose;
        Services.AddLocalization();
        Services.AddLogging();
        Services.AddNativeUiServices();
        Services.AddSingleton<IHttpClientFactory>(client);
        Services.AddScoped<DashboardIdentityClient>();
        Services.AddSingleton(session);

        string? jump = null;
        var cut = Render<NotebookDialog>(p => p.Add(x => x.Asset, client.Asset)
            .Add(x => x.GoCfi, (string value) => { jump = value; }));
        cut.WaitForAssertion(() => Assert.Contains("Private text", cut.Markup));
        Assert.Contains("Other save", cut.Markup);
        await cut.Find("input.app-text-field").InputAsync("author");
        Assert.DoesNotContain("Other save", cut.Markup);
        await cut.Find("[data-notebook-export]").ClickAsync(new());
        Assert.Equal(client.Id, Assert.Single(client.Export!.Ids!));
        Assert.False(client.Export.IncludeExcerpts);
        Assert.Contains("Chapter 1 – Chapter 2", cut.Find("dialog").TextContent);
        await cut.FindAll("button").Single(b => b.TextContent.Trim() == "Go to position").ClickAsync(new());
        Assert.Equal("epubcfi(/6/2!/4/2/1:4)", jump);
        await cut.InvokeAsync(() => session.Set("second", account, profile, Guid.NewGuid(), null));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Private text", cut.Markup));
    }

    [Theory]
    [InlineData("Kobo")]
    [InlineData("Readest")]
    public async Task ReviewShowsBothVersionsAndPostsOnlyTheDisplayedRevision(string reader)
    {
        var client = new NotebookClient { Conflict = true, Reader = reader };
        var session = new DashboardSessionAccessor();
        var profile = Guid.NewGuid();
        var account = Guid.NewGuid();
        session.Set("first", account, profile, Guid.NewGuid(), null);
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.SetupModule("./js/app-dialog.js").Mode = JSRuntimeMode.Loose;
        Services.AddLocalization();
        Services.AddLogging();
        Services.AddNativeUiServices();
        Services.AddSingleton<IHttpClientFactory>(client);
        Services.AddScoped<DashboardIdentityClient>();
        Services.AddSingleton(session);

        var cut = Render<NotebookDialog>(p => p.Add(x => x.Asset, client.Asset));
        cut.WaitForElement("[data-notebook-review]");
        Assert.Contains(reader + " offline", cut.Markup);
        Assert.Contains("Use " + reader + " version", cut.Markup);
        Assert.Contains("Private text", cut.Markup);
        Assert.Contains("Yellow", cut.Markup);
        Assert.Contains("Green", cut.Markup);
        await cut.Find("[data-use-reader]").ClickAsync(new());
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-notebook-review]")));
        Assert.Equal(new NotebookDecision(reader.ToLowerInvariant(), "revision", 12, 3), client.Decision);
        await cut.FindAll("[data-delete-mark]").First().ClickAsync(new());
        Assert.Equal(new NotebookDecision("delete", "revision"), client.Decision);
    }

    private sealed class NotebookClient : HttpMessageHandler, IHttpClientFactory
    {
        public Guid Id { get; } = Guid.NewGuid();
        public Guid Asset { get; } = Guid.NewGuid();
        public bool Conflict { get; init; }
        public string Reader { get; init; } = "Readest";
        public NotebookDecision? Decision { get; private set; }
        public NotebookExport? Export { get; private set; }
        public HttpClient CreateClient(string name) => new(this, false) { BaseAddress = new Uri("https://engine.test/") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get)
            {
                Assert.Equal("/api/v1/notebook", request.RequestUri!.AbsolutePath);
                var work = Guid.NewGuid();
                var item = new NotebookItem(Id, "highlight", Asset, "Example", "Book", work, "v1", "today",
                    new("text"), new("Private text"),
                    new(Asset, "v1", new(Cfi: "epubcfi(/6,/2!/4/2/1:4,/4!/4/2/1:9)")), "revision", ["Author surname"]);
                var other = item with { Id = Guid.NewGuid(), Placement = null, Details = new("Other save"), PeopleAndTopics = [] };
                var view = new NotebookView([item, other], [new(Asset, work, "Example", "v1", "Book")],
                    Conflict && Decision == null ? [new(12, 3, Asset, Id, "Example", "My tablet", "Morning sun.",
                        false, "Private text", "#EAB308", false, Reader + " offline", "#34D399", "revision", Reader)] : []);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(view) };
            }
            if (request.RequestUri!.AbsolutePath == $"/api/v1/notebook/{Asset:D}/{Id:D}/decision")
            {
                Decision = await request.Content!.ReadFromJsonAsync<NotebookDecision>(cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new NotebookResult(1)) };
            }
            Assert.Equal("/api/v1/notebook/export", request.RequestUri!.AbsolutePath);
            Export = await request.Content!.ReadFromJsonAsync<NotebookExport>(cancellationToken);
            var download = new NotebookDownload("test.md", "text/markdown", "sample");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(download) };
        }
    }
}
