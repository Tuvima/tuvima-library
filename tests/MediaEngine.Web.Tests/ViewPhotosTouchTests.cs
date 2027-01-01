using System.Net;
using System.Text;
using System.Text.Json;
using Bunit;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Web.Components.Artwork;
using MediaEngine.Web.Components.Browse;
using MediaEngine.Web.Components.Pages;
using MediaEngine.Web.Components.Shared;
using MediaEngine.Web.Services.Editing;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Theming;
using MediaEngine.Web.Tests.Support;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Web.Tests;

/// <summary>
/// View on phones: nothing depends on drag or hover. Photos are picked in a Select mode, the action bar sits above the
/// dock, artwork card actions sit behind a three-dot menu, and the filter tabs are a scrolling chip row.
/// </summary>
public sealed class ViewPhotosTouchTests : AsyncBunitContext
{
    private static readonly Guid LibraryId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid GalleryId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly string RepoRoot = FindRepoRoot();
    private readonly DeviceContextService _device = new(EngineApiClientStub.CreateDefault());

    public ViewPhotosTouchTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton(_device);
    }

    private Task UseAsync(string formFactor, bool touch) =>
        _device.InitialiseAsync(new DeviceContextSnapshot(
            formFactor == "phone" ? "mobile" : "web", formFactor, touch, FinePointer: formFactor == "desktop" && !touch, Hover: formFactor == "desktop" && !touch));

    private static LocalAssetDto Photo(string name, bool canTrash = true)
    {
        var json = "{\"id\":\"" + Guid.NewGuid() + "\",\"library_id\":\"" + LibraryId + "\",\"media_kind\":\"image\",\"title\":\"" + name
            + "\",\"file_name\":\"" + name + ".jpg\",\"mime_type\":\"image/jpeg\",\"created_at\":\"2026-10-01T10:00:00+00:00\",\"captured_at\":\"2026-10-01T10:00:00+00:00\","
            + "\"width\":1600,\"height\":1200,\"source_count\":1,\"files\":[],\"tags\":[],\"thumbnail_url\":\"/t\",\"content_url\":\"/c\",\"favorite\":false,\"hidden\":false,\"can_trash\":" + (canTrash ? "true" : "false") + "}";
        return JsonSerializer.Deserialize<LocalAssetDto>(json)!;
    }

    private IRenderedComponent<ViewPhotoTimeline> RenderTimeline(IReadOnlyList<LocalAssetDto> items, bool selectMode = false,
        IReadOnlySet<Guid>? selected = null, Action<Guid>? toggled = null, Action<LocalAssetDto>? opened = null) =>
        Render<ViewPhotoTimeline>(parameters => parameters
            .Add(timeline => timeline.Items, items)
            .Add(timeline => timeline.Selected, selected ?? new HashSet<Guid>())
            .Add(timeline => timeline.SelectMode, selectMode)
            .Add(timeline => timeline.ThumbnailUrl, _ => "/thumb")
            .Add(timeline => timeline.OnToggleSelection, EventCallback.Factory.Create<Guid>(this, id => toggled?.Invoke(id)))
            .Add(timeline => timeline.OnOpen, EventCallback.Factory.Create<LocalAssetDto>(this, item => opened?.Invoke(item))));

    [Fact]
    public async Task ATileMenuAppearsOnlyWhenTheSharedRuleOffersSomething()
    {
        await UseAsync("desktop", touch: false);

        var without = RenderTimeline([Photo("one")]);
        Assert.Empty(without.FindAll(".view-tile__menu"));

        var with = Render<ViewPhotoTimeline>(parameters => parameters
            .Add(timeline => timeline.Items, [Photo("one"), Photo("two")])
            .Add(timeline => timeline.Selected, new HashSet<Guid>())
            .Add(timeline => timeline.ThumbnailUrl, _ => "/thumb")
            .Add(timeline => timeline.ActionsFor, _ => ViewActions.Edit)
            .Add(timeline => timeline.OnEditItem, EventCallback.Factory.Create<LocalAssetDto>(this, _ => { })));
        Assert.Equal(2, with.FindAll(".view-tile__menu").Count);

        var picking = Render<ViewPhotoTimeline>(parameters => parameters
            .Add(timeline => timeline.Items, [Photo("one")])
            .Add(timeline => timeline.Selected, new HashSet<Guid>())
            .Add(timeline => timeline.SelectMode, true)
            .Add(timeline => timeline.ThumbnailUrl, _ => "/thumb")
            .Add(timeline => timeline.ActionsFor, _ => ViewActions.Edit)
            .Add(timeline => timeline.OnEditItem, EventCallback.Factory.Create<LocalAssetDto>(this, _ => { })));
        Assert.Empty(picking.FindAll(".view-tile__menu"));
    }

    [Fact]
    public async Task TouchTilesCarryNoDraggableAttribute()
    {
        await UseAsync("phone", touch: true);

        var cut = RenderTimeline([Photo("one"), Photo("two")]);

        Assert.Equal(2, cut.FindAll("article.view-tile").Count);
        Assert.Empty(cut.FindAll("[draggable]"));
    }

    [Fact]
    public async Task MouseTilesStayDraggableForTheDesktopGalleryDrag()
    {
        await UseAsync("desktop", touch: false);

        var cut = RenderTimeline([Photo("one"), Photo("two")]);

        Assert.Equal(2, cut.FindAll("article.view-tile[draggable='true']").Count);
    }

    [Fact]
    public async Task SelectModeMakesEachTileAPressToggleThatReportsTheTap()
    {
        await UseAsync("phone", touch: true);
        var photos = new[] { Photo("one"), Photo("two") };
        var toggled = new List<Guid>();
        var opened = new List<LocalAssetDto>();

        var cut = RenderTimeline(photos, selectMode: true, toggled: toggled.Add, opened: opened.Add);

        Assert.Empty(cut.FindAll(".view-tile__select-control"));
        var surfaces = cut.FindAll(".view-tile__surface");
        Assert.Equal(2, surfaces.Count);
        Assert.All(surfaces, surface => Assert.Equal("false", surface.GetAttribute("aria-pressed")));

        surfaces[0].Click();

        Assert.Single(toggled);
        Assert.Empty(opened);
    }

    [Fact]
    public async Task SelectedTilesShowACheckmarkAndReportPressed()
    {
        await UseAsync("phone", touch: true);
        var photos = new[] { Photo("one"), Photo("two") };

        var cut = RenderTimeline(photos, selectMode: true, selected: new HashSet<Guid> { photos[0].Id });

        var pressed = cut.FindAll(".view-tile__surface").Where(surface => surface.GetAttribute("aria-pressed") == "true").ToList();
        Assert.Single(pressed);
        Assert.Single(cut.FindAll(".view-tile.is-selected"));
        Assert.Equal(2, cut.FindAll(".view-tile__check").Count);
    }

    [Fact]
    public async Task OutsideSelectModeATapOpensThePhotoAndTheSelectControlStaysAvailable()
    {
        await UseAsync("phone", touch: true);
        var photos = new[] { Photo("one") };
        var opened = new List<LocalAssetDto>();

        var cut = RenderTimeline(photos, opened: opened.Add);

        Assert.Single(cut.FindAll(".view-tile__select-control[role='checkbox']"));
        cut.Find(".view-tile__surface").Click();

        Assert.Single(opened);
        Assert.Empty(cut.FindAll(".view-tile__surface[aria-pressed]"));
    }

    [Fact]
    public async Task PhoneActionBarShowsCountAddToGalleryShareDownloadAndCancel()
    {
        await UseAsync("phone", touch: true);
        var downloaded = 0;
        var cleared = 0;

        var cut = Render<ViewSelectionToolbar>(parameters => parameters
            .Add(toolbar => toolbar.Count, 3)
            .Add(toolbar => toolbar.Phone, true)
            .Add(toolbar => toolbar.ManualGalleries, [Gallery()])
            .Add(toolbar => toolbar.ShowSharedLibrary, true)
            .Add(toolbar => toolbar.OnAddToGallery, EventCallback.Factory.Create<Guid>(this, _ => { }))
            .Add(toolbar => toolbar.OnSharedLibrary, EventCallback.Factory.Create(this, () => { }))
            .Add(toolbar => toolbar.OnDownload, EventCallback.Factory.Create(this, () => downloaded++))
            .Add(toolbar => toolbar.OnFavorite, EventCallback.Factory.Create(this, () => { }))
            .Add(toolbar => toolbar.OnTrash, EventCallback.Factory.Create(this, () => { }))
            .Add(toolbar => toolbar.OnClear, EventCallback.Factory.Create(this, () => cleared++)));

        Assert.Contains("view-selection-toolbar--phone", cut.Find("section.view-selection-toolbar").ClassList);
        Assert.Equal("3 selected", cut.Find(".view-selection-toolbar__count").TextContent.Trim());
        Assert.Contains("Add to Gallery", cut.Markup, StringComparison.Ordinal);
        var actions = cut.FindAll(".view-selection-toolbar__action").Select(button => button.TextContent.Trim()).ToList();
        Assert.Equal(["Download", "Share"], actions);
        Assert.Single(cut.FindAll(".app-row-menu__trigger"));
        Assert.Empty(cut.FindAll("[role='menuitem']"));

        // The Gallery menu only renders its items while open, so open it before judging what it offers.
        Assert.Equal(["Holidays"], OpenGalleryMenu(cut));

        cut.FindAll(".view-selection-toolbar__action")[0].Click();
        cut.Find(".view-selection-toolbar__close").Click();

        Assert.Equal(1, downloaded);
        Assert.Equal(1, cleared);
        Assert.Equal("Cancel", cut.Find(".view-selection-toolbar__close").TextContent.Trim());
    }

    [Fact]
    public async Task WholeDayEditTagsIncludesPhotosOutsideTheTimelineWindow()
    {
        await UseAsync("desktop", touch: false);
        var photos = new List<LocalAssetDto> { Photo("visible") };
        RegisterPageServices(new PhotosHandler(photos));
        var cut = Render<ViewPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("article.view-tile")));

        // The separate whole-day query returns a second item that was outside the first page.
        photos.Add(Photo("offscreen") with { Tags = ["Beach"] });
        cut.Find(".view-date-group__select").Click();
        cut.WaitForAssertion(() => Assert.Equal("2 selected", cut.Find(".view-selection-toolbar__count").TextContent.Trim()));
        Assert.Single(cut.FindAll("article.view-tile"));
        var editor = Services.GetRequiredService<ViewEditorHost>();
        var open = cut.InvokeAsync(() => cut.FindComponent<ViewSelectionToolbar>().Instance.OnEditTags.InvokeAsync());
        cut.WaitForAssertion(() => Assert.True(editor.IsOpen));
        Assert.True(editor.Session!.FocusTags);
        Assert.Equal(photos.Select(photo => photo.Id), editor.Session.Active.Items.Select(photo => photo.Id));
        Assert.Null(Assert.Single(editor.Session.Active.TagMemberships()).Checked);
        await cut.InvokeAsync(editor.Close);
        await open;
    }

    [Fact]
    public async Task SelectionBarShowsEditTagsOnlyWhenThePageOffersIt()
    {
        await UseAsync("desktop", touch: false);
        var opened = 0;
        var cut = Render<ViewSelectionToolbar>(parameters => parameters.Add(toolbar => toolbar.Count, 2));
        Assert.DoesNotContain("Edit tags", cut.Markup);
        cut.Render(parameters => parameters.Add(toolbar => toolbar.OnEditTags, EventCallback.Factory.Create(this, () => opened++)));
        cut.FindAll(".view-selection-toolbar__action").Single(button => button.TextContent.Trim() == "Edit tags").Click();
        Assert.Equal(1, opened);
    }

    [Fact]
    public async Task PhoneBarWithoutAnyGalleryDoesNotOfferToCreateOne()
    {
        await UseAsync("phone", touch: true);

        var cut = Render<ViewSelectionToolbar>(parameters => parameters
            .Add(toolbar => toolbar.Count, 1)
            .Add(toolbar => toolbar.Phone, true)
            .Add(toolbar => toolbar.OnAddToGallery, EventCallback.Factory.Create<Guid>(this, _ => { })));

        Assert.Empty(cut.FindAll("[aria-label='Add selected items to a Gallery']"));
        Assert.DoesNotContain("New Gallery", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DesktopBarKeepsEveryActionInlineAndTheNewGalleryItem()
    {
        await UseAsync("desktop", touch: false);

        var cut = Render<ViewSelectionToolbar>(parameters => parameters
            .Add(toolbar => toolbar.Count, 2)
            .Add(toolbar => toolbar.ShowSharedLibrary, true)
            .Add(toolbar => toolbar.OnCreateGallery, EventCallback.Factory.Create(this, () => { }))
            .Add(toolbar => toolbar.OnSharedLibrary, EventCallback.Factory.Create(this, () => { }))
            .Add(toolbar => toolbar.OnFavorite, EventCallback.Factory.Create(this, () => { }))
            .Add(toolbar => toolbar.OnTrash, EventCallback.Factory.Create(this, () => { }))
            .Add(toolbar => toolbar.OnClear, EventCallback.Factory.Create(this, () => { })));

        Assert.DoesNotContain("view-selection-toolbar--phone", cut.Markup, StringComparison.Ordinal);
        var actions = cut.FindAll(".view-selection-toolbar__action").Select(button => button.TextContent.Trim()).ToList();
        Assert.Equal(["Favorite", "Submit to Shared Library", "Trash"], actions);
        Assert.Empty(cut.FindAll(".app-row-menu__trigger"));
        Assert.Equal("Clear photo selection", cut.Find(".view-selection-toolbar__close").GetAttribute("aria-label"));
        Assert.Equal(["New Gallery"], OpenGalleryMenu(cut));
    }

    [Fact]
    public async Task PhotosPageSelectToggleDrivesSelectModeTheCountAndTheActionBar()
    {
        await UseAsync("phone", touch: true);
        var handler = new PhotosHandler([Photo("one"), Photo("two"), Photo("three")]);
        RegisterPageServices(handler);

        var cut = Render<ViewPage>();

        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll("article.view-tile").Count));
        Assert.Empty(cut.FindAll("article.view-tile[draggable]"));
        Assert.Empty(cut.FindAll(".view-selection-toolbar"));
        var toggle = cut.Find(".view-select-toggle");
        Assert.Equal("false", toggle.GetAttribute("aria-pressed"));
        Assert.Contains("Select", toggle.TextContent, StringComparison.Ordinal);

        toggle.Click();

        Assert.Equal("true", cut.Find(".view-select-toggle").GetAttribute("aria-pressed"));
        Assert.Contains("Done", cut.Find(".view-select-toggle").TextContent, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll(".view-tile__select-control"));

        cut.FindAll(".view-tile__surface")[0].Click();
        cut.FindAll(".view-tile__surface")[2].Click();

        Assert.Equal("2 selected", cut.Find(".view-selection-toolbar__count").TextContent.Trim());
        Assert.Contains("view-selection-toolbar--phone", cut.Find(".view-selection-toolbar").ClassList);
        Assert.Equal(2, cut.FindAll(".view-tile__surface[aria-pressed='true']").Count);
        Assert.Contains("Add to Gallery", cut.Find(".view-selection-toolbar").TextContent, StringComparison.Ordinal);

        // Phones add to an existing Gallery and, since editing works on phones, may also make a New Gallery from the selection.
        Assert.Equal(["Holidays", "New Gallery"], OpenGalleryMenu(cut));
        Assert.Contains("Download", cut.Find(".view-selection-toolbar").TextContent, StringComparison.Ordinal);
        Assert.Contains("Cancel", cut.Find(".view-selection-toolbar").TextContent, StringComparison.Ordinal);

        cut.Find(".view-selection-toolbar__close").Click();

        Assert.Empty(cut.FindAll(".view-selection-toolbar"));
        Assert.Equal("false", cut.Find(".view-select-toggle").GetAttribute("aria-pressed"));
        Assert.NotEmpty(cut.FindAll(".view-tile__select-control"));
    }

    [Fact]
    public async Task PhotosPageSupportsMouseSelectionAndGalleryDrag()
    {
        await UseAsync("desktop", touch: false);
        RegisterPageServices(new PhotosHandler([Photo("one")]));

        var cut = Render<ViewPage>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("article.view-tile")));
        Assert.Single(cut.FindAll(".view-select-toggle"));
        Assert.Single(cut.FindAll("article.view-tile[draggable='true']"));
    }

    [Fact]
    public async Task DesktopPhotosBarOffersNewGalleryAndDownload()
    {
        await UseAsync("desktop", touch: false);
        RegisterPageServices(new PhotosHandler([Photo("one"), Photo("two")]));

        var cut = Render<ViewPage>();

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("article.view-tile").Count));
        cut.FindAll(".view-tile__select-control")[0].Click();

        var bar = cut.Find(".view-selection-toolbar");
        Assert.DoesNotContain("view-selection-toolbar--phone", bar.ClassList);
        Assert.Single(bar.QuerySelectorAll("button[aria-label*='Download']"));
        Assert.Equal(["Holidays", "New Gallery"], OpenGalleryMenu(cut));
        Assert.Single(cut.FindAll("button[aria-label='Create in Galleries']"));
    }

    [Fact]
    public async Task PhotosAndItsMonthIndexExcludeDocumentsByDefault()
    {
        await UseAsync("desktop", touch: false);
        var handler = new PhotosHandler([Photo("one")]);
        RegisterPageServices(handler);
        var cut = Render<ViewPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("article.view-tile")));

        foreach (var path in new[] { "/view/assets", "/view/assets/timeline-index" })
        {
            var request = handler.AssetQueries.First(uri => uri.AbsolutePath == path);
            var kinds = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(request.Query)["kind"];
            Assert.Equal("image,video", kinds.ToString());
        }
    }

    [Fact]
    public async Task PhotoRangesUseTheSharedMultiSelectAndRequeryBothTimelineAndIndex()
    {
        await UseAsync("desktop", touch: false);
        var handler = new PhotosHandler([Photo("one") with { PhotoRange = new("hdr", "jpeg", "ultra-hdr") }]);
        RegisterPageServices(handler);
        var cut = Render<ViewPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("article.view-tile")));
        Assert.Contains("HDR", cut.Find(".view-tile__surface").GetAttribute("aria-label") ?? "", StringComparison.Ordinal);
        var range = cut.FindComponents<BrowseMultiSelect>().Single(component => component.Instance.MenuKey == "range");
        await cut.InvokeAsync(() => range.Instance.SelectedValuesChanged.InvokeAsync(["hdr", "sdr"]));
        cut.WaitForAssertion(() =>
        {
            foreach (var path in new[] { "/view/assets", "/view/assets/timeline-index" })
            {
                var request = handler.AssetQueries.Last(uri => uri.AbsolutePath == path);
                var ranges = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(request.Query)["range"];
                Assert.Equal("hdr,sdr", ranges.ToString());
            }
        });
        var summary = cut.FindComponent<AppActiveFilterSummary>();
        Assert.Equal(2, summary.Instance.Items.Count);
        await cut.InvokeAsync(() => summary.Instance.Remove.InvokeAsync("range/hdr"));
        Assert.Equal("SDR", Assert.Single(summary.Instance.Items).Label);
    }

    [Fact]
    public async Task ConfirmingArchiveAfterTheSelectionWasClearedDoesNothingAndReportsNoSuccess()
    {
        await UseAsync("desktop", touch: false);
        var handler = new PhotosHandler([Photo("one"), Photo("two")]);
        RegisterPageServices(handler);
        var dialogs = Render<AppDialogHost>();
        var cut = Render<ViewPage>();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("article.view-tile").Count));
        cut.FindAll(".view-tile__select-control")[0].Click();

        await cut.InvokeAsync(() => cut.Find(".view-selection-toolbar").QuerySelectorAll("button").Single(button => button.TextContent.Trim() == "Archive").Click());
        dialogs.WaitForAssertion(() => Assert.Contains("Archive this item?", dialogs.Markup, StringComparison.Ordinal));

        // The selection is cleared while the question is open, so there is nothing left to archive.
        cut.Find(".view-selection-toolbar__close").Click();
        await dialogs.InvokeAsync(() => dialogs.FindAll("footer button").Single(button => button.TextContent.Trim() == "Archive").Click());

        dialogs.WaitForAssertion(() => Assert.DoesNotContain("Archive this item?", dialogs.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain(handler.Requests, request => request.EndsWith("/archive", StringComparison.Ordinal));
        Assert.Null(Services.GetRequiredService<ViewRibbonState>().Message);
    }

    [Fact]
    public async Task SectionNavigationKeepsGalleryEditingOnPhones()
    {
        await UseAsync("phone", touch: true);
        RegisterPageServices(new PhotosHandler([Photo("one")]));

        var cut = Render<ViewPage>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("article.view-tile")));
        Assert.Single(cut.FindAll("button[aria-label='Create in Galleries']"));
        // Dragging happens only inside Reorder mode, entered from the row's Manage menu.
        Assert.Empty(cut.FindAll(".media-section-shell__drag-handle"));
        Assert.NotEmpty(cut.FindAll("[aria-label^='Manage ']"));
    }

    [Fact]
    public async Task SectionNavigationOffersNoGalleryEditingOnATv()
    {
        await _device.InitialiseAsync(new DeviceContextSnapshot("television", "tv", false, FinePointer: true, Hover: true));
        RegisterPageServices(new PhotosHandler([Photo("one")]));

        var cut = Render<ViewPage>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("article.view-tile")));
        Assert.Empty(cut.FindAll("button[aria-label='Create in Galleries']"));
        Assert.Empty(cut.FindAll("[aria-label^='Manage ']"));
    }

    [Fact]
    public async Task OnAPhoneAPhotoTileMenuOffersMoveToTrashAndAsksBeforeMovingIt()
    {
        await UseAsync("phone", touch: true);
        var photo = Photo("one");
        var handler = new PhotosHandler([photo]);
        RegisterPageServices(handler);
        var dialogs = Render<AppDialogHost>();
        var cut = Render<ViewPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("article.view-tile")));

        cut.Find("[aria-label='More for one']").Click();
        var trash = cut.FindAll("[role='menuitem']").Single(item => item.TextContent.Trim() == "Trash");
        await cut.InvokeAsync(() => trash.Click());

        // It asks first and nothing has moved yet.
        dialogs.WaitForAssertion(() => Assert.Contains("Move this item to Trash?", dialogs.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain(handler.Requests, request => request.EndsWith("/trash", StringComparison.Ordinal));

        await dialogs.InvokeAsync(() => dialogs.FindAll("footer button").Single(button => button.TextContent.Trim() == "Move to Trash").Click());

        cut.WaitForAssertion(() => Assert.Contains(handler.Requests, request => request == $"POST /view/items/{photo.Id:D}/trash"));
    }

    [Fact]
    public async Task OnAPhoneAPhotoInAReadOnlyFolderOffersNoTrash()
    {
        await UseAsync("phone", touch: true);
        RegisterPageServices(new PhotosHandler([Photo("one", canTrash: false)]));
        var cut = Render<ViewPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("article.view-tile")));

        cut.Find("[aria-label='More for one']").Click();

        Assert.DoesNotContain(cut.FindAll("[role='menuitem']"), item => item.TextContent.Trim() == "Trash");
        Assert.Contains(cut.FindAll("[role='menuitem']"), item => item.TextContent.Trim() == "Archive");
    }

    [Fact]
    public async Task SectionNavigationKeepsGalleryEditingOnDesktop()
    {
        await UseAsync("desktop", touch: false);
        RegisterPageServices(new PhotosHandler([Photo("one")]));

        var cut = Render<ViewPage>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("article.view-tile")));
        Assert.Single(cut.FindAll("button[aria-label='Create in Galleries']"));
        // Dragging now happens only inside Reorder mode, entered from the row's Manage menu.
        Assert.NotEmpty(cut.FindAll("[aria-label^='Manage ']"));
    }

    [Fact]
    public async Task ArtworkCardsKeepTheirActionsInARowMenuBesideTheCardButton()
    {
        await UseAsync("desktop", touch: false);
        var asset = "one";

        var cut = Render<ArtworkJustifiedGallery<string>>(parameters => parameters
            .Add(gallery => gallery.Items, [asset])
            .Add(gallery => gallery.ItemKey, value => value)
            .Add(gallery => gallery.ImageUrl, _ => "/image")
            .Add(gallery => gallery.Width, _ => 1600)
            .Add(gallery => gallery.Height, _ => 1000)
            .Add(gallery => gallery.Title, value => value)
            .Add(gallery => gallery.RowActions, value => builder =>
            {
                builder.OpenComponent<AppRowMenu>(0);
                builder.AddAttribute(1, nameof(AppRowMenu.AriaLabel), $"Actions for {value}");
                builder.CloseComponent();
            }));

        var item = cut.Find(".artwork-justified-gallery__item");
        Assert.Contains("--artwork-gallery-aspect", item.GetAttribute("style"), StringComparison.Ordinal);
        Assert.Single(item.QuerySelectorAll("button.artwork-justified-gallery__card"));
        Assert.Single(item.QuerySelectorAll(".view-artwork-row-menu .app-row-menu__trigger"));
        Assert.Empty(cut.FindAll(".artwork-justified-gallery__card .app-row-menu__trigger"));
    }

    [Fact]
    public async Task PanoramaArtworkKeepsItsWidthCapWhenItCarriesARowMenu()
    {
        await UseAsync("desktop", touch: false);

        var cut = Render<ArtworkJustifiedGallery<string>>(parameters => parameters
            .Add(gallery => gallery.Items, ["wide", "normal"])
            .Add(gallery => gallery.ItemKey, value => value)
            .Add(gallery => gallery.ImageUrl, _ => "/image")
            .Add(gallery => gallery.Width, value => value == "wide" ? 4000 : 1600)
            .Add(gallery => gallery.Height, _ => 1000)
            .Add(gallery => gallery.Title, value => value)
            .Add(gallery => gallery.RowActions, value => builder => { }));

        var items = cut.FindAll(".artwork-justified-gallery__item");
        Assert.Contains("artwork-justified-gallery__item--panorama", items[0].ClassList);
        Assert.DoesNotContain("artwork-justified-gallery__item--panorama", items[1].ClassList);
        var css = File.ReadAllText(Path.Combine(RepoRoot, "src", "MediaEngine.Web", "wwwroot", "app.css"));
        Assert.Contains(".artwork-justified-gallery__item--panorama {" + Environment.NewLine + "    max-width: min(100%, 32rem);", css, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ArtworkCardsWithoutRowActionsStayPlainButtons()
    {
        await UseAsync("desktop", touch: false);

        var cut = Render<ArtworkJustifiedGallery<string>>(parameters => parameters
            .Add(gallery => gallery.Items, ["one"])
            .Add(gallery => gallery.ItemKey, value => value)
            .Add(gallery => gallery.ImageUrl, _ => "/image")
            .Add(gallery => gallery.Width, _ => 1600)
            .Add(gallery => gallery.Height, _ => 1000)
            .Add(gallery => gallery.Title, value => value));

        Assert.Empty(cut.FindAll(".artwork-justified-gallery__item"));
        Assert.Single(cut.FindAll("button.artwork-justified-gallery__card"));
    }

    [Fact]
    public async Task FilterTabsAreARoleTablistWithoutAFixedMinimumWidth()
    {
        await UseAsync("phone", touch: true);

        var cut = Render<AppDiscoveryFilterBar>(parameters => parameters
            .Add(bar => bar.QuickFilters, builder =>
            {
                builder.OpenElement(0, "button");
                builder.AddAttribute(1, "class", "app-discovery-filter__tab is-active");
                builder.AddContent(2, "All");
                builder.CloseElement();
            }));

        Assert.Single(cut.FindAll(".app-discovery-filter__tabs[role='tablist']"));
        var pageStyles = File.ReadAllText(Path.Combine(RepoRoot, "src", "MediaEngine.Web", "Components", "Pages", "ViewPage.razor.css"));
        Assert.DoesNotContain("min-width: 440px", pageStyles, StringComparison.Ordinal);
        var barStyles = File.ReadAllText(Path.Combine(RepoRoot, "src", "MediaEngine.Web", "Components", "Shared", "AppDiscoveryFilterBar.razor.css"));
        Assert.Contains("@media(max-width:1050px){.app-discovery-filter{grid-template-columns:minmax(0,1fr)}.app-discovery-filter__controls{justify-content:flex-end;min-width:0}.app-discovery-filter__tabs{flex:1;min-width:0}", barStyles, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChipRowScrollsTheActiveChipIntoViewOnlyWhenTheActiveKeyChanges()
    {
        await UseAsync("phone", touch: true);
        var module = JSInterop.SetupModule("./js/scroll-edge-hint.js");
        module.Mode = JSRuntimeMode.Loose;

        var cut = Render<AppDiscoveryFilterBar>(parameters => parameters.Add(bar => bar.ActiveKey, "all"));
        Assert.Single(module.Invocations["showActive"]);

        cut.Render(parameters => parameters.Add(bar => bar.ActiveKey, "all").Add(bar => bar.HasActiveAdvancedFilters, true));
        Assert.Single(module.Invocations["showActive"]);

        cut.Render(parameters => parameters.Add(bar => bar.ActiveKey, "favorites"));
        Assert.Equal(2, module.Invocations["showActive"].Count());
    }

    [Fact]
    public void PhoneChipRowAndTouchSizingLiveInAppCss()
    {
        var css = File.ReadAllText(Path.Combine(RepoRoot, "src", "MediaEngine.Web", "wwwroot", "app.css"));

        Assert.Contains("html[data-form-factor=\"phone\"] .app-discovery-filter__tabs {", css, StringComparison.Ordinal);
        Assert.Contains(":root:root:root .app-discovery-filter__tab,", css, StringComparison.Ordinal);
        Assert.Contains(":root:root .view-select-toggle,", css, StringComparison.Ordinal);
        Assert.Contains(":root:root .maplibregl-ctrl-group button,", css, StringComparison.Ordinal);
        Assert.Contains(":root:root .view-selection-toolbar--phone {", css, StringComparison.Ordinal);
        Assert.Contains("var(--tl-bottom-dock-height, 0px)", css, StringComparison.Ordinal);
    }

    [Fact]
    public void LightboxSwipesBetweenPhotosOnlyForTouchAtFitZoom()
    {
        var script = File.ReadAllText(Path.Combine(RepoRoot, "src", "MediaEngine.Web", "wwwroot", "js", "media-viewer.js"));

        Assert.Contains("finishSwipe", script, StringComparison.Ordinal);
        Assert.Contains("event.pointerType !== 'mouse'", script, StringComparison.Ordinal);
        Assert.Contains("state.scale > 1", script, StringComparison.Ordinal);
        Assert.Contains(".media-viewer__navigate--next", script, StringComparison.Ordinal);
        Assert.Contains(".media-viewer__navigate--previous", script, StringComparison.Ordinal);
    }

    /// <summary>Opens the selection bar's Gallery menu and returns the labels of the items it offers.</summary>
    private static List<string> OpenGalleryMenu(IRenderedComponent<IComponent> cut)
    {
        cut.Find("[aria-label='Add selected items to a Gallery']").Click();
        return cut.FindAll("[role='menuitem']").Select(item => item.TextContent.Trim()).ToList();
    }

    [Theory]
    [InlineData("desktop")]
    [InlineData("phone")]
    public async Task ImmersiveTimelineStartsAtMediumWithSharedPlaceAndCollapsibleNavigation(string mode)
    {
        await UseAsync(mode, touch: mode == "phone");
        var photos = Enumerable.Range(0, 32).Select(index => Photo($"Trip {index}") with
        {
            Width = new[] { 1800, 1050, 1600, 1150, 1550, 1050, 1600, 1900 }[index % 8],
            Height = 1100,
            CapturedAt = new DateTimeOffset(2026, 8, 16 - index / 8, 16 - index % 8, 0, 0, TimeSpan.Zero),
            LocationName = new[] { "Positano, Italy", "Capri, Italy", "Amalfi, Italy", "Rome, Italy" }[index / 8]
        }).ToArray();
        photos[^1] = photos[^1] with { LocationName = null };
        RegisterPageServices(new PhotosHandler(photos));
        Services.GetRequiredService<NavigationManager>().NavigateTo("/view");
        var cut = Render<ViewPage>();
        cut.WaitForElement(".view-immersive .view-tile");
        var slider = cut.Find(".photo-zoom input[type=range]");
        Assert.Equal("1", slider.GetAttribute("value"));
        Assert.Equal("Medium", slider.GetAttribute("aria-valuetext"));
        Assert.Single(cut.FindAll(".view-immersive.view-density--comfortable"));
        Assert.Single(cut.FindAll(".photo-track[role=slider]"));
        Assert.Equal(3, cut.FindAll(".view-day-place").Count);
        Assert.Single(cut.FindAll(".media-section-shell--collapsed"));
        if (Environment.GetEnvironmentVariable("TUVIMA_PHOTO_FIXTURES") is { Length: > 0 } directory)
        {
            File.WriteAllText(Path.Combine(directory, mode + ".html"), cut.Markup);
        }
        cut.Find(".photo-title button").Click();
        Assert.Empty(cut.FindAll(".media-section-shell--collapsed"));
    }

    private void RegisterPageServices(PhotosHandler handler)
    {
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        var api = new EngineApiClient(http, NullLogger<EngineApiClient>.Instance);
        Services.AddSingleton<IEngineApiClient>(api);
        Services.AddScoped<ActiveProfileAccessor>();
        var session = new ActiveProfileSessionService(JSInterop.JSRuntime, api);
        Services.AddSingleton(session);
        Services.AddSingleton(new UIOrchestratorService(
            api,
            new UniverseStateContainer(),
            session,
            new ConfigurationBuilder().Build(),
            NullLogger<UIOrchestratorService>.Instance));
        Services.AddSingleton<ViewWorkspaceService>();
        Services.AddSingleton<ViewAssetDragService>();
        Services.AddSingleton(new ViewMediaGrantService(new byte[32], TimeSpan.FromMinutes(1)));
    }

    private static ViewGalleryDto Gallery() =>
        new(GalleryId, Guid.NewGuid(), Guid.NewGuid(), "Holidays", null, MediaEngine.Domain.PersonalMedia.ViewGalleryKind.Manual, null, null, 0, 4, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MediaEngine.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Could not locate repository root.");
    }

    private sealed class PhotosHandler(IReadOnlyList<LocalAssetDto> photos) : HttpMessageHandler
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _requests = new();

        /// <summary>Every request the page made, as "METHOD /path".</summary>
        public IReadOnlyCollection<string> Requests => _requests;
        public System.Collections.Concurrent.ConcurrentQueue<Uri> AssetQueries { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _requests.Enqueue($"{request.Method} {request.RequestUri!.AbsolutePath}");
            AssetQueries.Enqueue(request.RequestUri);
            var json = request.RequestUri!.AbsolutePath switch
            {
                "/profiles" => "[]",
                "/view/preferences" => "{\"profile_id\":\"00000000-0000-0000-0000-000000000001\",\"scope\":1,\"scope_profile_id\":null,\"timeline_density\":1,\"viewer_info_open\":true,\"updated_at\":null}",
                "/view/scopes" => "{\"scope\":{\"kind\":1,\"profile_id\":\"00000000-0000-0000-0000-000000000001\",\"was_fallback\":false},\"available_scopes\":[{\"kind\":1,\"profile_id\":\"00000000-0000-0000-0000-000000000001\",\"label\":\"Mine\",\"avatar_color\":null,\"avatar_url\":null}],\"can_browse_other_people\":false,\"can_view_documents\":true}",
                "/view/assets" => JsonSerializer.Serialize(new ViewAssetTimelinePageDto(photos, null, false)),
                "/view/assets/timeline-index" => "{\"buckets\":[]}",
                "/view/galleries" => JsonSerializer.Serialize(new ViewGalleryListResponse([Gallery()], [])),
                _ => "{\"owned\":[],\"shared_with_you\":[]}",
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
        }
    }
}
