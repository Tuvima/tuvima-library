using System.Globalization;
using MediaEngine.Web.Models.ViewDTOs;
using MediaEngine.Web.Services.Formatting;

namespace MediaEngine.Web.Services.Navigation;

/// <summary>What the Settings menu needs to know about the person and the moment to draw the right rows.</summary>
/// <param name="AdministrationAllowed">A server administrator.</param>
/// <param name="IsMobile">A phone-sized screen: only pages offered on a phone are listed, and no attention shading is drawn.</param>
/// <param name="ReviewCount">Items waiting in Needs Review.</param>
/// <param name="SecurityNeedsAttention">Security &amp; Devices carries the small attention dot.</param>
/// <param name="IsSectionEnabled">Switches a page or tab off for reasons that are not about rights (a feature flag). Null means all are on.</param>
/// <param name="LocalAiBlocked">Local AI cannot work until the tools and libraries it needs are downloaded.</param>
/// <param name="AiFeaturesOn">An AI feature plugin is switched on. Local AI has no switch of its own, so its row shows red with "Broken" only when it is blocked while something switched on needs it; nothing switched off is ever red.</param>
/// <param name="IntegrationsBroken">A webhook that is switched on keeps failing; the Integrations row shows red with "Broken".</param>
/// <param name="ToolsMissingReason">A required tool is missing or broken (not merely downloading): the Tools row shows red with this short reason, for example "FFmpeg missing".</param>
/// <param name="PluginsBroken">A plugin that is switched on cannot do its job; the Plugins row shows red with "Broken". Nothing switched off counts.</param>
/// <param name="RestrictedProfile">A Kids profile: the menu lists My profile and nothing else.</param>
/// <param name="AccountsOffered">An installed plugin asks this profile to link an account; My profile's Linked accounts tab is listed only then.</param>
/// <param name="AccessAndSafetyOffered">This profile has Vault mode (the Engine says so): My profile lists Access &amp; safety so a member can reach their own Vault switch even without household management.</param>
/// <param name="HouseholdManagementAllowed">A household or server administrator: Household is listed, and My profile gets its Access &amp; safety tab (profile-and-household D3, D8).</param>
public sealed record SettingsMenuContext(
    bool AdministrationAllowed,
    bool IsMobile,
    int ReviewCount,
    bool SecurityNeedsAttention,
    Func<SettingsSection, bool>? IsSectionEnabled = null,
    bool LocalAiBlocked = false,
    bool PluginsBroken = false,
    bool AiFeaturesOn = true,
    bool IntegrationsBroken = false,
    string? ToolsMissingReason = null,
    bool RestrictedProfile = false,
    bool AccountsOffered = false,
    bool HouseholdManagementAllowed = false,
    bool AccessAndSafetyOffered = false);

/// <summary>One line of the phone page selector: a page.</summary>
public sealed record SettingsPhoneMenuOption(string Route, string Label);

/// <summary>A group of phone page-selector lines.</summary>
public sealed record SettingsPhoneMenuGroup(string Label, IReadOnlyList<SettingsPhoneMenuOption> Options);

/// <summary>
/// Turns the flat Settings menu in <see cref="SettingsNav"/> into the rows the desktop menu draws and the lines the phone page
/// selector lists, so the two always show the same pages.
/// </summary>
public static class SettingsMenuBuilder
{
    public static IReadOnlyList<MediaSectionNavigationGroup> Build(SettingsMenuContext context) =>
        FilteredGroups(context)
            .Select(group => new MediaSectionNavigationGroup(group.Label, group.Nodes.Select(node => BuildItem(node, context)).ToList()))
            .ToList();

    /// <summary>The menu this person may see, page by page, each page with the tabs they may open.</summary>
    public static IReadOnlyList<SettingsMenuGroup> FilteredGroups(SettingsMenuContext context) =>
        SettingsNav.FilteredMenuGroups(
            context.AdministrationAllowed,
            node => IsOffered(node, context),
            tab => IsTabOffered(tab, context),
            context.RestrictedProfile);

    /// <summary>The phone page selector: the same groups and pages as the desktop menu, one line each.</summary>
    public static IReadOnlyList<SettingsPhoneMenuGroup> BuildPhoneSelector(IReadOnlyList<MediaSectionNavigationGroup> groups) =>
        groups
            .Select(group => new SettingsPhoneMenuGroup(group.Label, group.Items.Select(item => new SettingsPhoneMenuOption(item.Route, PhoneLabel(item))).ToList()))
            .ToList();

    /// <summary>
    /// The phone page selector for the page this person is on. Pages a phone does not list (Local AI, Plugins, Integrations, Developer
    /// Tools, or a page the menu hides for another reason) stay reachable by address, so the current page is added under its own
    /// group when the menu leaves it out: the selector can always show where you are.
    /// </summary>
    public static IReadOnlyList<SettingsPhoneMenuGroup> BuildPhoneSelector(IReadOnlyList<MediaSectionNavigationGroup> groups, SettingsSection current)
    {
        var selector = BuildPhoneSelector(groups).ToList();
        var route = PhoneSelectorRoute(groups, current);
        if (selector.Any(group => group.Options.Any(option => string.Equals(option.Route, route, StringComparison.OrdinalIgnoreCase))))
        {
            return selector;
        }

        var option = new SettingsPhoneMenuOption(route, SettingsNav.FindMenuLocation(current)?.Page.Label ?? SettingsNav.GetItem(current).Label);
        var groupLabel = SettingsNav.GetGroup(current).Label;
        var index = selector.FindIndex(group => string.Equals(group.Label, groupLabel, StringComparison.Ordinal));
        if (index >= 0)
        {
            selector[index] = selector[index] with { Options = selector[index].Options.Append(option).ToList() };
        }
        else
        {
            selector.Add(new SettingsPhoneMenuGroup(groupLabel, new[] { option }));
        }

        return selector;
    }

    /// <summary>The selector line that stands for the page: the menu row that lights up for it, otherwise the page's own address.</summary>
    public static string PhoneSelectorRoute(IReadOnlyList<MediaSectionNavigationGroup> groups, SettingsSection current) =>
        groups
            .SelectMany(group => group.Items)
            .FirstOrDefault(item => item.ActiveRoutes?.Contains(SettingsNav.BaseRouteFor(current), StringComparer.OrdinalIgnoreCase) == true)?.Route
        ?? SettingsNav.RouteFor(current);

    /// <summary>The phone selector's line: the name, and the amber review count in brackets beside Libraries for administrators, as on a larger screen (issue 930).</summary>
    private static string PhoneLabel(MediaSectionNavigationItem item) =>
        item.MetaIsNotification && !string.IsNullOrWhiteSpace(item.Meta) ? $"{item.Label} ({item.Meta})" : item.Label;

    private static bool IsOffered(SettingsMenuNode node, SettingsMenuContext context)
    {
        if (context.IsSectionEnabled is not null && !context.IsSectionEnabled(node.Section))
        {
            return false;
        }

        // Phones and tablets are for consuming media: Local AI, Plugins and Integrations are not listed there at
        // all (their pages stay reachable by address from a mobile browser). Developer Tools are listed for administrators (Settings alignment D13).
        if (context.IsMobile && IsHiddenOnMobileServerPage(node))
        {
            return false;
        }

        // Household is for administrators; for a member it is in no menu (profile-and-household D6, D7).
        if (node.Section == SettingsSection.Profiles && !context.HouseholdManagementAllowed)
        {
            return false;
        }

        return !context.IsMobile || node.HasTabs || IsOfferedOnMobile(node.Section, null);
    }

    private static bool IsTabOffered(SettingsPageTab tab, SettingsMenuContext context) =>
        (context.AccountsOffered || !IsLinkedAccountsTab(tab))
        && (context.HouseholdManagementAllowed || context.AccessAndSafetyOffered || !IsAccessAndSafetyTab(tab))
        && (context.IsSectionEnabled is null || context.IsSectionEnabled(tab.Section))
        && (!context.IsMobile || IsOfferedOnMobile(tab.Section, tab.Subsection));

    private static bool IsLinkedAccountsTab(SettingsPageTab tab) =>
        tab.Section == SettingsSection.Overview && string.Equals(tab.Subsection, SettingsNav.AccountsSubsection, StringComparison.Ordinal);

    private static bool IsAccessAndSafetyTab(SettingsPageTab tab) =>
        tab.Section == SettingsSection.Overview && string.Equals(tab.Subsection, SettingsNav.AccessSubsection, StringComparison.Ordinal);

    private static bool IsOfferedOnMobile(SettingsSection section, string? subsection) =>
        SettingsNav.IsVisibleOnMobile(section) && SettingsNav.IsMobileRouteAvailable(section, subsection);

    private static bool IsHiddenOnMobileServerPage(SettingsMenuNode node) =>
        node.Section is SettingsSection.LocalAi or SettingsSection.Plugins or SettingsSection.Integrations;

    /// <summary>The count drawn in the pill: the number, or "99+" above 99.</summary>
    public static string ReviewPillText(int reviewCount) =>
        reviewCount > 99 ? "99+" : reviewCount.ToString(CultureInfo.InvariantCulture);

    /// <summary>What a screen reader adds to the row name: "8 items need review", "1 item needs review".</summary>
    public static string ReviewPillSpokenText(int reviewCount) =>
        reviewCount == 1 ? "1 item needs review" : $"{ReviewPillText(reviewCount)} items need review";

    private static MediaSectionNavigationItem BuildItem(SettingsMenuNode node, SettingsMenuContext context)
    {
        // Needs Review is a tab of the Libraries page, so that row carries only the amber count pill, with no shading (issue 973); Local AI, Plugins and Integrations show red with "Broken" while something switched on cannot work
        // (Local AI: an AI feature is on and the tools are missing); Tools shows red with what is missing, and Security & Devices shows
        // a small red dot until the account is secured (no shading, so it never looks selected, issue 1060).
        var sections = node.Sections.ToList();
        var showReview = sections.Contains(SettingsSection.Review) && context.ReviewCount > 0;
        // The same count also rides on that row as a small amber pill (#867, D13): administrators only, hidden at zero, "99+" above 99.
        var reviewPill = showReview && context.AdministrationAllowed;
        var localAiOff = node.Section == SettingsSection.LocalAi && context.LocalAiBlocked && context.AiFeaturesOn && !context.IsMobile;
        var pluginsBroken = node.Section == SettingsSection.Plugins && context.PluginsBroken && !context.IsMobile;
        var integrationsBroken = node.Section == SettingsSection.Integrations && context.IntegrationsBroken && !context.IsMobile;
        var toolsMissing = sections.Contains(SettingsSection.AdminOverview) && context.ToolsMissingReason is not null && !context.IsMobile;

        return new MediaSectionNavigationItem(
            node.Label,
            node.Route,
            node.Icon,
            Meta: reviewPill ? ReviewPillText(context.ReviewCount) : null,
            MetaIsNotification: reviewPill,
            MetaAriaLabel: reviewPill ? ReviewPillSpokenText(context.ReviewCount) : null,
            // A page stays lit on all of its tabs and on the pages beneath them (a library's own page, a provider's detail).
            Exact: false,
            // this-computer-only accounts have no password yet: the row carries a small red dot, on every device.
            AttentionDot: node.Section == SettingsSection.Security && context.SecurityNeedsAttention,
            Attention: localAiOff || pluginsBroken || integrationsBroken || toolsMissing
                ? MediaSectionAttentionLevel.Blocked
                : MediaSectionAttentionLevel.None,
            AttentionLabel: toolsMissing ? context.ToolsMissingReason
                : localAiOff || pluginsBroken || integrationsBroken ? "Broken" : null,
            ActiveRoutes: sections.Select(SettingsNav.BaseRouteFor).Concat(node.Section == SettingsSection.Overview ? new[] { "=/settings" } : []).Distinct().ToList(),
            InactiveRoutes: null);
    }
}
