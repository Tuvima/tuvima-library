using System.Net;
using System.Text;
using System.Text.Json;
using Bunit;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Web.Components.Details;
using MediaEngine.Web.Components.Editor;
using MediaEngine.Web.Components.Pages;
using MediaEngine.Web.Components.Settings;
using MediaEngine.Web.Models.ViewDTOs;
using MediaEngine.Web.Services.Editing;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Ui;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Web.Tests;

public sealed class ViewDocumentOrganisationUiTests : AsyncBunitContext
{
    private static readonly Guid TaxTag = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid UnusedTag = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");
    private static readonly Guid Acme = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001");
    private static readonly Guid Invoice = Guid.Parse("cccccccc-0000-0000-0000-000000000001");
    private static readonly Guid StatusField = Guid.Parse("dddddddd-0000-0000-0000-000000000001");
    private static readonly Guid AmountField = Guid.Parse("dddddddd-0000-0000-0000-000000000002");

    private static readonly string Catalogue = """
        {"tags":[{"id":"aaaaaaaa-0000-0000-0000-000000000001","name":"Tax","colour":null,"usage_count":3,"can_manage":true},
                 {"id":"aaaaaaaa-0000-0000-0000-000000000002","name":"Unused","colour":null,"usage_count":0,"can_manage":true}],
         "correspondents":[{"id":"bbbbbbbb-0000-0000-0000-000000000001","name":"Acme","colour":null,"usage_count":2,"can_manage":true}],
         "document_types":[{"id":"cccccccc-0000-0000-0000-000000000001","name":"Invoice","usage_count":2,"can_manage":false}],
         "fields":[{"id":"dddddddd-0000-0000-0000-000000000001","name":"Status","kind":"choice","choices":["Open","Closed"],"usage_count":1,"can_manage":true},
                   {"id":"dddddddd-0000-0000-0000-000000000002","name":"Amount","kind":"money","choices":[],"usage_count":1,"can_manage":true}]}
        """;

    private readonly RoutedHandler _handler = new();
    private readonly EngineApiClient _api;

    public ViewDocumentOrganisationUiTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddNativeUiServices();
        var http = new HttpClient(_handler) { BaseAddress = new Uri("http://localhost/") };
        _api = new EngineApiClient(http, NullLogger<EngineApiClient>.Instance);
        Services.AddSingleton<IEngineApiClient>(_api);
    }

    [Fact]
    public void TheFilterRailShowsCountsHidesUnusedNamesAndNarrowsOnEveryChange()
    {
        var state = new ViewDocumentFilterState();
        var changes = 0;
        var cut = Render<ViewDocumentFilterRail>(parameters => parameters
            .Add(rail => rail.Catalogue, JsonSerializer.Deserialize<ViewDocumentCatalogueDto>(Catalogue))
            .Add(rail => rail.State, state)
            .Add(rail => rail.OnChanged, EventCallback.Factory.Create(this, () => changes++)));

        Assert.Equal(3, cut.FindAll("tl-adaptive-filters .browse-multi-select").Count);
        Assert.Contains("Status", cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain(">Amount<", cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Clear all", cut.Markup, StringComparison.Ordinal);
        void Select(int index, string label)
        {
            cut.FindAll(".browse-multi-select__trigger")[index].Click();
            var options = cut.FindAll("[role=menuitemcheckbox]");
            Assert.DoesNotContain(options, row => row.TextContent.Contains("Unused", StringComparison.Ordinal));
            options.Single(row => row.TextContent.Trim() == label).Click();
        }

        Select(0, "Tax (3)");
        Assert.Contains(TaxTag, state.TagIds);
        Select(1, "Acme (2)");
        Assert.Equal(Acme, state.CorrespondentId);
        Select(2, "Invoice (2)");
        Assert.Equal(Invoice, state.DocumentTypeId);
        cut.Find("select[aria-label='Filter by Status']").Change("Open");
        Assert.Equal("Open", state.Fields[StatusField]);
        cut.Find("select[aria-label='Document date range']").Change("custom");
        cut.Find("input[aria-label='Documents dated from']").Change("2026-01-15");
        cut.Find("input[aria-label='Documents dated up to']").Change("2026-02-01");
        Assert.Equal((new DateOnly(2026, 1, 15), new DateOnly(2026, 2, 1)), (state.DateFrom, state.DateTo));
        Assert.Equal(7, changes);

        var filter = state.ToDto()!;
        Assert.Equal([TaxTag], filter.TagIds);
        Assert.Equal(Acme, filter.CorrespondentId);
        Assert.Equal("Open", Assert.Single(filter.Fields!).Value);

        cut.Find(".app-active-filter-summary__chip").Click();
        Assert.Empty(state.TagIds);
        Assert.Equal(Acme, state.CorrespondentId);
        cut.Find("button.app-active-filter-summary__clear").Click();
        Assert.False(state.IsActive);
        Assert.Null(state.ToDto());
        Assert.Equal(9, changes);
    }

    [Fact]
    public void ASelectedNameStaysListedEvenWhenNothingUsesItAnymore()
    {
        var state = new ViewDocumentFilterState();
        state.TagIds.Add(UnusedTag);
        var cut = Render<ViewDocumentFilterRail>(parameters => parameters
            .Add(rail => rail.Catalogue, JsonSerializer.Deserialize<ViewDocumentCatalogueDto>(Catalogue))
            .Add(rail => rail.State, state));

        Assert.Contains("Unused (0)", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void TheEditorOffersEveryDetailAndStagesThemWithoutSavingAnything()
    {
        _handler.Set("GET", "/view/catalogue", Catalogue);
        var stage = new ViewEditStage([Document()]);
        var cut = Render<ViewEditDetailsPanel>(parameters => parameters.Add(panel => panel.Stage, stage));

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("select[aria-label='Status']")));
        cut.Find("input[type=date]").Input("2026-03-01");
        cut.Find("textarea").Input("Pay by April");
        cut.Find("input[aria-label='Tag to add']").Input("Utilities");
        cut.Find("form.app-tag-input").Submit();
        cut.Find("select[aria-label='Status']").Change("Open");
        cut.Find("input[aria-label='Amount amount']").Input("120.50");
        cut.Find("input[aria-label='Amount currency']").Input("eur");
        var comboboxes = cut.FindAll("input.app-autocomplete[role=combobox]");
        comboboxes[0].Input("City Water");
        comboboxes[1].Input("Bill");

        // Typing only stages: nothing reached the Engine, and the footer's count would say how many changes are waiting.
        Assert.Null(_handler.LastBody("PUT", "/view/items/{id}/document-details"));
        Assert.Null(_handler.LastBody("POST", "/view/items/edit"));
        var request = stage.ToRequest();
        var document = request.Document!;
        Assert.Equal(new DateOnly(2026, 3, 1), document.DocumentDate);
        Assert.Equal("City Water", document.Correspondent);
        Assert.Equal("Bill", document.DocumentType);
        Assert.Equal("Pay by April", document.Notes);
        Assert.Contains("Utilities", request.TagsAdd!);
        var money = Assert.Single(document.FieldValues!, value => value.FieldId == AmountField);
        Assert.Equal(120.5, money.NumberValue);
        Assert.Equal("EUR", money.TextValue);
        Assert.Equal("Open", Assert.Single(document.FieldValues!, value => value.FieldId == StatusField).TextValue);
        Assert.True(stage.ChangeCount >= 6);
    }

    [Fact]
    public void WhenCustomFieldsCouldNotBeLoadedNothingAboutThemIsStaged()
    {
        _handler.Set("GET", "/view/catalogue", "not json", HttpStatusCode.InternalServerError);
        var stage = new ViewEditStage([Document()]);
        var cut = Render<ViewEditDetailsPanel>(parameters => parameters.Add(panel => panel.Stage, stage));

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("input[type=date]")));
        Assert.Empty(cut.FindAll("select[aria-label='Status']"));
        Assert.Equal(0, stage.ChangeCount);
        Assert.Null(stage.ToRequest().Document);
    }

    [Fact]
    public void ABadNumberIsExplainedBesideItsFieldAndIsNeverStaged()
    {
        _handler.Set("GET", "/view/catalogue", Catalogue);
        var stage = new ViewEditStage([Document()]);
        var cut = Render<ViewEditDetailsPanel>(parameters => parameters.Add(panel => panel.Stage, stage));

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("input[aria-label='Amount amount']")));
        cut.Find("input[aria-label='Amount amount']").Input("abc");

        cut.WaitForAssertion(() => Assert.Contains("as a number", cut.Markup, StringComparison.Ordinal));
        Assert.False(stage.IsCustomFieldStaged(AmountField));
        Assert.Equal(0, stage.ChangeCount);
    }

    [Fact]
    public void AGroupOfDocumentsOffersOnlyWhatTheyShare()
    {
        _handler.Set("GET", "/view/catalogue", Catalogue);
        var stage = new ViewEditStage([Document(), Document() with { Id = Guid.NewGuid() }]);
        var cut = Render<ViewEditDetailsPanel>(parameters => parameters.Add(panel => panel.Stage, stage));

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("input[type=date]")));
        // Title, archive number, notes and the person's own fields are about one document; a group never offers them.
        Assert.Empty(cut.FindAll("textarea"));
        Assert.Empty(cut.FindAll("select[aria-label='Status']"));
        Assert.Contains("Correspondent", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSettingsListsShowOnlyWhatThePersonMayChange()
    {
        _handler.Set("GET", "/view/catalogue", Catalogue);
        var cut = Render<DocumentOrganisationSettings>();

        cut.WaitForAssertion(() => Assert.Contains("Acme", cut.Markup, StringComparison.Ordinal));
        Assert.Contains("3 items", cut.Markup, StringComparison.Ordinal);
        Assert.NotEmpty(cut.FindAll("button[aria-label='Rename Tax']"));
        Assert.NotEmpty(cut.FindAll("button[aria-label='Remove Acme']"));
        // Invoice is somebody else's: it is listed but cannot be renamed or removed here.
        Assert.Contains("Invoice", cut.Markup, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("button[aria-label='Rename Invoice']"));
        Assert.Empty(cut.FindAll("button[aria-label='Remove Invoice']"));
        Assert.Contains("Status", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("Open, Closed", cut.Markup, StringComparison.Ordinal);
    }

    private static LocalAssetDto Document() => JsonSerializer.Deserialize<LocalAssetDto>("""
        {"id":"11111111-1111-1111-1111-111111111111","library_id":"22222222-2222-2222-2222-222222222222","media_kind":"document",
         "title":"Water bill","file_name":"bill.pdf","mime_type":"application/pdf","created_at":"2026-03-02T10:00:00+00:00","captured_at":null,
         "source_count":1,"files":[],"tags":["Tax"],"thumbnail_url":"/t","content_url":"/c","favorite":false,"hidden":false,"document_info":null}
        """)!;

    private static string Info() => """
        {"text_source":"embedded","text_truncated":false,"encrypted":false,"has_text":true,"filing_state":"inbox",
         "tags":[{"id":"aaaaaaaa-0000-0000-0000-000000000001","name":"Tax"}],"field_values":[]}
        """;

    private sealed class RoutedHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, (string Json, HttpStatusCode Status)> _routes = [];
        private readonly Dictionary<string, string> _bodies = [];

        public void Set(string method, string route, string json, HttpStatusCode status = HttpStatusCode.OK) =>
            _routes[$"{method} {route}"] = (json, status);

        public string? LastBody(string method, string route) => _bodies.GetValueOrDefault($"{method} {route}");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var key = $"{request.Method} {System.Text.RegularExpressions.Regex.Replace(path, "/items/[0-9a-fA-F-]{36}", "/items/{id}")}";
            if (request.Content is not null)
            {
                _bodies[key] = await request.Content.ReadAsStringAsync(cancellationToken);
            }

            var (json, status) = _routes.TryGetValue(key, out var found) ? found : ("{}", HttpStatusCode.OK);
            return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }
}
