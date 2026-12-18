using System.Net;
using System.Text;
using System.Text.Json;
using AngleSharp.Dom;
using Bunit;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.PersonalMedia;
using MediaEngine.Web.Components.Editor;
using MediaEngine.Web.Components.Pages;
using MediaEngine.Web.Components.Shared;
using MediaEngine.Web.Models.ViewDTOs;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Theming;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Web.Tests;

/// <summary>Saved views, select mode and the bulk edit, the sort and the CSV export on the Documents page.</summary>
public sealed class ViewDocumentBulkUiTests : AsyncBunitContext
{
    private static readonly Guid LibraryId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid[] ItemIds =
    [
        Guid.Parse("31111111-1111-1111-1111-111111111111"),
        Guid.Parse("32222222-1111-1111-1111-111111111111"),
        Guid.Parse("33333333-1111-1111-1111-111111111111"),
    ];

    private static readonly Guid SavedViewId = Guid.Parse("41111111-1111-1111-1111-111111111111");

    private readonly Handler _handler = new();
    private readonly DeviceContextService _device;
    private readonly IRenderedComponent<AppDialogHost> _dialogs;
    private readonly IRenderedComponent<MediaEngine.Web.Components.Editor.ViewSavedRibbon> _ribbon;

    public ViewDocumentBulkUiTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddNativeUiServices();
        var http = new HttpClient(_handler) { BaseAddress = new Uri("http://localhost/") };
        var api = new EngineApiClient(http, NullLogger<EngineApiClient>.Instance);
        _device = new DeviceContextService(api);
        Services.AddSingleton<IEngineApiClient>(api);
        Services.AddSingleton(_device);
        Services.AddScoped<ActiveProfileAccessor>();
        Services.AddScoped<ActiveProfileSessionService>();
        Services.AddSingleton<ViewWorkspaceService>();
        Services.AddSingleton<ViewAssetDragService>();
        Services.AddSingleton(new ViewMediaGrantService(new byte[32], TimeSpan.FromMinutes(1)));
        _dialogs = Render<AppDialogHost>();
        _ribbon = Render<MediaEngine.Web.Components.Editor.ViewSavedRibbon>();
    }

    // Trash asks once first (spec view-section WP1): click the bar's Trash, then answer "Move to Trash" in the dialog.
    private async Task ClickTrashAndConfirmAsync(IRenderedComponent<ViewDocumentsPage> cut)
    {
        var host = Render<AppDialogHost>();
        await ClickAsync(cut, ".view-selection-toolbar__action", button => button.TextContent.Contains("Trash", StringComparison.Ordinal));
        host.WaitForAssertion(() => Assert.Contains("to Trash?", host.Markup, StringComparison.Ordinal));
        await host.InvokeAsync(() => host.FindAll("footer button").Single(button => button.TextContent.Trim() == "Move to Trash").Click());
    }

    private IRenderedComponent<ViewDocumentsPage> RenderLoaded()
    {
        var cut = Render<ViewDocumentsPage>();
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll(".view-document-card").Count));
        return cut;
    }

    // Looks the card up and clicks it in one step on the renderer's own thread. Child components re-render after an
    // interaction and hand out new event handler ids; reading the page from the test thread can land between those
    // renders and click a stale id, which Blazor ignores. Doing both on the renderer thread cannot interleave with them.
    private static Task ClickAsync(IRenderedComponent<ViewDocumentsPage> cut, int index) =>
        cut.InvokeAsync(() => cut.FindAll(".view-document-card__open")[index].Click());

    private static Task PressAndClickAsync(IRenderedComponent<ViewDocumentsPage> cut, int index) =>
        cut.InvokeAsync(() =>
        {
            cut.FindAll("li.view-document-card")[index].TriggerEvent("onpointerdown", new PointerEventArgs());
            cut.FindAll(".view-document-card__open")[index].Click();
        });

    // The helpers below apply the same rule to any selector: find the element and act on it in one step on the renderer thread.
    private static Task ClickAsync<TComponent>(IRenderedComponent<TComponent> cut, string selector, int index = 0)
        where TComponent : IComponent =>
        cut.InvokeAsync(() => cut.FindAll(selector)[index].Click());

    private static Task ClickAsync<TComponent>(IRenderedComponent<TComponent> cut, string selector, Func<IElement, bool> match)
        where TComponent : IComponent =>
        cut.InvokeAsync(() => cut.FindAll(selector).Single(match).Click());

    private static Task ShiftClickAsync(IRenderedComponent<ViewDocumentsPage> cut, int index) =>
        cut.InvokeAsync(() => cut.FindAll(".view-document-card__open")[index].Click(new MouseEventArgs { ShiftKey = true }));

    private static Task ChangeAsync<TComponent>(IRenderedComponent<TComponent> cut, string selector, object? value)
        where TComponent : IComponent =>
        cut.InvokeAsync(() => cut.Find(selector).Change(value));

    private static Task ChangeAsync<TComponent>(IRenderedComponent<TComponent> cut, string selector, int index, object? value)
        where TComponent : IComponent =>
        cut.InvokeAsync(() => cut.FindAll(selector)[index].Change(value));

    private static Task InputAsync<TComponent>(IRenderedComponent<TComponent> cut, string selector, string value)
        where TComponent : IComponent =>
        cut.InvokeAsync(() => cut.Find(selector).Input(value));

    private static Task SubmitAsync<TComponent>(IRenderedComponent<TComponent> cut, string selector)
        where TComponent : IComponent =>
        cut.InvokeAsync(() => cut.Find(selector).Submit());

    private static Task TriggerAsync<TComponent>(IRenderedComponent<TComponent> cut, string selector, int index, string eventName, EventArgs args)
        where TComponent : IComponent =>
        cut.InvokeAsync(() => cut.FindAll(selector)[index].TriggerEvent(eventName, args));

    private static Task EnterSelectModeAsync(IRenderedComponent<ViewDocumentsPage> cut) =>
        ClickAsync(cut, "button.view-documents-select");

    [Fact]
    public async Task SelectModeShowsACheckboxPerCardAndTheBulkBarAppearsOnceSomethingIsPicked()
    {
        // Move to Trash is offered only where the device may edit items, so these start from a desktop.
        await _device.InitialiseAsync(new DeviceContextSnapshot("web", "desktop", false, FinePointer: true, Hover: true));
        var cut = RenderLoaded();
        Assert.Empty(cut.FindAll(".view-selection-toolbar"));

        await EnterSelectModeAsync(cut);
        Assert.Equal(3, cut.FindAll(".view-document-card__select").Count);
        await ChangeAsync(cut, ".view-document-card__select input", 0, true);

        var bar = cut.Find(".view-selection-toolbar");
        Assert.Equal("Selected document actions", bar.GetAttribute("aria-label"));
        Assert.Contains("1 selected", bar.TextContent, StringComparison.Ordinal);
        Assert.Contains("Organise", bar.TextContent, StringComparison.Ordinal);
        Assert.Contains("Trash", bar.TextContent, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("[style]"));
    }

    [Fact]
    public async Task ShiftAndClickSelectsEveryDocumentBetweenTheLastPickAndThisOne()
    {
        var cut = RenderLoaded();
        await EnterSelectModeAsync(cut);
        await ChangeAsync(cut, ".view-document-card__select input", 0, true);

        await ShiftClickAsync(cut, 2);

        Assert.Contains("3 selected", cut.Find(".view-selection-toolbar").TextContent, StringComparison.Ordinal);
        Assert.Equal(3, cut.FindAll(".view-document-card.is-selected").Count);
    }

    [Fact]
    public async Task TheTapAfterSelectModeStartsTogglesInsteadOfOpeningTheDocument()
    {
        var cut = RenderLoaded();
        await EnterSelectModeAsync(cut);

        await ClickAsync(cut, 1);

        Assert.Contains("1 selected", cut.Find(".view-selection-toolbar").TextContent, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll(".view-document-viewer"));
    }

    [Fact]
    public async Task MovingToTheTrashSendsOneBulkCallAndSaysPlainlyWhatHappened()
    {
        // Move to Trash is offered only where the device may edit items, so these start from a desktop.
        await _device.InitialiseAsync(new DeviceContextSnapshot("web", "desktop", false, FinePointer: true, Hover: true));
        var cut = RenderLoaded();
        await EnterSelectModeAsync(cut);
        await ChangeAsync(cut, ".view-document-card__select input", 0, true);
        await ChangeAsync(cut, ".view-document-card__select input", 1, true);

        await ClickTrashAndConfirmAsync(cut);

        cut.WaitForAssertion(() => Assert.NotNull(_handler.LastBulkBody));
        using var body = JsonDocument.Parse(_handler.LastBulkBody!);
        Assert.Equal(ViewDocumentBulkOperations.MoveToTrash, body.RootElement.GetProperty("operation").GetString());
        Assert.Equal(2, body.RootElement.GetProperty("item_ids").GetArrayLength());
        cut.WaitForAssertion(() => Assert.Contains("Updated all 2 documents.", cut.Find(".view-documents-bulk-report").TextContent, StringComparison.Ordinal));
        Assert.Empty(cut.FindAll(".view-selection-toolbar"));
    }

    [Fact]
    public async Task RetryOnlySendsTheFailedDocument()
    {
        await _device.InitialiseAsync(new DeviceContextSnapshot("web", "desktop", false, FinePointer: true, Hover: true));
        _handler.BulkResponse = JsonSerializer.Serialize(new
        {
            operation = "move_to_trash",
            requested = 3,
            done = 1,
            skipped = 1,
            failed = 1,
            items = new[]
            {
                new { item_id = ItemIds[0], status = "done" },
                new { item_id = ItemIds[1], status = "skipped" },
                new { item_id = ItemIds[2], status = "failed" }
            }
        });
        var cut = RenderLoaded();
        await EnterSelectModeAsync(cut);
        for (var index = 0; index < ItemIds.Length; index++)
        {
            await ChangeAsync(cut, ".view-document-card__select input", index, true);
        }
        await ClickTrashAndConfirmAsync(cut);
        cut.WaitForAssertion(() => Assert.Contains("Retry failed changes", cut.Find(".view-documents-bulk-report").TextContent, StringComparison.Ordinal));
        _handler.BulkResponse = null;
        var host = Render<AppDialogHost>();
        await ClickAsync(cut, ".view-documents-bulk-report button", button => button.TextContent.Contains("Retry", StringComparison.Ordinal));
        host.WaitForAssertion(() => Assert.Contains("to Trash?", host.Markup, StringComparison.Ordinal));
        await host.InvokeAsync(() => host.FindAll("footer button").Single(button => button.TextContent.Trim() == "Move to Trash").Click());
        cut.WaitForAssertion(() => Assert.DoesNotContain("Retry failed changes", cut.Markup, StringComparison.Ordinal));
        using var body = JsonDocument.Parse(_handler.LastBulkBody!);
        Assert.Equal(ItemIds[2], Assert.Single(body.RootElement.GetProperty("item_ids").EnumerateArray()).GetGuid());
    }

    [Fact]
    public async Task APartialResultNamesTheDocumentsThatWereLeftAloneAndWhy()
    {
        // Move to Trash is offered only where the device may edit items, so these start from a desktop.
        await _device.InitialiseAsync(new DeviceContextSnapshot("web", "desktop", false, FinePointer: true, Hover: true));
        _handler.BulkResponse = "{\"operation\":\"move_to_trash\",\"requested\":3,\"done\":1,\"skipped\":2,\"failed\":0,\"items\":["
            + $"{{\"item_id\":\"{ItemIds[0]}\",\"status\":\"done\"}},"
            + $"{{\"item_id\":\"{ItemIds[1]}\",\"status\":\"skipped\",\"reason\":\"In the Shared Library: only filing rules can change it.\"}},"
            + $"{{\"item_id\":\"{ItemIds[2]}\",\"status\":\"skipped\",\"reason\":\"In the Shared Library: only filing rules can change it.\"}}]}}";
        var cut = RenderLoaded();
        await EnterSelectModeAsync(cut);
        for (var index = 0; index < ItemIds.Length; index++)
        {
            await ChangeAsync(cut, ".view-document-card__select input", index, true);
        }

        await ClickTrashAndConfirmAsync(cut);

        cut.WaitForAssertion(() => Assert.Contains("Updated 1 of 3 documents.", cut.Find(".view-documents-bulk-report").TextContent, StringComparison.Ordinal));
        var reasons = cut.FindAll(".view-documents-bulk-report__reasons li").Select(item => item.TextContent.Trim()).ToList();
        Assert.Equal(["2 left as they were. In the Shared Library: only filing rules can change it."], reasons);
    }

    [Fact]
    public async Task TheOrganiseMenuOffersTheEditorInsteadOfOneDialogPerAction()
    {
        var cut = RenderLoaded();
        await EnterSelectModeAsync(cut);
        await ChangeAsync(cut, ".view-document-card__select input", 0, true);

        await ClickAsync(cut, ".view-selection-toolbar button[aria-haspopup=menu]");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[role=menuitem]")));
        var items = cut.FindAll("[role=menuitem]").Select(item => item.TextContent.Trim()).ToList();

        // Tags, correspondent, type and date are edited together in the one editor window (spec photos-documents-editor), not asked one by one.
        Assert.Contains("Edit", items);
        Assert.Contains("Mark filed", items);
        Assert.DoesNotContain(items, item => item.Contains("Add tags", StringComparison.Ordinal) || item.Contains("Set correspondent", StringComparison.Ordinal));
        Assert.Null(_handler.LastBulkBody);
    }

    [Fact]
    public async Task SavingTheCurrentFiltersMakesASmartGalleryThatStaysRelative()
    {
        var cut = RenderLoaded();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".browse-multi-select")));
        await ClickAsync(cut, ".browse-multi-select__trigger");
        Assert.Empty(cut.FindAll(".view-documents-saved__save"));

        await ClickAsync(cut, "[role=menuitemcheckbox]", item => item.TextContent.Trim() == "Tax (3)");
        await ChangeAsync(cut, "select[aria-label='Document date range']", "last_30_days");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".view-documents-saved__save")));
        await ClickAsync(cut, ".view-documents-saved__save");
        await InputAsync(cut, "input[aria-label='Name for this view']", "Tax this month");
        await SubmitAsync(cut, ".view-documents-saved__form");

        cut.WaitForAssertion(() => Assert.NotNull(_handler.LastGalleryBody));
        using var body = JsonDocument.Parse(_handler.LastGalleryBody!);
        Assert.Equal("Tax this month", body.RootElement.GetProperty("name").GetString());
        Assert.Equal((int)ViewGalleryKind.Smart, body.RootElement.GetProperty("kind").GetInt32());
        var rule = body.RootElement.GetProperty("smart_rule_json").GetString()!;
        Assert.True(ViewSmartGalleryRules.IsDocumentView(rule));
        var conditions = ViewSmartGalleryRules.Parse(rule).AllConditions;
        Assert.Contains(conditions, condition => condition is { Field: "tags", Op: "all" });
        Assert.Contains(conditions, condition => condition is { Field: "document_date", Op: "within", Value: "last_30_days" });
        Assert.DoesNotContain(conditions, condition => condition.Field == "document_date" && condition.Op is "between" or "gte" or "lte");
    }

    [Fact]
    public async Task ASavedViewSitsAtTheTopOfTheRailAndStartsTheListFromIt()
    {
        _handler.Galleries = "{\"owned\":[" + SavedViewJson("Recent invoices") + "," + ManualGalleryJson("Holiday") + "],\"shared_with_you\":[]}";
        var cut = RenderLoaded();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".view-documents-saved__view")));
        var rail = cut.Find(".view-documents-rail").FirstElementChild!.FirstElementChild!;
        Assert.Contains("view-documents-saved", rail.ClassName, StringComparison.Ordinal);
        Assert.DoesNotContain("Holiday", rail.TextContent, StringComparison.Ordinal);
        Assert.Contains("Recent invoices", rail.TextContent, StringComparison.Ordinal);

        await ClickAsync(cut, ".view-documents-saved__view");

        cut.WaitForAssertion(() => Assert.Contains(_handler.Requests, request =>
            request.StartsWith("/view/assets", StringComparison.Ordinal) && request.Contains($"galleryId={SavedViewId:D}", StringComparison.Ordinal)));
        Assert.Equal("true", cut.Find(".view-documents-saved__view").GetAttribute("aria-pressed"));
    }

    [Fact]
    public async Task RenamingASavedViewKeepsItsRule()
    {
        _handler.Galleries = "{\"owned\":[" + SavedViewJson("Recent invoices") + "],\"shared_with_you\":[]}";
        var cut = RenderLoaded();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".view-documents-saved__view")));

        await ClickAsync(cut, ".view-documents-saved__menu button[aria-haspopup=menu]");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[role=menuitem]")));
        await ClickAsync(cut, "[role=menuitem]", item => item.TextContent.Contains("Rename", StringComparison.Ordinal));
        cut.WaitForElement("input[aria-label='New name for Recent invoices']");
        await InputAsync(cut, "input[aria-label='New name for Recent invoices']", "Fresh invoices");
        await SubmitAsync(cut, ".view-documents-saved__form");

        cut.WaitForAssertion(() => Assert.NotNull(_handler.LastGalleryBody));
        using var body = JsonDocument.Parse(_handler.LastGalleryBody!);
        Assert.Equal("Fresh invoices", body.RootElement.GetProperty("name").GetString());
        Assert.True(ViewSmartGalleryRules.IsDocumentView(body.RootElement.GetProperty("smart_rule_json").GetString()));
        Assert.Equal("PUT", _handler.LastGalleryMethod);
    }

    [Fact]
    public async Task ChoosingASortReloadsTheListAndRemembersItForTheProfile()
    {
        var cut = RenderLoaded();

        await ChangeAsync(cut, "select[aria-label='Sort documents']", ViewDocumentSorts.Correspondent);

        cut.WaitForAssertion(() => Assert.Contains(_handler.Requests, request =>
            request.StartsWith("/view/assets", StringComparison.Ordinal) && request.Contains("docSort=correspondent", StringComparison.Ordinal)));
        cut.WaitForAssertion(() => Assert.Equal("{\"sort\":\"correspondent\"}", _handler.LastSortBody));
    }

    [Fact]
    public void TheRememberedSortIsUsedForTheFirstListOfAVisit()
    {
        _handler.RememberedSort = ViewDocumentSorts.Title;
        var cut = Render<ViewDocumentsPage>();

        cut.WaitForAssertion(() => Assert.Contains(_handler.Requests, request =>
            request.StartsWith("/view/assets", StringComparison.Ordinal) && request.Contains("docSort=title", StringComparison.Ordinal)));
        Assert.Equal(ViewDocumentSorts.Title, cut.Find("select[aria-label='Sort documents']").GetAttribute("value"));
    }

    [Fact]
    public async Task ExportingSendsTheCurrentFiltersDownloadsTheFileAndWarnsWhenTheListWasCut()
    {
        _handler.ExportTruncated = true;
        var cut = RenderLoaded();
        await ChangeAsync(cut, "select[aria-label='Document date range']", "this_year");

        await ClickAsync(cut, "button.view-documents-export");

        cut.WaitForAssertion(() => Assert.Contains(_handler.Requests, request => request.StartsWith("/view/documents/export", StringComparison.Ordinal)));
        var export = _handler.Requests.Last(request => request.StartsWith("/view/documents/export", StringComparison.Ordinal));
        Assert.Contains("docFrom=", export, StringComparison.Ordinal);
        Assert.Contains("docTo=", export, StringComparison.Ordinal);
        cut.WaitForAssertion(() => Assert.Contains(JSInterop.Invocations, call => call.Identifier == "tuvimaDownloads.fromStream"));
        var download = JSInterop.Invocations.Single(call => call.Identifier == "tuvimaDownloads.fromStream");
        Assert.Equal("documents-2026-10-14.csv", download.Arguments[0]);
        Assert.Equal("text/csv;charset=utf-8", download.Arguments[2]);
        _ribbon.WaitForAssertion(() => Assert.Contains("Only the first 10,000 documents were exported.", _ribbon.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public async Task OnAPhonePressingAndHoldingADocumentStartsSelectingAndTheNextTapDoesNotOpenIt()
    {
        await _device.InitialiseAsync(new DeviceContextSnapshot("mobile", "phone", true));
        var cut = RenderLoaded();
        Assert.Empty(cut.FindAll("button.view-documents-select"));

        // A quick tap that is released before the hold finishes is just a tap: nothing is selected. Press and release happen
        // in one turn on the renderer thread, so a busy machine cannot stretch the tap past the hold time.
        await cut.InvokeAsync(() =>
        {
            var card = cut.FindAll("li.view-document-card")[0];
            card.TriggerEvent("onpointerdown", new PointerEventArgs());
            card.TriggerEvent("onpointerup", new PointerEventArgs());
        });
        await Task.Delay(700);
        Assert.Empty(cut.FindAll(".view-selection-toolbar"));

        await TriggerAsync(cut, "li.view-document-card", 1, "onpointerdown", new PointerEventArgs());

        cut.WaitForAssertion(() => Assert.Contains("1 selected", cut.Find(".view-selection-toolbar").TextContent, StringComparison.Ordinal), TimeSpan.FromSeconds(5));
        Assert.NotEmpty(cut.FindAll("button.view-documents-select"));
        Assert.Equal(3, cut.FindAll(".view-document-card__select").Count);
        // The tap that ends the long press is swallowed: it must not open the document or undo the selection.
        await ClickAsync(cut, 1);
        Assert.Contains("1 selected", cut.Find(".view-selection-toolbar").TextContent, StringComparison.Ordinal);
        // The next tap, a new press, toggles normally.
        await PressAndClickAsync(cut, 2);
        Assert.Contains("2 selected", cut.Find(".view-selection-toolbar").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AHoldThatIsNeverFollowedByAClickDoesNotSwallowTheNextRealTap()
    {
        await _device.InitialiseAsync(new DeviceContextSnapshot("mobile", "phone", true));
        var cut = RenderLoaded();

        // The finger slid away before lifting, so no click followed the hold.
        await cut.InvokeAsync(() => cut.FindAll("li.view-document-card")[1].TriggerEvent("onpointerdown", new PointerEventArgs()));
        cut.WaitForAssertion(() => Assert.Contains("1 selected", cut.Find(".view-selection-toolbar").TextContent, StringComparison.Ordinal), TimeSpan.FromSeconds(5));

        // A later, ordinary tap on the same card is a new press and toggles it off rather than being ignored.
        await PressAndClickAsync(cut, 1);
        Assert.Empty(cut.FindAll(".view-document-card.is-selected"));
    }

    [Fact]
    public async Task ATelevisionOnlyBrowsesWithNoSelectionSavedViewsOrExport()
    {
        await _device.InitialiseAsync(new DeviceContextSnapshot("television", "tv", false));
        var cut = RenderLoaded();

        Assert.Empty(cut.FindAll("button.view-documents-select"));
        Assert.Empty(cut.FindAll(".view-documents-saved"));
        Assert.Empty(cut.FindAll("button.view-documents-export"));
    }

    [Fact]
    public async Task OnAPhoneTickedDocumentsOfferMoveToTrashAndAskBeforeMovingThem()
    {
        await _device.InitialiseAsync(new DeviceContextSnapshot("mobile", "phone", true));
        var cut = RenderLoaded();
        await cut.InvokeAsync(() => cut.FindAll("li.view-document-card")[1].TriggerEvent("onpointerdown", new PointerEventArgs()));
        cut.WaitForAssertion(() => Assert.Contains("1 selected", cut.Find(".view-selection-toolbar").TextContent, StringComparison.Ordinal), TimeSpan.FromSeconds(5));
        Assert.Contains(cut.FindAll(".view-selection-toolbar__action"), button => button.TextContent.Contains("Trash", StringComparison.Ordinal));

        await ClickAsync(cut, ".view-selection-toolbar__action", button => button.TextContent.Contains("Trash", StringComparison.Ordinal));

        // It asks first; nothing is sent until Move to Trash is chosen.
        var host = _dialogs;
        host.WaitForAssertion(() => Assert.Contains("Move this item to Trash?", host.Markup, StringComparison.Ordinal));
        Assert.Null(_handler.LastBulkBody);
        await host.InvokeAsync(() => host.FindAll("footer button").Single(button => button.TextContent.Trim() == "Move to Trash").Click());
        cut.WaitForAssertion(() => Assert.NotNull(_handler.LastBulkBody));
    }

    [Fact]
    public async Task OnAPhoneDocumentsInAReadOnlyFolderOfferNoMoveToTrash()
    {
        _handler.ReadOnlyIds.Add(ItemIds[1]);
        await _device.InitialiseAsync(new DeviceContextSnapshot("mobile", "phone", true));
        var cut = RenderLoaded();
        await cut.InvokeAsync(() => cut.FindAll("li.view-document-card")[1].TriggerEvent("onpointerdown", new PointerEventArgs()));
        cut.WaitForAssertion(() => Assert.Contains("1 selected", cut.Find(".view-selection-toolbar").TextContent, StringComparison.Ordinal), TimeSpan.FromSeconds(5));

        Assert.DoesNotContain(cut.FindAll(".view-selection-toolbar__action"), button => button.TextContent.Contains("Trash", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ATelevisionNeverOffersMoveToTrashBecauseItCannotTickDocuments()
    {
        await _device.InitialiseAsync(new DeviceContextSnapshot("television", "tv", false));
        var cut = RenderLoaded();

        Assert.Empty(cut.FindAll(".view-selection-toolbar"));
        Assert.DoesNotContain(cut.FindAll("[role=radio]"), radio => radio.TextContent.Trim() == "Trash");
    }

    [Fact]
    public async Task TheTrashViewOffersRestoreInsteadOfOrganising()
    {
        var cut = RenderLoaded();
        await ClickAsync(cut, ".view-documents-rail [role=radio]", radio => radio.TextContent.Trim() == "Trash");
        cut.WaitForAssertion(() => Assert.Contains(_handler.Requests, request => request.Contains("lifecycle=trashed", StringComparison.Ordinal)));
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll(".view-document-card").Count));

        await EnterSelectModeAsync(cut);
        await ChangeAsync(cut, ".view-document-card__select input", 0, true);

        var bar = cut.Find(".view-selection-toolbar");
        Assert.Contains("Restore", bar.TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("Organise", bar.TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MoveToTrashIsHiddenWhenEveryPickedDocumentIsInAReadOnlyFolder()
    {
        // Move to Trash is offered only where the device may edit items, so these start from a desktop.
        await _device.InitialiseAsync(new DeviceContextSnapshot("web", "desktop", false, FinePointer: true, Hover: true));
        _handler.ReadOnlyIds.Add(ItemIds[0]);
        _handler.ReadOnlyIds.Add(ItemIds[1]);
        var cut = RenderLoaded();
        await EnterSelectModeAsync(cut);

        await ChangeAsync(cut, ".view-document-card__select input", 0, true);
        await ChangeAsync(cut, ".view-document-card__select input", 1, true);

        var bar = cut.Find(".view-selection-toolbar");
        Assert.DoesNotContain(cut.FindAll(".view-selection-toolbar__action"), button => button.TextContent.Contains("Trash", StringComparison.Ordinal));
        Assert.Contains("Favorite", bar.TextContent, StringComparison.Ordinal);

        // One document that can go to Trash brings the button back; the Engine leaves the others where they are.
        await ChangeAsync(cut, ".view-document-card__select input", 2, true);
        Assert.Contains(cut.FindAll(".view-selection-toolbar__action"), button => button.TextContent.Contains("Trash", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AMoveToTrashAskedOfADeviceThatMayNotEditItemsSendsNothing()
    {
        // A television offers no selection at all; the handler still checks the device itself, so a device that changed under a ticked selection never reaches the Engine.
        await _device.InitialiseAsync(new DeviceContextSnapshot("web", "desktop", false, FinePointer: true, Hover: true));
        var cut = RenderLoaded();
        await EnterSelectModeAsync(cut);
        await ChangeAsync(cut, ".view-document-card__select input", 0, true);
        await _device.InitialiseAsync(new DeviceContextSnapshot("television", "tv", false, FinePointer: true, Hover: true));

        Assert.DoesNotContain(cut.FindAll(".view-selection-toolbar__action"), button => button.TextContent.Contains("Trash", StringComparison.Ordinal));
        var bulk = cut.Instance.GetType().GetMethod("BulkAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        await cut.InvokeAsync(() => (Task)bulk.Invoke(cut.Instance, ["move_to_trash", null])!);

        Assert.Null(_handler.LastBulkBody);
    }

    [Fact]
    public async Task AMixedSelectionTrashesTheOthersAndSaysHowManyAreInAReadOnlyFolder()
    {
        // Move to Trash is offered only where the device may edit items, so these start from a desktop.
        await _device.InitialiseAsync(new DeviceContextSnapshot("web", "desktop", false, FinePointer: true, Hover: true));
        _handler.ReadOnlyIds.Add(ItemIds[1]);
        _handler.ReadOnlyIds.Add(ItemIds[2]);
        _handler.BulkResponse = "{\"operation\":\"move_to_trash\",\"requested\":3,\"done\":1,\"skipped\":2,\"failed\":0,\"items\":["
            + $"{{\"item_id\":\"{ItemIds[0]}\",\"status\":\"done\"}},"
            + $"{{\"item_id\":\"{ItemIds[1]}\",\"status\":\"skipped\",\"reason\":\"This document is in a read-only folder, so it can't be moved to Trash.\",\"reason_code\":\"read_only_source\"}},"
            + $"{{\"item_id\":\"{ItemIds[2]}\",\"status\":\"skipped\",\"reason\":\"This document is in a read-only folder, so it can't be moved to Trash.\",\"reason_code\":\"read_only_source\"}}]}}";
        var cut = RenderLoaded();
        await EnterSelectModeAsync(cut);
        for (var index = 0; index < ItemIds.Length; index++)
        {
            await ChangeAsync(cut, ".view-document-card__select input", index, true);
        }

        await ClickTrashAndConfirmAsync(cut);

        cut.WaitForAssertion(() => Assert.Contains("Updated 1 of 3 documents.", cut.Find(".view-documents-bulk-report").TextContent, StringComparison.Ordinal));
        var reasons = cut.FindAll(".view-documents-bulk-report__reasons li").Select(item => item.TextContent.Trim()).ToList();
        Assert.Equal(["2 items are in a read-only folder and weren't moved to Trash."], reasons);
    }

    [Fact]
    public async Task TheTrashViewShowsTheWholeTrashHeaderWithItsSizeAndEmptyTrashOnADesktop()
    {
        await _device.InitialiseAsync(new DeviceContextSnapshot("web", "desktop", false, FinePointer: true, Hover: true));
        var cut = RenderLoaded();
        Assert.Empty(cut.FindAll(".view-trash-header"));

        await ClickAsync(cut, ".view-documents-rail [role=radio]", radio => radio.TextContent.Trim() == "Trash");

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".view-trash-header")));
        var header = cut.Find(".view-trash-header");
        Assert.Contains("Items in Trash stay on your disk until you empty Trash.", header.TextContent, StringComparison.Ordinal);
        Assert.Contains("128 items · 4.2 GB", header.TextContent, StringComparison.Ordinal);
        Assert.Single(header.QuerySelectorAll("button"), button => button.TextContent.Trim() == "Empty Trash…");
    }

    [Fact]
    public async Task TheTrashViewOnATabletOffersTheEmptyTrashButton()
    {
        await _device.InitialiseAsync(new DeviceContextSnapshot("web", "tablet", true, FinePointer: false, Hover: false));
        var cut = RenderLoaded();

        await ClickAsync(cut, ".view-documents-rail [role=radio]", radio => radio.TextContent.Trim() == "Trash");

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".view-trash-header")));
        Assert.Single(cut.FindAll(".view-trash-header button"), button => button.TextContent.Trim() == "Empty Trash…");
        Assert.DoesNotContain("on a computer", cut.Find(".view-trash-header").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADocumentThatCouldNotBeDeletedShowsItsNoteInTheTrashView()
    {
        await _device.InitialiseAsync(new DeviceContextSnapshot("web", "desktop", false, FinePointer: true, Hover: true));
        Services.GetRequiredService<ViewWorkspaceService>().ReplaceTrashFailures([new ViewTrashEmptyFailureDto(ItemIds[1], "Couldn't delete: the file is in use.")]);
        var cut = RenderLoaded();
        Assert.Empty(cut.FindAll(".view-document-card__note"));

        await ClickAsync(cut, ".view-documents-rail [role=radio]", radio => radio.TextContent.Trim() == "Trash");

        cut.WaitForAssertion(() => Assert.Equal("Couldn't delete: the file is in use.", Assert.Single(cut.FindAll(".view-document-card__note")).TextContent.Trim()));
    }

    [Fact]
    public void ASavedViewThatIsAppliedCannotBeSavedAgainAsIfItWereEverything()
    {
        var state = new ViewDocumentFilterState { SavedViewId = SavedViewId };
        state.TagIds.Add(Guid.NewGuid());

        Assert.False(ViewDocumentSavedViews.CanSave(state, "words"));
        state.Clear();
        Assert.False(ViewDocumentSavedViews.CanSave(state, null));
        Assert.True(ViewDocumentSavedViews.CanSave(state, "words"));
    }

    [Fact]
    public void TheFilterStateKeepsRelativeRangesRelativeAndResolvesThemOnlyWhenAsking()
    {
        var state = new ViewDocumentFilterState { DatePreset = "last_30_days", Sort = ViewDocumentSorts.Title };

        var dto = state.ToDto(new DateOnly(2026, 10, 14))!;

        Assert.Equal(new DateOnly(2026, 9, 15), dto.DateFrom);
        Assert.Equal(new DateOnly(2026, 10, 14), dto.DateTo);
        Assert.Equal(ViewDocumentSorts.Title, dto.Sort);
        Assert.Equal("last_30_days", state.DatePreset);
        Assert.Equal(1, state.ActiveCount);
        state.Clear();
        Assert.Equal(ViewDocumentSorts.Title, state.Sort);
        Assert.Null(state.DatePreset);
        Assert.NotNull(state.ToDto());
        state.Sort = null;
        Assert.Null(state.ToDto());
    }

    [Fact]
    public void MultiSelectsSaveAnyWithinEachFieldAndAllAcrossFields()
    {
        var state = new ViewDocumentFilterState();
        foreach (var ids in new[] { state.CorrespondentIds, state.DocumentTypeIds, state.TagIds })
        {
            ids.UnionWith([Guid.NewGuid(), Guid.NewGuid()]);
        }

        var dto = state.ToDto()!;
        Assert.True(dto.AnyTag);
        Assert.Equal(2, dto.DocumentTypeIds!.Count);
        Assert.Equal(2, dto.CorrespondentIds!.Count);
        var rule = ViewDocumentSavedViews.BuildRuleJson(state, null, new ViewDocumentCatalogueDto([], [], [], []));
        var definition = ViewSmartGalleryRules.Parse(rule);
        Assert.Equal("all", Assert.Single(definition.Groups).MatchMode);
        Assert.Equal(3, definition.AllConditions.Count(c => c.Op == "in" && c.GetEffectiveValues().Length == 2));
    }

    [Fact]
    public void ASavedViewRuleListsEveryFilterAndNeverTheTrashOrAFixedDayForARelativeRange()
    {
        var tag = Guid.NewGuid();
        var field = Guid.NewGuid();
        var state = new ViewDocumentFilterState { CorrespondentId = Guid.NewGuid(), DocumentTypeId = Guid.NewGuid(), InboxOnly = true };
        state.TagIds.Add(tag);
        state.DateFrom = new DateOnly(2026, 1, 1);
        state.DateTo = new DateOnly(2026, 6, 30);
        state.SetField(field, "Open");
        var catalogue = new ViewDocumentCatalogueDto([], [], [], [new ViewDocumentFieldDto(field, "Status", ViewDocumentFieldKinds.Choice, ["Open"], 1, true)]);

        var rule = ViewDocumentSavedViews.BuildRuleJson(state, "electricity", catalogue);

        var conditions = ViewSmartGalleryRules.Parse(rule).AllConditions;
        Assert.Contains(conditions, condition => condition is { Field: "media_type", Op: "eq", Value: "document" });
        Assert.Contains(conditions, condition => condition is { Field: "tags", Op: "all" } && condition.GetEffectiveValues().SequenceEqual([tag.ToString("D")]));
        Assert.Contains(conditions, condition => condition.Field == "correspondent");
        Assert.Contains(conditions, condition => condition.Field == "document_type");
        Assert.Contains(conditions, condition => condition is { Field: "document_date", Op: "between" });
        Assert.Contains(conditions, condition => condition.Field == ViewSmartGalleryRules.CustomFieldKey(field) && condition.Op == "eq");
        Assert.Contains(conditions, condition => condition is { Field: "filing_state", Value: "inbox" });
        Assert.Contains(conditions, condition => condition is { Field: "text_contains", Op: "contains", Value: "electricity" });
        Assert.True(ViewDocumentSavedViews.CanSave(state, null));
        state.TrashOnly = true;
        Assert.False(ViewDocumentSavedViews.CanSave(state, "x"));
    }

    private static string SavedViewJson(string name)
    {
        var rule = ViewSmartGalleryRules.Serialize(MediaEngine.Domain.Models.CollectionRuleDefinition.SingleGroup(
        [
            new MediaEngine.Domain.Models.CollectionRulePredicate { Field = "media_type", Op = "eq", Value = "document" },
            new MediaEngine.Domain.Models.CollectionRulePredicate { Field = "document_date", Op = "within", Value = "last_30_days" },
        ]));
        return GalleryJson(SavedViewId, name, 1, rule);
    }

    private static string ManualGalleryJson(string name) => GalleryJson(Guid.NewGuid(), name, 0, null);

    private static string GalleryJson(Guid id, string name, int kind, string? rule) =>
        $"{{\"id\":\"{id}\",\"owner_profile_id\":\"00000000-0000-0000-0000-000000000001\",\"personal_space_id\":\"00000000-0000-0000-0000-000000000002\","
        + $"\"name\":\"{name}\",\"description\":null,\"kind\":{kind},\"smart_rule_json\":{(rule is null ? "null" : JsonSerializer.Serialize(rule))},\"cover_item_id\":null,"
        + "\"sort_order\":0,\"item_count\":2,\"created_at\":\"2026-10-01T10:00:00+00:00\",\"updated_at\":\"2026-10-01T10:00:00+00:00\"}";

    private static string Item(Guid id, string file, string title, bool canTrash = true) =>
        $"{{\"id\":\"{id}\",\"library_id\":\"{LibraryId}\",\"media_kind\":\"document\",\"title\":\"{title}\",\"file_name\":\"{file}\",\"mime_type\":\"application/pdf\","
        + "\"created_at\":\"2026-10-01T10:00:00+00:00\",\"captured_at\":null,\"source_count\":1,\"files\":[],\"tags\":[\"tax\"],\"thumbnail_url\":\"/t\",\"content_url\":\"/c\","
        + "\"favorite\":false,\"hidden\":false,\"document_info\":{\"text_source\":\"embedded\",\"text_truncated\":false,\"encrypted\":false,\"has_text\":true},\"can_trash\":" + (canTrash ? "true" : "false") + "}";

    private sealed class Handler : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public string? LastBulkBody { get; private set; }
        public string? LastGalleryBody { get; private set; }
        public string? LastGalleryMethod { get; private set; }
        public string? LastSortBody { get; private set; }
        public string? RememberedSort { get; set; }
        public bool ExportTruncated { get; set; }
        public string Galleries { get; set; } = "{\"owned\":[],\"shared_with_you\":[]}";
        public string? BulkResponse { get; set; }
        public HashSet<Guid> ReadOnlyIds { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.PathAndQuery);
            var path = request.RequestUri.AbsolutePath;
            var status = HttpStatusCode.OK;
            string json;
            if (path == "/view/documents/bulk")
            {
                LastBulkBody = await request.Content!.ReadAsStringAsync(cancellationToken);
                using var body = JsonDocument.Parse(LastBulkBody);
                var ids = body.RootElement.GetProperty("item_ids").EnumerateArray().Select(value => value.GetString()!).ToList();
                json = BulkResponse ?? "{\"operation\":\"" + body.RootElement.GetProperty("operation").GetString() + "\",\"requested\":" + ids.Count + ",\"done\":" + ids.Count
                    + ",\"skipped\":0,\"failed\":0,\"items\":[" + string.Join(",", ids.Select(id => $"{{\"item_id\":\"{id}\",\"status\":\"done\"}}")) + "]}";
            }
            else if (path == "/view/documents/export")
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes("Title\r\n")) };
                response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/csv");
                response.Content.Headers.ContentDisposition = new System.Net.Http.Headers.ContentDispositionHeaderValue("attachment") { FileName = "documents-2026-10-14.csv" };
                if (ExportTruncated)
                {
                    response.Headers.Add("X-Tuvima-Export-Truncated", "true");
                }

                return response;
            }
            else if (path == "/view/preferences/documents-sort")
            {
                if (request.Method == HttpMethod.Put)
                {
                    LastSortBody = await request.Content!.ReadAsStringAsync(cancellationToken);
                    json = LastSortBody;
                }
                else
                {
                    json = "{\"sort\":" + (RememberedSort is null ? "null" : "\"" + RememberedSort + "\"") + "}";
                }
            }
            else if (path.StartsWith("/view/galleries", StringComparison.Ordinal) && request.Method != HttpMethod.Get)
            {
                LastGalleryMethod = request.Method.Method;
                LastGalleryBody = await request.Content!.ReadAsStringAsync(cancellationToken);
                json = GalleryJson(SavedViewId, "Saved", 1, null);
                status = request.Method == HttpMethod.Post ? HttpStatusCode.Created : HttpStatusCode.OK;
            }
            else
            {
                json = path switch
                {
                    "/profiles" => "[]",
                    "/view/preferences" => "{\"profile_id\":\"00000000-0000-0000-0000-000000000001\",\"scope\":1,\"scope_profile_id\":null,\"timeline_density\":1,\"viewer_info_open\":true,\"updated_at\":null}",
                    "/view/scopes" => "{\"scope\":{\"kind\":1,\"profile_id\":\"00000000-0000-0000-0000-000000000001\",\"was_fallback\":false},\"available_scopes\":[{\"kind\":1,\"profile_id\":\"00000000-0000-0000-0000-000000000001\",\"label\":\"Mine\",\"avatar_color\":null,\"avatar_url\":null}],\"can_browse_other_people\":false,\"can_view_documents\":true}",
                    "/view/documents/inbox-summary" => "{\"count\":0}",
                    "/view/trash/summary" => "{\"item_count\":128,\"photo_count\":0,\"video_count\":0,\"document_count\":128,\"other_count\":0,\"bytes\":4509715661}",
                    "/view/assets" => "{\"items\":[" + string.Join(",", ItemIds.Select((id, index) => Item(id, $"doc{index}.pdf", $"Document {index}", canTrash: !ReadOnlyIds.Contains(id)))) + "],\"next_cursor\":null,\"has_more\":false}",
                    "/view/catalogue" => "{\"tags\":[{\"id\":\"aaaaaaaa-0000-0000-0000-000000000001\",\"name\":\"Tax\",\"colour\":null,\"usage_count\":3,\"can_manage\":true}],"
                        + "\"correspondents\":[],\"document_types\":[],\"fields\":[]}",
                    "/view/galleries" => Galleries,
                    "/view/tag-suggestions" => "[]",
                    _ => "{}",
                };
            }

            return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }
}
