using System.Text.RegularExpressions;
using Bunit;
using MediaEngine.Contracts.Details;
using MediaEngine.Web.Components.Cinematic;
using MediaEngine.Web.Components.Details;
using MediaEngine.Web.Components.Shared;
using MediaEngine.Web.Models.ViewDTOs;
using MediaEngine.Web.Services.Theming;
using MediaEngine.Web.Tests.Support;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

public sealed class DetailsPhoneTests : AsyncBunitContext
{
    private static readonly string RepoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
    private readonly DeviceContextService _device = new(EngineApiClientStub.CreateDefault());

    public DetailsPhoneTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton(_device);
    }

    private Task UseAsync(string formFactor) =>
        _device.InitialiseAsync(new DeviceContextSnapshot(
            formFactor == "phone" ? "mobile" : "web",
            formFactor,
            formFactor != "desktop",
            FinePointer: formFactor == "desktop",
            Hover: formFactor == "desktop"));

    private static DetailAction Action(string key, string label, string icon, bool primary = false) => new()
    {
        Key = key,
        Label = label,
        Icon = icon,
        IsPrimary = primary,
    };

    private static readonly DetailAction[] OverflowActions =
    [
        Action("status-complete", "Mark as watched", "check"),
        Action("status-history", "Viewing history", "history"),
    ];

    [Fact]
    public async Task PhoneHeroKeepsOnePrimaryActionAndNamesEachRoundIcon()
    {
        await UseAsync("phone");

        var hero = Render<DetailHeroContent>(parameters => parameters
            .Add(content => content.Title, "The Quiet Crossing")
            .Add(content => content.MetadataContent, (RenderFragment)(builder =>
            {
                builder.OpenElement(0, "div");
                builder.AddAttribute(1, "class", "tl-detail-metadata-stack");
                builder.OpenElement(2, "div");
                builder.AddAttribute(3, "class", "tl-detail-watch-metadata-row tl-detail-watch-metadata-row--facts");
                builder.OpenElement(4, "span");
                builder.AddAttribute(5, "class", "tl-detail-watch-metadata-item");
                builder.AddContent(6, "2024");
                builder.CloseElement();
                builder.OpenElement(7, "span");
                builder.AddAttribute(8, "class", "tl-detail-watch-metadata-item");
                builder.AddContent(9, "45m");
                builder.CloseElement();
                builder.CloseElement();
                builder.CloseElement();
            }))
            .Add(content => content.ActionContent, (RenderFragment)(builder =>
            {
                builder.OpenComponent<HeroActionRow>(0);
                builder.AddComponentParameter(1, nameof(HeroActionRow.PrimaryActions), (IReadOnlyList<DetailAction>)[Action("watch", "Watch", "play_arrow", primary: true)]);
                builder.AddComponentParameter(2, nameof(HeroActionRow.SecondaryActions), (IReadOnlyList<DetailAction>)[Action("my-list", "Add to My List", "add")]);
                builder.AddComponentParameter(3, nameof(HeroActionRow.OverflowActions), (IReadOnlyList<DetailAction>)OverflowActions);
                builder.CloseComponent();
            })));

        // Facts are separate chip items (the phone CSS lets them wrap), identity comes first and actions follow the facts.
        Assert.Equal(2, hero.FindAll(".tl-detail-watch-metadata-item").Count);
        var order = hero.FindAll(".tl-detail-hero__identity, .tl-detail-metadata-stack, .tl-detail-actions").Select(element => element.ClassName ?? string.Empty).ToList();
        Assert.Contains("tl-detail-hero__identity", order[0]);
        Assert.Contains("tl-detail-metadata-stack", order[1]);
        Assert.Contains("tl-detail-actions", order[2]);

        // One primary button; every round icon carries the short name the phone layout prints under it.
        Assert.Single(hero.FindAll(".tl-detail-primary-actions .tl-detail-action--primary"));
        var circles = hero.FindAll(".tl-detail-secondary-actions .hero-icon-circle");
        Assert.Contains(circles, circle => circle.GetAttribute("data-phone-label") == "My List");
        Assert.Contains(circles, circle => circle.GetAttribute("aria-label") == "More actions");
    }

    [Fact]
    public async Task MoreMenuOpensASheetOnPhoneListingTheSameActions()
    {
        await UseAsync("phone");
        DetailAction? chosen = null;
        var menu = Render<OverflowActionMenu>(parameters => parameters
            .Add(component => component.Actions, OverflowActions)
            .Add(component => component.ButtonClass, "hero-icon-circle")
            .Add(component => component.UsePlaybackGlyph, true)
            .Add(component => component.OnActionSelected, EventCallback.Factory.Create<DetailAction>(this, action => chosen = action)));

        var trigger = menu.Find("button.hero-icon-circle");
        Assert.Equal("dialog", trigger.GetAttribute("aria-haspopup"));
        Assert.Empty(menu.FindAll("dialog"));

        trigger.Click();

        Assert.Contains("app-native-dialog--sheet", menu.Find("dialog").ClassName);
        var items = menu.FindAll("[role='menuitem']");
        Assert.Equal(OverflowActions.Select(action => action.Label), items.Select(item => item.TextContent.Trim()));

        await items[1].ClickAsync(new());

        Assert.Equal("status-history", chosen?.Key);
        menu.WaitForAssertion(() => Assert.Empty(menu.FindAll("dialog")));
    }

    [Fact]
    public async Task PhoneMoreSheetHasTheEditItem_AndNoQuietLine()
    {
        await UseAsync("phone");
        DetailAction[] actions = [.. OverflowActions, Action("edit", "Edit this show", "edit")];
        var menu = Render<OverflowActionMenu>(parameters => parameters
            .Add(component => component.Actions, actions)
            .Add(component => component.ButtonClass, "hero-icon-circle"));

        menu.Find("button.hero-icon-circle").Click();

        var labels = menu.FindAll("[role='menuitem']").Select(item => item.TextContent.Trim()).ToList();
        Assert.Contains("Edit this show", labels);
        Assert.DoesNotContain("Edit on a computer", menu.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PhoneMoreMenuThatHoldsOnlyEditIsDrawn()
    {
        await UseAsync("phone");
        var menu = Render<OverflowActionMenu>(parameters => parameters
            .Add(component => component.Actions, [Action("edit", "Edit this show", "edit")]));

        menu.Find("button[aria-label='More actions']").Click();

        Assert.Contains(menu.FindAll("[role='menuitem']"), item => item.TextContent.Contains("Edit this show"));
    }

    [Fact]
    public async Task DesktopWithAMouseKeepsTheEditItemInTheMoreMenu()
    {
        await UseAsync("desktop");
        var menu = Render<OverflowActionMenu>(parameters => parameters
            .Add(component => component.Actions, [Action("edit", "Edit this show", "edit")]));

        menu.Find("button[aria-label='More actions']").Click();

        Assert.Contains(menu.FindAll("[role='menuitem']"), item => item.TextContent.Contains("Edit this show"));
    }

    [Fact]
    public async Task TabletMoreMenuHasTheEditEntry_AndNoQuietLine()
    {
        await UseAsync("tablet");
        var onlyEdit = Render<OverflowActionMenu>(parameters => parameters
            .Add(component => component.Actions, [Action("edit", "Edit this show", "edit")]));
        onlyEdit.Find("button[aria-label='More actions']").Click();
        Assert.Contains(onlyEdit.FindAll("[role='menuitem']"), item => item.TextContent.Contains("Edit this show"));

        var mixed = Render<OverflowActionMenu>(parameters => parameters
            .Add(component => component.Actions, [.. OverflowActions, Action("edit", "Edit this show", "edit")]));
        mixed.Find("button[aria-label='More actions']").Click();

        var labels = mixed.FindAll("[role='menuitem']").Select(item => item.TextContent.Trim()).ToList();
        Assert.Contains("Edit this show", labels);
    }

    [Fact]
    public async Task MoreMenuKeepsThePopoverOnDesktop()
    {
        await UseAsync("desktop");
        var menu = Render<OverflowActionMenu>(parameters => parameters
            .Add(component => component.Actions, OverflowActions)
            .Add(component => component.ButtonClass, "hero-icon-circle"));

        var trigger = menu.Find("button.hero-icon-circle");
        Assert.Equal("menu", trigger.GetAttribute("aria-haspopup"));

        trigger.Click();

        Assert.Empty(menu.FindAll("dialog"));
        Assert.Equal(OverflowActions.Length, menu.FindAll("[role='menuitem']").Count);
    }

    [Fact]
    public async Task SectionTabsAttachTheEdgeHintAndBringTheActiveTabIntoView()
    {
        var module = JSInterop.SetupModule("./js/scroll-edge-hint.js");
        module.Mode = JSRuntimeMode.Loose;
        await UseAsync("phone");
        IReadOnlyList<SurfaceTabItem> items =
        [
            new("overview", "Overview", AppMaterialIcons.Outlined.SpaceDashboard),
            new("cast", "Cast", AppMaterialIcons.Outlined.People),
            new("credits", "Credits", AppMaterialIcons.Outlined.Badge),
            new("details", "Details", AppMaterialIcons.Outlined.Info),
        ];

        var bar = Render<SurfaceTabBar>(parameters => parameters
            .Add(component => component.Items, items)
            .Add(component => component.ActiveKey, "overview"));

        Assert.Single(module.Invocations, invocation => invocation.Identifier == "attach");
        Assert.Equal(1, module.Invocations.Count(invocation => invocation.Identifier == "showActive"));

        bar.Render(parameters => parameters.Add(component => component.ActiveKey, "details"));

        Assert.Equal(2, module.Invocations.Count(invocation => invocation.Identifier == "showActive"));
        Assert.Single(module.Invocations, invocation => invocation.Identifier == "attach");
        Assert.Equal("[aria-selected=\"true\"]", module.Invocations.Last(invocation => invocation.Identifier == "showActive").Arguments[1]);
    }

    [Fact]
    public void CreditsGridKeepsItsDesktopColumnsAndHasAPhoneOverride()
    {
        var detailPage = Read("src/MediaEngine.Web/Components/Details/DetailPage.razor.css");
        var appCss = Read("src/MediaEngine.Web/wwwroot/app.css");

        // The desktop rule has a 24rem minimum column, which cannot fit a 360px screen.
        Assert.Contains("::deep .tl-media-overview-credits-list--video {", detailPage);
        Assert.Contains("minmax(24rem, 1fr)", detailPage);

        var phoneRule = RuleFor(appCss, "html[data-form-factor=\"phone\"] .tl-detail-page .tl-media-overview-credits-list--video");
        Assert.Contains("grid-template-columns: minmax(0, 1fr)", phoneRule);
    }

    [Fact]
    public void PhoneDetailRulesAreScopedToThePhoneFormFactor()
    {
        var appCss = Read("src/MediaEngine.Web/wwwroot/app.css");
        var marker = appCss.IndexOf("/* Details page, phone pass", StringComparison.Ordinal);
        Assert.True(marker > 0, "The phone details block is missing from app.css.");
        var block = Regex.Replace(appCss[marker..], @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);

        // No media-query or unscoped rule may slip into the phone block: tablet, desktop and non-detail pages keep their own layout.
        var selectors = block
            .Split('{')
            .Select(part => part.Split('}').Last().Trim())
            .Where(part => part.Length > 0);
        foreach (var selector in selectors)
        {
            foreach (var single in selector.Split(',').Select(part => part.Trim()).Where(part => part.Length > 0))
            {
                var scoped = single.StartsWith("html[data-form-factor=\"phone\"] .tl-detail-page", StringComparison.Ordinal)
                    || single.StartsWith(".tl-detail-more-sheet", StringComparison.Ordinal);
                Assert.True(scoped, $"Unscoped selector in the phone details block: {single}");
            }
        }

        // The hero shrinks to its content through a variable the phone block sets and the shared hero surface reads.
        Assert.Contains("--cinematic-hero-phone-min-height", appCss);
        Assert.Contains("var(--cinematic-hero-phone-min-height, 100svh)", Read("src/MediaEngine.Web/Components/Cinematic/CinematicHeroSurface.razor.css"));
    }

    [Fact]
    public void PhoneFactsWrapAtASmallSizeAndGenresAreSmallPills()
    {
        var appCss = Read("src/MediaEngine.Web/wwwroot/app.css");

        // The hero's own scoped rule keeps the facts on one line (nowrap, 16 px); the phone rule must be at least as specific and wrap them (issue 1261).
        var facts = RuleFor(appCss, "html[data-form-factor=\"phone\"] .tl-detail-page .tl-detail-hero:not(.tl-detail-hero--person) .tl-detail-metadata-row,");
        Assert.Contains("flex-wrap: wrap", facts);
        Assert.Contains("max-width: 100%", facts);
        Assert.Contains("font-size: var(--tl-font-size-xs)", facts);

        // Genre pills: a 44 px tap box with a small visible pill drawn inside it.
        var genre = RuleFor(appCss, "html[data-form-factor=\"phone\"] .tl-detail-page .tl-detail-hero-genre {");
        Assert.Contains("font-size: var(--tl-font-size-xs)", genre);
        var pill = RuleFor(appCss, "html[data-form-factor=\"phone\"] .tl-detail-page .tl-detail-hero-genre::before");
        Assert.Contains("inset: 9px 0", pill);
    }

    [Fact]
    public void PhoneActionsReserveFirstRowForPlaybackAndLabelUtilitiesBelow()
    {
        var appCss = Read("src/MediaEngine.Web/wwwroot/app.css");

        var row = RuleFor(appCss, "html[data-form-factor=\"phone\"] .tl-detail-page .tl-detail-actions {");
        Assert.Contains("flex-direction: column", row);
        Assert.Contains("--tl-control-height-lg: 48px", row);
        Assert.Contains("flex-wrap: nowrap", row);
        Assert.Contains("max-width: 100%", row);

        // The main button gives up its 180 px desktop minimum so it can never be wider than the screen (issue 1261). Its rule lives with the shared hero row.
        var rowCss = Read("src/MediaEngine.Web/Components/Details/HeroActionRow.razor.css");
        Assert.Contains("html[data-form-factor=\"phone\"] .tl-detail-actions ::deep .tl-detail-action--primary { flex:1 1 auto; width:100%; min-width:0; max-width:100%;", rowCss);

        var names = RuleFor(appCss, "html[data-form-factor=\"phone\"] .tl-detail-page .tl-detail-actions .tl-detail-secondary-actions .app-icon-button__label");
        Assert.Contains("display: block", names);
    }

    [Fact]
    public void DetailPageDrawsTheHeroBeforeTheRestOfThePage()
    {
        // Hero first (issue 1262): everything under the hero and tabs waits for the render after the first.
        var page = Read("src/MediaEngine.Web/Components/Details/DetailPage.razor");
        var gate = page.IndexOf("<DetailBody>", StringComparison.Ordinal);
        Assert.True(gate > 0, "The below-the-hero gate is missing from DetailPage.razor.");
        Assert.True(page.IndexOf("<DetailHero Model=", StringComparison.Ordinal) < gate, "The hero must be drawn before the gate.");
        Assert.True(page.IndexOf("<DetailTabs ", StringComparison.Ordinal) < gate, "The tabs must be drawn before the gate.");
        Assert.True(page.IndexOf("tl-detail-body", StringComparison.Ordinal) > gate, "The page body must sit behind the gate.");
        Assert.True(page.IndexOf("</DetailBody>", StringComparison.Ordinal) > page.IndexOf("tl-detail-body", StringComparison.Ordinal));
        Assert.DoesNotContain("_belowHeroReady", Read("src/MediaEngine.Web/Components/Details/DetailPage.razor.cs"));
    }

    private static string Read(string relativePath) => File.ReadAllText(Path.Combine(RepoRoot, relativePath));

    private static string RuleFor(string css, string selector)
    {
        var start = css.IndexOf(selector, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Rule not found: {selector}");
        var open = css.IndexOf('{', start);
        var close = css.IndexOf('}', open);
        return css[(open + 1)..close];
    }
}
