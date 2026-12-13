using Bunit;
using MediaEngine.Web.Components.MediaHub;
using MediaEngine.Web.Components.Shared;
using MediaEngine.Web.Models.ViewDTOs;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Navigation;
using MediaEngine.Web.Tests.Support;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

/// <summary>
/// The Settings menu as one flat list of pages (flat-menu spec D3, D40, D45): what the builder produces for each kind of
/// person, how the shell draws the rows, and that the phone page selector lists the same pages.
/// </summary>
public sealed class SettingsMenuTreeTests : AsyncBunitContext
{
    public SettingsMenuTreeTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton<IEngineApiClient>(EngineApiClientStub.CreateDefault());
    }

    [Fact]
    public void ServerAdministrator_GetsTheGroupsInOrder_AndEveryRowHasAnIcon()
    {
        // Personal, Library and Server come first, in that order; Developer Tools follow, as before.
        var groups = SettingsMenuBuilder.Build(Context(administrator: true));

        Assert.Equal(["Personal", "Library", "Server", "Developer"], groups.Select(group => group.Label));
        var rows = Flatten(groups).ToArray();
        Assert.All(rows, row => Assert.False(string.IsNullOrWhiteSpace(row.Icon), row.Label));
    }

    [Fact]
    public void EveryRow_IsAPageWithNoChildren_AndOpensItsFirstTab()
    {
        var groups = SettingsMenuBuilder.Build(Context(administrator: true));

        Assert.All(Flatten(groups), row => Assert.True(row.Children is null || row.Children.Count == 0, row.Label));
        Assert.Equal(
            ["My profile", "Security & Devices", "Household"],
            groups[0].Items.Select(row => row.Label));
        Assert.Equal(["Libraries", "Playback", "Live TV"], groups.Single(group => group.Label == "Library").Items.Select(row => row.Label));
        Assert.Equal(
            ["Activity", "General", "Sign-ins & households", "Network & Remote Access", "Local AI", "Connections", "Plugins", "Integrations", "Backups", "System"],
            groups.Single(group => group.Label == "Server").Items.Select(row => row.Label));
        Assert.Equal(["Developer Tools"], groups.Single(group => group.Label == "Developer").Items.Select(row => row.Label));

        Assert.Equal("/settings/overview", Flatten(groups).Single(row => row.Label == "My profile").Route);
        Assert.Equal("/settings/household", Flatten(groups).Single(row => row.Label == "Household").Route);
        Assert.Equal("/settings/libraries", Flatten(groups).Single(row => row.Label == "Libraries").Route);
        Assert.Equal("/settings/general", Flatten(groups).Single(row => row.Label == "General").Route);
        Assert.Equal("/settings/backups", Flatten(groups).Single(row => row.Label == "Backups").Route);
        Assert.Equal("/settings/system", Flatten(groups).Single(row => row.Label == "System").Route);
        Assert.Equal("/settings/ai/status", Flatten(groups).Single(row => row.Label == "Local AI").Route);
        Assert.Equal("/settings/integrations", Flatten(groups).Single(row => row.Label == "Integrations").Route);
        Assert.DoesNotContain(Flatten(groups), row => row.Label is "Preferences" or "Users" or "Features" or "Providers" or "Tools and requirements");
    }

    [Fact]
    public void APageStaysLitOnAllItsTabs_AndOnThePagesBeneathThem()
    {
        var groups = SettingsMenuBuilder.Build(Context(administrator: true));

        var libraries = Flatten(groups).Single(row => row.Label == "Libraries");
        Assert.False(libraries.Exact);
        Assert.Contains("/settings/libraries", libraries.ActiveRoutes!);
        Assert.DoesNotContain("/settings/matching", libraries.ActiveRoutes!);
        Assert.Equal("/settings/connections", Flatten(groups).Single(row => row.Label == "Connections").Route);
        Assert.Contains("/settings/review", libraries.ActiveRoutes!);
        Assert.Contains("/settings/rules", libraries.ActiveRoutes!);

        var profiles = Flatten(groups).Single(row => row.Label == "Household");
        Assert.Contains("/settings/household", profiles.ActiveRoutes!);
    }

    [Fact]
    public void ProfileRow_StandsForTheBareSettingsAddress()
    {
        var profile = Flatten(SettingsMenuBuilder.Build(Context(administrator: true))).Single(row => row.Label == "My profile");
        Assert.Contains("=/settings", profile.ActiveRoutes!);
    }

    [Fact]
    public void Member_GetsOnlyPersonal_AndKidsGetsOnlyProfile()
    {
        var member = SettingsMenuBuilder.Build(Context(administrator: false));
        Assert.Equal(["Personal"], member.Select(group => group.Label));
        // A member has no Household row in any menu (profile-and-household D7).
        Assert.Equal(["My profile", "Security & Devices"], member[0].Items.Select(row => row.Label));

        var kids = SettingsMenuBuilder.Build(Context(administrator: false) with { RestrictedProfile = true });
        Assert.Equal(["Personal"], kids.Select(group => group.Label));
        Assert.Equal(["My profile"], kids[0].Items.Select(row => row.Label));
    }

    [Fact]
    public void UsersAndHouseholds_IsInTheMenuOnlyForTheServerAdministrator()
    {
        var member = Flatten(SettingsMenuBuilder.Build(Context(administrator: false))).Select(row => row.Label).ToArray();
        Assert.DoesNotContain("Sign-ins & households", member);
        Assert.DoesNotContain("Integrations", member);

        var server = Flatten(SettingsMenuBuilder.Build(Context(administrator: true))).ToArray();
        var users = server.Single(row => row.Label == "Sign-ins & households");
        Assert.Equal("/settings/access/users", users.Route);
        Assert.Contains("/settings/access", users.ActiveRoutes!);
        Assert.Equal("/settings/household", server.Single(row => row.Label == "Household").Route);
    }

    [Fact]
    public void NeedsReviewCount_ShowsOnlyThePillOnLibraries_AndRecentlyAddedIsNotInTheMenu()
    {
        var groups = SettingsMenuBuilder.Build(Context(administrator: true) with { ReviewCount = 3 });

        var libraries = Flatten(groups).Single(row => row.Label == "Libraries");
        Assert.Equal(MediaSectionAttentionLevel.None, libraries.Attention);
        Assert.Equal("3", libraries.Meta);
        Assert.True(libraries.MetaIsNotification);
        Assert.DoesNotContain(Flatten(groups), row => row.Label == "Recently Added");
        Assert.Equal(MediaSectionAttentionLevel.None, Flatten(groups).Single(row => row.Label == "System").EffectiveAttention);
    }

    [Fact]
    public void LocalAiBlocked_WithAnAiFeatureOn_RequestsSetup_ButOtherPagesStayUnshaded()
    {
        var groups = SettingsMenuBuilder.Build(Context(administrator: true) with { LocalAiBlocked = true });

        var localAi = Flatten(groups).Single(row => row.Label == "Local AI");
        Assert.Equal(MediaSectionAttentionLevel.Blocked, localAi.Attention);
        Assert.Equal("Setup needed", localAi.AttentionLabel);
        Assert.Equal(MediaSectionAttentionLevel.Blocked, groups.Single(group => group.Label == "Server").Items.Max(row => row.EffectiveAttention));
        Assert.Equal(MediaSectionAttentionLevel.None, Flatten(groups).Single(row => row.Label == "System").EffectiveAttention);
        Assert.Equal(MediaSectionAttentionLevel.None, Flatten(groups).Single(row => row.Label == "Libraries").EffectiveAttention);
    }

    [Fact]
    public void LocalAiBlocked_WithNoAiFeatureSwitchedOn_IsNeverRed()
    {
        var groups = SettingsMenuBuilder.Build(Context(administrator: true) with { LocalAiBlocked = true, AiFeaturesOn = false });

        var localAi = Flatten(groups).Single(row => row.Label == "Local AI");
        Assert.Equal(MediaSectionAttentionLevel.None, localAi.EffectiveAttention);
        Assert.Null(localAi.AttentionLabel);
    }

    [Fact]
    public void OnAPhoneOrTablet_AdministratorPagesAreDiscoverable()
    {
        var groups = SettingsMenuBuilder.Build(Context(administrator: true) with { IsMobile = true });

        var labels = Flatten(groups).Select(row => row.Label).ToArray();
        Assert.Contains("Local AI", labels);
        Assert.Contains("Plugins", labels);
        Assert.Contains("Integrations", labels);
        // Settings alignment D13: Developer Tools are open to administrators on a phone, so the area is listed.
        Assert.Contains(groups, group => group.Label is "Developer");
        Assert.Contains(SettingsMenuBuilder.BuildPhoneSelector(groups), group => group.Label is "Developer");
    }

    [Fact]
    public void LocalAiBlocked_OnAPhone_DrawsNoShading()
    {
        var groups = SettingsMenuBuilder.Build(Context(administrator: true) with { LocalAiBlocked = true, IsMobile = true });

        Assert.All(Flatten(groups), row => Assert.Equal(MediaSectionAttentionLevel.None, row.EffectiveAttention));
    }

    [Fact]
    public void NothingWaiting_MeansNoShading()
    {
        var groups = SettingsMenuBuilder.Build(Context(administrator: true));

        Assert.All(Flatten(groups), row => Assert.Equal(MediaSectionAttentionLevel.None, row.EffectiveAttention));
    }

    [Fact]
    public void OnAPhone_RowsArePlain_AndOnlyPagesOfferedOnAPhoneAreListed()
    {
        var groups = SettingsMenuBuilder.Build(Context(administrator: true) with { ReviewCount = 3, IsMobile = true });
        var labels = Flatten(groups).Select(row => row.Label).ToArray();

        Assert.All(Flatten(groups), row => Assert.Equal(MediaSectionAttentionLevel.None, row.EffectiveAttention));
        Assert.Contains("Developer Tools", labels);
        Assert.DoesNotContain("Recently Added", labels);
        Assert.Contains("Libraries", labels);
        Assert.Contains("Playback", labels);
    }

    [Fact]
    public void FeatureSwitchedOff_HidesTheRow()
    {
        var groups = SettingsMenuBuilder.Build(Context(administrator: true) with
        {
            IsSectionEnabled = section => section != SettingsSection.LocalAi,
        });

        var labels = Flatten(groups).Select(row => row.Label).ToArray();
        Assert.DoesNotContain("Local AI", labels);
        Assert.Contains("Plugins", labels);
        Assert.Contains("Developer Tools", labels);
    }

    [Fact]
    public void PhoneSelector_ListsTheSamePagesAsTheDesktopMenu_OneLineEach()
    {
        var groups = SettingsMenuBuilder.Build(Context(administrator: true));
        var selector = SettingsMenuBuilder.BuildPhoneSelector(groups);

        Assert.Equal(groups.Select(group => group.Label), selector.Select(group => group.Label));
        Assert.Equal(
            Flatten(groups).Select(row => row.Route),
            selector.SelectMany(group => group.Options).Select(option => option.Route));
        Assert.Equal(
            Flatten(groups).Select(row => row.Label),
            selector.SelectMany(group => group.Options).Select(option => option.Label));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PhoneSelector_ForEverySettingsSection_ListsAndSelectsTheCurrentPage(bool administrator)
    {
        var groups = SettingsMenuBuilder.Build(Context(administrator) with { IsMobile = true });

        foreach (var section in Enum.GetValues<SettingsSection>())
        {
            var selector = SettingsMenuBuilder.BuildPhoneSelector(groups, section);
            var route = SettingsMenuBuilder.PhoneSelectorRoute(groups, section);

            var matches = selector.SelectMany(group => group.Options).Where(option => string.Equals(option.Route, route, StringComparison.OrdinalIgnoreCase)).ToArray();
            Assert.True(matches.Length == 1, $"{section} must have exactly one selector line for {route}.");
            Assert.False(string.IsNullOrWhiteSpace(matches[0].Label), section.ToString());
        }
    }

    [Theory]
    [InlineData(SettingsSection.Plugins, "Plugins", "Server")]
    [InlineData(SettingsSection.Integrations, "Integrations", "Server")]
    [InlineData(SettingsSection.LocalAi, "Local AI", "Server")]
    public void PhoneSelector_OnAPageThePhoneMenuLeavesOut_AddsThatPageUnderItsOwnGroup(SettingsSection section, string label, string group)
    {
        var groups = SettingsMenuBuilder.Build(Context(administrator: true) with { IsMobile = true });

        var selector = SettingsMenuBuilder.BuildPhoneSelector(groups, section);

        var option = Assert.Single(selector.Single(g => g.Label == group).Options, o => o.Label == label);
        Assert.Equal(SettingsMenuBuilder.PhoneSelectorRoute(groups, section), option.Route);
        // Pages the phone menu does list are unchanged.
    }

    [Fact]
    public void Shell_DrawsEveryRowWithIconLabelAndBadgeSlots_AndNoChevron()
    {
        var cut = RenderMenu(SettingsMenuBuilder.Build(Context(administrator: true)), "/settings/household");

        Assert.Contains("media-section-shell__tree--flat", cut.Find(".media-section-shell__tree").ClassList);
        var rows = cut.FindAll(".media-section-shell__tree-row");
        Assert.NotEmpty(rows);
        foreach (var row in rows)
        {
            Assert.NotNull(row.QuerySelector(".media-section-shell__tree-icon .tl-icon-root, .media-section-shell__tree-icon svg"));
            Assert.NotNull(row.QuerySelector(".media-section-shell__tree-label"));
            Assert.NotNull(row.QuerySelector(".media-section-shell__tree-badge"));
            Assert.Null(row.QuerySelector(".media-section-shell__tree-chevron-slot button"));
        }
    }

    [Fact]
    public void Shell_EveryRowShowsItsFullLabelOnHover_SoATruncatedLabelCanStillBeRead()
    {
        var cut = RenderMenu(SettingsMenuBuilder.Build(Context(administrator: true)), "/settings/household");

        var links = cut.FindAll("a.media-section-shell__tree-link");
        Assert.NotEmpty(links);
        foreach (var link in links)
        {
            var labelElement = link.QuerySelector(".media-section-shell__tree-label")!;
            Assert.Equal(labelElement.TextContent, labelElement.GetAttribute("data-overflow-tooltip"));
        }
    }

    [Fact]
    public void Shell_ClickingARowOpensItsPage_AndTheRowIsHighlighted()
    {
        var navigation = Services.GetRequiredService<NavigationManager>();
        var cut = RenderMenu(SettingsMenuBuilder.Build(Context(administrator: true)), "/settings/household");

        cut.Find("a[href='/settings/security']").Click();

        Assert.EndsWith("/settings/security", navigation.Uri, StringComparison.Ordinal);
        cut.WaitForAssertion(() =>
        {
            var row = cut.Find("a[href='/settings/security']");
            Assert.Equal("page", row.GetAttribute("aria-current"));
            Assert.Contains("is-active", row.ParentElement!.ClassList);
        });
    }

    [Theory]
    [InlineData("/settings/connections", "/settings/connections")]
    [InlineData("/settings/general/library-activity", "/settings/general/playing-now")]
    [InlineData("/settings/activity/usage", "/settings/general/playing-now")]
    [InlineData("/settings/security/devices", "/settings/security")]
    [InlineData("/settings/backups/destinations", "/settings/backups")]
    [InlineData("/settings/system/advanced", "/settings/system")]
    public void Shell_APageRowStaysLit_WhenOneOfItsTabsOrPagesBeneathItIsOpen(string openRoute, string rowRoute)
    {
        var cut = RenderMenu(SettingsMenuBuilder.Build(Context(administrator: true)), openRoute);

        var row = cut.Find($"a[href='{rowRoute}']");
        Assert.Contains("is-active", row.ParentElement!.ClassList);
        Assert.Single(cut.FindAll(".media-section-shell__tree-row.is-active"));
    }

    [Fact]
    public void Shell_WaitingAndBlockedRowsGetTheirTints_AndAParentTakesTheMostUrgentChild()
    {
        var groups = new[]
        {
            new MediaSectionNavigationGroup("Server",
            [
                new("Library", "/settings/ingestion", AppMaterialIcons.Outlined.VideoLibrary, Exact: true,
                    Children:
                    [
                        new("Recently Added", "/settings/recently-added", AppMaterialIcons.Outlined.History, Meta: "3", Exact: true,
                            MetaIsNotification: true, Attention: MediaSectionAttentionLevel.Waiting),
                        new("Libraries", "/settings/libraries", AppMaterialIcons.Outlined.Folder, Exact: true),
                    ]),
                new("Local AI", "/settings/ai", AppMaterialIcons.Outlined.Memory, Exact: true,
                    Attention: MediaSectionAttentionLevel.Blocked, AttentionLabel: "Off"),
                new("Plugins", "/settings/plugins", AppMaterialIcons.Outlined.Extension, Exact: true,
                    Children:
                    [
                        new("Catalog", "/settings/plugins/catalog", AppMaterialIcons.Outlined.Verified, Exact: true,
                            Attention: MediaSectionAttentionLevel.Waiting),
                        new("Danger", "/settings/plugins/danger", AppMaterialIcons.Outlined.Delete, Exact: true,
                            Attention: MediaSectionAttentionLevel.Blocked, AttentionLabel: "Stopped"),
                    ]),
            ]),
        };

        var cut = RenderMenu(groups, "/settings/recently-added");

        var library = cut.Find("a[href='/settings/ingestion']").ParentElement!;
        Assert.Contains("is-attention-waiting", library.ClassList);
        Assert.Contains("is-attention-waiting", cut.Find("a[href='/settings/recently-added']").ParentElement!.ClassList);
        Assert.DoesNotContain("is-attention-waiting", cut.Find("a[href='/settings/libraries']").ParentElement!.ClassList);

        var ai = cut.Find("a[href='/settings/ai']").ParentElement!;
        Assert.Contains("is-attention-blocked", ai.ClassList);
        Assert.Contains("Off", ai.TextContent);

        // Blocked outranks Waiting, so a collapsed parent shows red when one child cannot work.
        var plugins = cut.Find("a[href='/settings/plugins']").ParentElement!;
        Assert.Contains("is-attention-blocked", plugins.ClassList);
        Assert.DoesNotContain("is-attention-waiting", plugins.ClassList);
    }

    [Fact]
    public void Shell_PhoneRowsCarryNoAttentionClasses()
    {
        var cut = RenderMenu(SettingsMenuBuilder.Build(Context(administrator: true) with { ReviewCount = 3, IsMobile = true }), "/settings/recently-added");

        Assert.Empty(cut.FindAll(".is-attention-waiting, .is-attention-blocked"));
    }

    [Fact]
    public void Shell_WithoutTheFixedColumnMode_KeepsTheOriginalRows()
    {
        var navigation = new[]
        {
            new MediaSectionNavigationGroup("Library",
            [
                new("Discover", "/read", AppMaterialIcons.Outlined.Explore, Exact: true),
                new("Books", "/read/books", AppMaterialIcons.Outlined.MenuBook, Attention: MediaSectionAttentionLevel.Waiting),
            ]),
        };

        var cut = Render<MediaSectionShell>(parameters => parameters
            .Add(component => component.Title, "Read")
            .Add(component => component.NavigationGroups, navigation)
            .AddChildContent("<section>Read</section>"));

        Assert.Equal(2, cut.FindAll("a.media-section-shell__rail-item").Count);
        Assert.Empty(cut.FindAll(".media-section-shell__tree"));
        Assert.Empty(cut.FindAll(".is-attention-waiting"));
    }

    private IRenderedComponent<MediaSectionShell> RenderMenu(IReadOnlyList<MediaSectionNavigationGroup> groups, string route)
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo(route);
        return Render<MediaSectionShell>(parameters => parameters
            .Add(component => component.Title, "Settings")
            .Add(component => component.NavigationGroups, groups)
            .Add(component => component.FixedColumnTree, true)
            .Add(component => component.ShowMobileNavigation, false)
            .AddChildContent("<section>Settings content</section>"));
    }

    [Fact]
    public void ToolsRow_ShowsRedWithTheReasonWhenARequiredToolIsMissing_AndStaysPlainOtherwise()
    {
        var red = Flatten(SettingsMenuBuilder.Build(Context(administrator: true) with { ToolsMissingReason = "FFmpeg missing" }))
            .Single(item => item.Label == "System");
        var plain = Flatten(SettingsMenuBuilder.Build(Context(administrator: true)))
            .Single(item => item.Label == "System");

        Assert.Equal(MediaSectionAttentionLevel.Blocked, red.EffectiveAttention);
        Assert.Equal("FFmpeg missing", red.AttentionLabel);
        Assert.Equal(MediaSectionAttentionLevel.None, plain.EffectiveAttention);
    }

    [Fact]
    public void ReviewPill_ShowsTheCountBesideLibraries_ForAnAdministrator()
    {
        var cut = RenderMenu(SettingsMenuBuilder.Build(Context(administrator: true) with { ReviewCount = 8 }), "/settings/household");

        var pill = cut.Find("a[href='/settings/libraries'] .media-section-shell__rail-meta--notification");
        Assert.Equal("8", pill.TextContent.Trim());
        Assert.Single(cut.FindAll(".media-section-shell__rail-meta--notification"));
    }

    [Fact]
    public void ReviewPill_IsHidden_WhenNothingIsWaiting()
    {
        var cut = RenderMenu(SettingsMenuBuilder.Build(Context(administrator: true) with { ReviewCount = 0 }), "/settings/household");

        Assert.Empty(cut.FindAll(".media-section-shell__rail-meta--notification"));
        Assert.Null(cut.Find("a[href='/settings/libraries']").GetAttribute("aria-label"));
    }

    [Fact]
    public void ReviewPill_IsHidden_ForSomeoneWhoIsNotAServerAdministrator()
    {
        var member = Flatten(SettingsMenuBuilder.Build(Context(administrator: false) with { ReviewCount = 8 }));
        var kids = Flatten(SettingsMenuBuilder.Build(Context(administrator: false) with { ReviewCount = 8, RestrictedProfile = true }));

        Assert.All(member, row => Assert.Null(row.Meta));
        Assert.All(kids, row => Assert.Null(row.Meta));
    }

    [Theory]
    [InlineData(99, "99")]
    [InlineData(100, "99+")]
    [InlineData(4210, "99+")]
    public void ReviewPill_ShowsNinetyNinePlus_AboveNinetyNine(int count, string expected)
    {
        var libraries = Flatten(SettingsMenuBuilder.Build(Context(administrator: true) with { ReviewCount = count }))
            .Single(row => row.Label == "Libraries");

        Assert.Equal(expected, libraries.Meta);
    }

    [Theory]
    [InlineData(1, "Libraries, 1 item needs review")]
    [InlineData(8, "Libraries, 8 items need review")]
    [InlineData(250, "Libraries, 99+ items need review")]
    public void ReviewPill_GivesTheRowASpokenName_WithSingularAndPluralWording(int count, string expected)
    {
        var cut = RenderMenu(SettingsMenuBuilder.Build(Context(administrator: true) with { ReviewCount = count }), "/settings/household");

        Assert.Equal(expected, cut.Find("a[href='/settings/libraries']").GetAttribute("aria-label"));
    }

    [Fact]
    public void ReviewPill_IsPartOfTheLibrariesRow_SoTheRowStillOpensLibraries()
    {
        var navigation = Services.GetRequiredService<NavigationManager>();
        var cut = RenderMenu(SettingsMenuBuilder.Build(Context(administrator: true) with { ReviewCount = 8 }), "/settings/household");

        var link = cut.Find("a[href='/settings/libraries']");
        Assert.NotNull(link.QuerySelector(".media-section-shell__rail-meta--notification"));

        link.Click();

        Assert.EndsWith("/settings/libraries", navigation.Uri, StringComparison.Ordinal);
    }

    [Fact]
    public void ReviewPill_FollowsTheCount_WhenTheMenuIsDrawnAgain()
    {
        // Settings rebuilds the menu from the shared attention state on every draw and redraws when that state changes,
        // so the shell only has to show whatever groups it is handed.
        var cut = RenderMenu(SettingsMenuBuilder.Build(Context(administrator: true) with { ReviewCount = 8 }), "/settings/household");
        Assert.Equal("8", cut.Find(".media-section-shell__rail-meta--notification").TextContent.Trim());

        cut.Render(parameters => parameters
            .Add(component => component.NavigationGroups, SettingsMenuBuilder.Build(Context(administrator: true) with { ReviewCount = 2 })));
        Assert.Equal("2", cut.Find(".media-section-shell__rail-meta--notification").TextContent.Trim());

        cut.Render(parameters => parameters
            .Add(component => component.NavigationGroups, SettingsMenuBuilder.Build(Context(administrator: true) with { ReviewCount = 0 })));
        Assert.Empty(cut.FindAll(".media-section-shell__rail-meta--notification"));
    }

    [Fact]
    public void ReviewPill_IsDrawnOnAPhoneToo_BecauseNeedsReviewWorksOnAPhone()
    {
        // Needs Review redesign D12: the page does on a phone what it does on a computer, so its count shows there as well.
        var groups = SettingsMenuBuilder.Build(Context(administrator: true) with { ReviewCount = 8, IsMobile = true });

        Assert.Equal("8", Assert.Single(Flatten(groups), row => row.Meta is not null).Meta);
        Assert.Equal("Libraries (8)", SettingsMenuBuilder.BuildPhoneSelector(groups).SelectMany(group => group.Options).Single(option => option.Route == "/settings/libraries").Label);
    }

    [Fact]
    public void LinkedAccounts_IsHiddenWhenNoPluginOffersOne_AndShownWhenOneDoes()
    {
        var none = SettingsMenuBuilder.FilteredGroups(Context(administrator: true));
        var offered = SettingsMenuBuilder.FilteredGroups(Context(administrator: true) with { AccountsOffered = true });

        Assert.Equal(["Profile", "Preferences", "This device", "Activity", "Taste", "Access & safety"], ProfileTabs(none));
        Assert.Equal(["Profile", "Preferences", "This device", "Activity", "Taste", "Linked accounts", "Access & safety"], ProfileTabs(offered));
        // Everyone sees it the same way: it follows the plugins, not the person's rights.
        Assert.Equal(["Profile", "Preferences", "This device", "Activity", "Taste", "Linked accounts"], ProfileTabs(SettingsMenuBuilder.FilteredGroups(Context(administrator: false) with { AccountsOffered = true })));
        Assert.Equal(["Profile", "Preferences", "This device", "Activity", "Taste"], ProfileTabs(SettingsMenuBuilder.FilteredGroups(Context(administrator: false))));
    }

    [Fact]
    public void AccessAndSafety_IsOfferedToAMemberOnlyWhenTheirProfileHasVaultMode()
    {
        var member = Context(administrator: false);

        Assert.DoesNotContain("Access & safety", ProfileTabs(SettingsMenuBuilder.FilteredGroups(member)));
        Assert.Contains("Access & safety", ProfileTabs(SettingsMenuBuilder.FilteredGroups(member with { AccessAndSafetyOffered = true })));
    }

    private static string[] ProfileTabs(IEnumerable<SettingsMenuGroup> groups) =>
        groups.SelectMany(group => group.Nodes).Single(node => node.Label == "My profile").Tabs.Select(tab => tab.Label).ToArray();

    private static SettingsMenuContext Context(bool administrator) =>
        new(administrator, IsMobile: false, ReviewCount: 0, SecurityNeedsAttention: false, HouseholdManagementAllowed: administrator);

    private static IEnumerable<MediaSectionNavigationItem> Flatten(IEnumerable<MediaSectionNavigationGroup> groups) =>
        groups.SelectMany(group => Flatten(group.Items));

    private static IEnumerable<MediaSectionNavigationItem> Flatten(IEnumerable<MediaSectionNavigationItem> items)
    {
        foreach (var item in items)
        {
            yield return item;
            if (item.Children is not null)
            {
                foreach (var child in Flatten(item.Children))
                {
                    yield return child;
                }
            }
        }
    }
}
