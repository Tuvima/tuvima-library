using MediaEngine.Web.Components.Shared;
using MediaEngine.Web.Services.Ui;

namespace MediaEngine.Web.Models.ViewDTOs;

/// <summary>
/// Canonical settings destinations rendered by the shared settings shell.
/// </summary>
public enum SettingsSection
{
    Overview,
    Profiles,
    Security,

    AdminOverview,
    Libraries,
    DevHarness,
    /// <summary>The server page for metadata service connections.</summary>
    Connections,
    /// <summary>The Rules tab of Libraries: the rules every library follows.</summary>
    LibraryRules,
    LocalAi,
    Plugins,
    Playback,
    /// <summary>Live TV: antenna boxes and IPTV sources, where recordings are saved and who may record (spec live-tv-and-dvr).</summary>
    LiveTv,
    General,
    ServerActivity,
    Network,
    Access,
    Integrations,
    Backups,

    Review,
    ProviderTester,
    EnrichmentTester,
}

/// <summary>
/// Declares how a settings destination should be exposed on a phone-sized or
/// native-mobile surface. This is a product capability decision, not a CSS
/// breakpoint: summary pages remain available for monitoring while complex
/// administration is intentionally reserved for larger screens.
/// </summary>
public enum SettingsMobileAvailability
{
    Full,
    SummaryOnly,
    DesktopOnly,
}

/// <summary>A primary settings destination group.</summary>
public sealed record SettingsGroupDef(
    string Key,
    string Label,
    string Icon,
    bool AdminOnly,
    SettingsSection DefaultSection);

/// <summary>A single settings route shown in the settings sidebar tree.</summary>
public sealed record SettingsItemDef(
    SettingsSection Value,
    string GroupKey,
    string? Slug,
    string Icon,
    string Label,
    bool AdminOnly,
    string? BadgeKey,
    string Source = "mixed",
    bool Placeholder = false,
    SettingsStatusKind Status = SettingsStatusKind.Planned,
    SettingsMobileAvailability MobileAvailability = SettingsMobileAvailability.Full,
    bool SectionBreakBefore = false);

public sealed record LaunchFeatureEvidence(
    bool Implemented,
    bool Invoked,
    bool Persisted,
    bool Presented,
    bool Tested)
{
    public bool IsComplete => Implemented && Invoked && Persisted && Presented && Tested;
}

/// <summary>A URL-addressable destination nested beneath a settings section.</summary>
public sealed record SettingsSubsectionDef(
    string Slug,
    string Label,
    string Icon);

/// <summary>How a tab is drawn: an ordinary tab, or the one Advanced tab a page may have (always last, gear icon, amber).</summary>
public enum SettingsPageTabKind
{
    Standard,
    Advanced,
}

/// <summary>
/// One tab of a Settings page. A tab is a link to its own address, so deep links, reload and Back all work; it opens one
/// (section, sub-page) of the Settings route table.
/// </summary>
/// <param name="Subsection">The sub-page this tab opens, or <see langword="null"/> for the section's own main page.</param>
/// <param name="Kind">An Advanced tab is drawn last, at the right end, with a gear and an amber tint (settings-and-setup-simplified D1).</param>
/// <param name="LabelKey">The wording-file key of the tab's name, when the name is in the wording file; <paramref name="Label"/> is the English fallback.</param>
public sealed record SettingsPageTab(
    string Label,
    string Icon,
    SettingsSection Section,
    string? Subsection = null,
    SettingsPageTabKind Kind = SettingsPageTabKind.Standard,
    string? LabelKey = null)
{
    public bool IsAdvanced => Kind == SettingsPageTabKind.Advanced;

    public string Route => Subsection is null
        ? SettingsNav.RouteFor(Section)
        : SettingsNav.RouteFor(Section, Subsection);
}

/// <summary>
/// One row of the flat Settings menu: a page. A page with several related areas carries one row of tabs; a page with a
/// single purpose has none. The same rows are the desktop menu and the phone page selector.
/// </summary>
/// <param name="PageTabs">The page's tabs, in order, or <see langword="null"/> for a page with a single purpose.</param>
/// <param name="AlsoSections">Sections that open under this page without being one of its tabs (off-menu pages and retired addresses).</param>
public sealed record SettingsMenuNode(
    string Label,
    string Icon,
    SettingsSection Section,
    IReadOnlyList<SettingsPageTab>? PageTabs = null,
    IReadOnlyList<SettingsSection>? AlsoSections = null)
{
    public IReadOnlyList<SettingsPageTab> Tabs => PageTabs ?? [];

    public bool HasTabs => Tabs.Count > 0;

    /// <summary>Where the row opens: its first tab, or the page's own address.</summary>
    public string Route => Tabs.Count > 0 ? Tabs[0].Route : SettingsNav.RouteFor(Section);

    /// <summary>Every section that opens under this page.</summary>
    public IEnumerable<SettingsSection> Sections =>
        Tabs.Select(tab => tab.Section).Append(Section).Concat(AlsoSections ?? []).Distinct();

    /// <summary>
    /// The tab a page of this row sits on, or <see langword="null"/> when it is not on a tab (an off-menu page, or a list the
    /// tabs open). A sub-page the tabs do not name falls to the section's own tab.
    /// </summary>
    public SettingsPageTab? TabFor(SettingsSection section, string? subsection)
    {
        var inSection = Tabs.Where(tab => tab.Section == section).ToList();
        if (inSection.Count == 0)
        {
            return null;
        }

        var requested = string.IsNullOrWhiteSpace(subsection) ? null : SettingsNav.NormalizeSlug(subsection);
        return inSection.FirstOrDefault(tab => tab.Subsection is not null
                   && requested is not null
                   && string.Equals(SettingsNav.NormalizeSlug(tab.Subsection), requested, StringComparison.OrdinalIgnoreCase))
               ?? inSection.FirstOrDefault(tab => tab.Subsection is null)
               ?? (requested is null ? inSection[0] : null);
    }
}

/// <summary>A top-level group of the Settings menu (Personal, Library, Server, Developer).</summary>
public sealed record SettingsMenuGroup(
    string Key,
    string Label,
    string Icon,
    IReadOnlyList<SettingsMenuNode> Nodes);

/// <summary>Where a page sits in the menu: its group, its row, the tab it is on, and the name of an off-tab page beneath the row.</summary>
/// <param name="Tab">The tab the page is on; <see langword="null"/> for a page the row has no tab for.</param>
/// <param name="Leaf">The name of a page that sits beneath the row without being a tab (Needs Review, Apps), for the breadcrumb.</param>
public sealed record SettingsMenuLocation(
    SettingsMenuGroup Group,
    SettingsMenuNode Page,
    SettingsPageTab? Tab,
    string? Leaf = null)
{
    public SettingsMenuNode Node => Page;
}

/// <summary>
/// Result of resolving a route segment into a settings destination.
/// </summary>
public sealed record SettingsRouteResolution(
    SettingsSection Section,
    string CanonicalRoute,
    bool IsKnownRoute,
    bool RequestedSectionAllowed);

/// <summary>
/// Explicit route map for the Settings shell.
/// Keeps canonical slugs, grouping, and server-authorized navigation in one place.
/// </summary>
public static class SettingsNav
{
    private static bool _productionMode;
    private static readonly AsyncLocal<bool?> _scopedProductionMode = new();

    /// <summary>The Households sub-page of Sign-ins & households (server administrators only).</summary>
    public const string HouseholdsSubsection = "households";

    /// <summary>The Advanced tab of any page that has one (settings-and-setup-simplified D1): always the same address segment.</summary>
    public const string AdvancedSubsection = "advanced";

    /// <summary>The Watch together tab of Playback (server administrators only): announcements, chat and the one switch that turns every outside connection off.</summary>
    public const string WatchTogetherSubsection = "watch-together";
    public const string InternetRadioSubsection = "internet-radio";

    /// <summary>The Mobile versions tab of Playback (server administrators only): the nightly hours, speed, storage, the High rules and clean-up.</summary>
    public const string MobileVersionsSubsection = "mobile-versions";

    /// <summary>The Recording tab of Live TV: where recordings are saved and who may record.</summary>
    public const string LiveTvRecordingSubsection = "recording";

    /// <summary>The Destinations tab of Backups.</summary>
    public const string DestinationsSubsection = "destinations";

    /// <summary>The Home network tab of Network &amp; Remote Access.</summary>
    public const string HomeNetworkSubsection = "home";

    /// <summary>The Remote access tab of Network &amp; Remote Access.</summary>
    public const string RemoteAccessSubsection = "remote";

    /// <summary>The Logs sub-page of System: the Activity log (Events), technical log, retention and export (server administrators only).</summary>
    public const string LogsSubsection = "logs";

    /// <summary>The Tools tab of System: this computer, the programs Library needs and the features that use them (spec system-tools-tab D1). The old /settings/tools address is not found.</summary>
    public const string ToolsSubsection = "tools";

    /// <summary>Where the Tools tab opens.</summary>
    public static string ToolsRoute => RouteFor(SettingsSection.AdminOverview, ToolsSubsection);

    /// <summary>The Scheduled Tasks sub-page of System: every task with its status, schedule, last and next run and recent runs (server administrators only).</summary>
    public const string ScheduledTasksSubsection = "scheduled-tasks";

    /// <summary>The Devices sub-page of Security &amp; Devices.</summary>
    public const string DevicesSubsection = "devices";

    /// <summary>The Notifications tab of Server &gt; General: what the Library tells you about and where those messages go.</summary>
    public const string NotificationsSubsection = "notifications";

    /// <summary>The Library activity tab of Server &gt; General: what is being added to the Library, what is working now, and what was added lately.</summary>
    public const string LibraryActivitySubsection = "library-activity";

    /// <summary>The Playing now tab of Server &gt; General: what is being watched and prepared, for everyone (administrators only).</summary>
    public const string DeviceSubsection = "this-device";
    public const string HistorySubsection = "history";
    public const string UsageSubsection = "usage";
    public const string PerformanceSubsection = "performance";
    public const string PlayingNowSubsection = "playing-now";

    /// <summary>The Taste sub-page of Overview: your taste in plain groups (Genres, Moods, Eras), editable for your own and read-only for others.</summary>
    public const string TasteSubsection = "taste";

    /// <summary>The Import sub-page of Overview: drop a file and Library says what it is (a list, a collection pack, a bookmark pack, plugin settings) and where it goes.</summary>
    public const string ImportSubsection = "import";

    /// <summary>The Preferences tab of My profile: Watching, Listening, Reading and Home, one at a time, for the signed-in person's own profile.</summary>
    public const string PreferencesSubsection = "preferences";

    /// <summary>The Access &amp; safety tab of My profile: the administrator's own roles, library access and PIN protection.</summary>
    public const string AccessSubsection = "access";

    /// <summary>The Household page (profile-and-household D2): the people you live with. Replaces the old people page; the old address is not found.</summary>
    public const string HouseholdRoute = "/settings/household";

    /// <summary>One person's page inside Household, with an optional tab (<c>preferences</c>, <c>access</c> or <c>activity</c>).</summary>
    public static string HouseholdPersonRoute(Guid profileId, string? tab = null) =>
        string.IsNullOrWhiteSpace(tab) ? $"{HouseholdRoute}/{profileId:D}" : $"{HouseholdRoute}/{profileId:D}/{tab}";

    /// <summary>The Linked accounts sub-page of Overview: the accounts on other sites this profile has linked for plugins (Trakt), signed in to by approving a code on another device.</summary>
    public const string AccountsSubsection = "accounts";

    /// <summary>The Activity page's address under Settings: everything watched, listened to, read and added to My list, with search, filters and a date rail.</summary>
    public const string ActivityRoute = "/settings/overview/activity";

    /// <summary>
    /// The Activity sub-page of Overview, named by the last part of its address so the address is written once. (This is the
    /// person's own Activity page, not the retired Activity and Audit section of the old settings.)
    /// </summary>
    public static readonly string ActivitySubsection = ActivityRoute[(ActivityRoute.LastIndexOf('/') + 1)..];

    /// <summary>The Activity page outside Settings, for a Kids profile (which has no Settings) and for quick access. It shows the signed-in person's own activity only.</summary>
    public const string MyActivityRoute = "/my-activity";

    /// <summary>A Kids profile's own Overview, outside Settings (Kids have no Settings), and its Taste page; both show only that person's own.</summary>
    public const string MyProfileRoute = "/my-profile";

    public const string MyTasteRoute = "/my-profile/taste";

    /// <summary>The Taste sub-page of Overview (built with the Taste page).</summary>
    public const string TasteRoute = "/settings/overview/taste";

    private static readonly IReadOnlyDictionary<SettingsSection, LaunchFeatureEvidence> LaunchContracts =
        new Dictionary<SettingsSection, LaunchFeatureEvidence>
        {
            [SettingsSection.Overview] = Complete(),
            [SettingsSection.Profiles] = Complete(),
            [SettingsSection.Security] = Complete(),
            [SettingsSection.AdminOverview] = Complete(),
            [SettingsSection.Libraries] = Complete(),
            [SettingsSection.Connections] = Complete(),
            [SettingsSection.LibraryRules] = Complete(),
            [SettingsSection.Review] = Complete(),
            [SettingsSection.Network] = Complete(),
            [SettingsSection.Backups] = Complete(),
            [SettingsSection.LocalAi] = Complete(),
            [SettingsSection.Playback] = Complete(),
            [SettingsSection.LiveTv] = Complete(),
            [SettingsSection.ServerActivity] = Complete(),
            [SettingsSection.General] = Complete(),
            [SettingsSection.Access] = Complete(),
            [SettingsSection.Integrations] = Complete(),
        };

    private static LaunchFeatureEvidence Complete() => new(true, true, true, true, true);

    public static void ConfigureEnvironment(bool productionMode) => _productionMode = productionMode;

    /// <summary>
    /// Applies <paramref name="productionMode"/> only to the calling execution flow until the returned scope is disposed.
    /// The process-wide setting from <see cref="ConfigureEnvironment"/> is shared by every caller, so a check that needs the
    /// other mode uses this instead of flipping it underneath callers that run in parallel.
    /// </summary>
    public static IDisposable UseEnvironmentScope(bool productionMode)
    {
        var previous = _scopedProductionMode.Value;
        _scopedProductionMode.Value = productionMode;
        return new EnvironmentScope(previous);
    }

    private sealed class EnvironmentScope(bool? previous) : IDisposable
    {
        public void Dispose() => _scopedProductionMode.Value = previous;
    }

    public static bool MeetsLaunchContract(SettingsSection section) =>
        LaunchContracts.TryGetValue(section, out var evidence) && evidence.IsComplete;

    public static readonly SettingsGroupDef[] AllGroups =
    [
        new("personal", "Personal", AppMaterialIcons.Outlined.Person, false, SettingsSection.Overview),
        new("library", "Library", AppMaterialIcons.Outlined.VideoLibrary, true, SettingsSection.Libraries),
        new("server", "Server", AppMaterialIcons.Outlined.Dns, true, SettingsSection.General),
        new("developer", "Developer", AppMaterialIcons.Outlined.DataObject, true, SettingsSection.ProviderTester),
    ];

    public static readonly SettingsItemDef[] AllItems =
    [
        // My profile is the page everyone lands on, a Kids profile included (D12): your own profile, counts, recent activity and taste.
        new(SettingsSection.Overview, "personal", "overview", AppMaterialIcons.Outlined.AccountCircle, "My profile", false, null, "sqlite", Status: SettingsStatusKind.Live),
        // Household is the page about the people you live with (administrators only in the menu). Watching, Listening, Reading and Home are
        // sections of Preferences, a tab of My profile (and of a person's page), not pages of their own.
        new(SettingsSection.Security, "personal", "security", AppMaterialIcons.Outlined.Lock, "Security & Devices", false, null, "sqlite", Status: SettingsStatusKind.Live),
        new(SettingsSection.Profiles, "personal", "household", AppMaterialIcons.Outlined.Group, "Household", false, null, "sqlite", Status: SettingsStatusKind.Live),

        // Library: the media and how it is matched and played. Libraries, Needs Review and Rules are tabs of one page.
        new(SettingsSection.Libraries, "library", "libraries", AppMaterialIcons.Outlined.Folder, "Libraries", true, null, Status: SettingsStatusKind.Live),
        new(SettingsSection.Review, "library", "review", AppMaterialIcons.Outlined.RateReview, "Needs Review", true, "review", "mixed", Status: SettingsStatusKind.Live),
        new(SettingsSection.Connections, "server", "connections", AppMaterialIcons.Outlined.Link, "Connections", true, null, Status: SettingsStatusKind.Live),
        new(SettingsSection.LibraryRules, "library", "rules", AppMaterialIcons.Outlined.Tune, "Rules", true, null, Status: SettingsStatusKind.Live),
        new(SettingsSection.Playback, "library", "playback", AppMaterialIcons.Outlined.Stream, "Playback", true, null, Status: SettingsStatusKind.Live),
        new(SettingsSection.LiveTv, "library", "live-tv", AppMaterialIcons.Outlined.LiveTv, "Live TV", true, null, Status: SettingsStatusKind.Live),

        // Server: this machine and who may reach it. Retired addresses are not forwarded (settings-and-setup-simplified D19).
        new(SettingsSection.ServerActivity, "server", "activity", AppMaterialIcons.Outlined.PlayCircle, "Activity", true, null, "sqlite", Status: SettingsStatusKind.Live),
        new(SettingsSection.General, "server", "general", AppMaterialIcons.Outlined.Settings, "General", true, null, "sqlite", Status: SettingsStatusKind.Live),
        new(SettingsSection.Access, "server", "access", AppMaterialIcons.Outlined.AdminPanelSettings, "Sign-ins & households", true, null, Status: SettingsStatusKind.Live),
        new(SettingsSection.Network, "server", "network", AppMaterialIcons.Outlined.WifiTethering, "Network & Remote Access", true, null, "json+runtime", Status: SettingsStatusKind.Live),
        new(SettingsSection.LocalAi, "server", "ai", AppMaterialIcons.Outlined.Memory, "AI", true, null, Status: SettingsStatusKind.Live),
        new(SettingsSection.Plugins, "server", "plugins", AppMaterialIcons.Outlined.Extension, "Plugins", true, null, "sqlite", Status: SettingsStatusKind.Partial),
        new(SettingsSection.Integrations, "server", "integrations", AppMaterialIcons.Outlined.Link, "Integrations", true, null, "sqlite", Status: SettingsStatusKind.Live),
        new(SettingsSection.Backups, "server", "backups", AppMaterialIcons.Outlined.Backup, "Backups", true, null, Status: SettingsStatusKind.Live),
        new(SettingsSection.AdminOverview, "server", "system", AppMaterialIcons.Outlined.DesktopWindows, "System", true, null, "json+sqlite", Status: SettingsStatusKind.Live),

        // Developer Tools opens on the Provider Tester, so that page owns the "developer" address.
        // Enrichment Tester and Development data are its other tabs; they are offered only when the running Engine is a development
        // build (see DevelopmentToolsState). The Enrichment Tester is temporary: it is removed at beta.
        new(SettingsSection.ProviderTester, "developer", "developer", AppMaterialIcons.Outlined.Construction, "Provider Tester", true, null, "internal", Status: SettingsStatusKind.Experimental, MobileAvailability: SettingsMobileAvailability.Full),
        new(SettingsSection.EnrichmentTester, "developer", "enrichment-tester", AppMaterialIcons.Outlined.Science, "Enrichment Tester", true, null, "internal", Status: SettingsStatusKind.Experimental, MobileAvailability: SettingsMobileAvailability.Full),
        new(SettingsSection.DevHarness, "developer", "development-data", AppMaterialIcons.Outlined.Inventory2, "Development data", true, null, "internal", Status: SettingsStatusKind.Partial, MobileAvailability: SettingsMobileAvailability.Full),
    ];

    /// <summary>
    /// The one Settings menu: groups of flat pages, no expanding rows (settings-and-setup-simplified D2). A page with several
    /// related areas carries one row of route-linked tabs (<see cref="SettingsPageTab"/>); a page with a single purpose has none.
    /// A page's Advanced tab, when it has one, is always its last tab (D1). The desktop menu, the phone page selector, the tab
    /// strip and the breadcrumb all read this.
    /// </summary>
    public static readonly SettingsMenuGroup[] MenuGroups =
    [
        new("personal", "Personal", AppMaterialIcons.Outlined.Person,
        [
            Page("My profile", AppMaterialIcons.Outlined.AccountCircle, SettingsSection.Overview,
            [
                Tab("Profile", AppMaterialIcons.Outlined.AccountCircle, SettingsSection.Overview),
                Tab("Preferences", AppMaterialIcons.Outlined.Tune, SettingsSection.Overview, PreferencesSubsection),
                Tab("This device", AppMaterialIcons.Outlined.Devices, SettingsSection.Overview, DeviceSubsection),
                Tab("Activity", AppMaterialIcons.Outlined.History, SettingsSection.Overview, ActivitySubsection),
                Tab("Taste", AppMaterialIcons.Outlined.Category, SettingsSection.Overview, TasteSubsection),
                Tab("Linked accounts", AppMaterialIcons.Outlined.Link, SettingsSection.Overview, AccountsSubsection),
                Tab("Access & safety", AppMaterialIcons.Outlined.Shield, SettingsSection.Overview, AccessSubsection),
            ]),
            Page("Security & Devices", AppMaterialIcons.Outlined.Lock, SettingsSection.Security,
            [
                Tab("Sign-in", AppMaterialIcons.Outlined.Key, SettingsSection.Security),
                Tab("Devices", AppMaterialIcons.Outlined.Devices, SettingsSection.Security, DevicesSubsection),
            ]),
            // Household follows Security & Devices (profile-and-household mockup, side menu).
            Page("Household", AppMaterialIcons.Outlined.Group, SettingsSection.Profiles),
        ]),
        new("library", "Library", AppMaterialIcons.Outlined.VideoLibrary,
        [
            Page("Libraries", AppMaterialIcons.Outlined.Folder, SettingsSection.Libraries,
            [
                Tab("Libraries", AppMaterialIcons.Outlined.Folder, SettingsSection.Libraries, labelKey: "SettingsLibrariesTabs_Libraries"),
                Tab("Needs Review", AppMaterialIcons.Outlined.RateReview, SettingsSection.Review, labelKey: "SettingsLibrariesTabs_NeedsReview"),
                Tab("Rules", AppMaterialIcons.Outlined.Tune, SettingsSection.LibraryRules, labelKey: "SettingsLibrariesTabs_Rules"),
            ]),
            Page("Playback", AppMaterialIcons.Outlined.Stream, SettingsSection.Playback,
            [
                Tab("Streaming", AppMaterialIcons.Outlined.Speed, SettingsSection.Playback),
                Tab("Mobile versions", AppMaterialIcons.Outlined.Smartphone, SettingsSection.Playback, MobileVersionsSubsection),
                Tab("Watch together", AppMaterialIcons.Outlined.Groups, SettingsSection.Playback, WatchTogetherSubsection),
                Tab("Internet radio", AppMaterialIcons.Outlined.Podcasts, SettingsSection.Playback, InternetRadioSubsection),
                AdvancedTab(SettingsSection.Playback),
            ]),
            Page("Live TV", AppMaterialIcons.Outlined.LiveTv, SettingsSection.LiveTv,
            [
                Tab("Sources", AppMaterialIcons.Outlined.LiveTv, SettingsSection.LiveTv),
                Tab("Recording", AppMaterialIcons.Outlined.Videocam, SettingsSection.LiveTv, LiveTvRecordingSubsection),
            ]),
        ]),
        new("server", "Server", AppMaterialIcons.Outlined.Dns,
        [
            Page("Activity", AppMaterialIcons.Outlined.PlayCircle, SettingsSection.ServerActivity,
            [
                Tab("Now", AppMaterialIcons.Outlined.PlayCircle, SettingsSection.ServerActivity, PlayingNowSubsection),
                Tab("History", AppMaterialIcons.Outlined.History, SettingsSection.ServerActivity, HistorySubsection),
                Tab("Usage", AppMaterialIcons.Outlined.Category, SettingsSection.ServerActivity, UsageSubsection),
                Tab("Performance", AppMaterialIcons.Outlined.DesktopWindows, SettingsSection.ServerActivity, PerformanceSubsection),
                Tab("Library jobs", AppMaterialIcons.Outlined.Storage, SettingsSection.ServerActivity, LibraryActivitySubsection),
            ]),
            Page("General", AppMaterialIcons.Outlined.Settings, SettingsSection.General,
            [
                Tab("Name and address", AppMaterialIcons.Outlined.Settings, SettingsSection.General),
                Tab("Notifications", AppMaterialIcons.Outlined.Mail, SettingsSection.General, NotificationsSubsection),
            ]),
            Page("Sign-ins & households", AppMaterialIcons.Outlined.AdminPanelSettings, SettingsSection.Access,
            [
                Tab("Sign-ins", AppMaterialIcons.Outlined.ManageAccounts, SettingsSection.Access, "users"),
                Tab("Households", AppMaterialIcons.Outlined.Home, SettingsSection.Access, HouseholdsSubsection),
                AdvancedTab(SettingsSection.Access),
            ]),
            Page("Network & Remote Access", AppMaterialIcons.Outlined.WifiTethering, SettingsSection.Network,
            [
                Tab("Home network", AppMaterialIcons.Outlined.Lan, SettingsSection.Network, HomeNetworkSubsection),
                Tab("Remote access", AppMaterialIcons.Outlined.Public, SettingsSection.Network, RemoteAccessSubsection),
                AdvancedTab(SettingsSection.Network),
            ]),
            Page("AI", AppMaterialIcons.Outlined.Memory, SettingsSection.LocalAi,
            [
                Tab("Default and usage", AppMaterialIcons.Outlined.Memory, SettingsSection.LocalAi, "status"),
                Tab("Models and hardware", AppMaterialIcons.Outlined.Memory, SettingsSection.LocalAi, AdvancedSubsection),
            ]),
            Page("Connections", AppMaterialIcons.Outlined.Link, SettingsSection.Connections),
            Page("Plugins", AppMaterialIcons.Outlined.Extension, SettingsSection.Plugins),
            Page("Integrations", AppMaterialIcons.Outlined.Link, SettingsSection.Integrations),
            Page("Backups", AppMaterialIcons.Outlined.Backup, SettingsSection.Backups,
            [
                Tab("Back up and restore", AppMaterialIcons.Outlined.Backup, SettingsSection.Backups),
                Tab("Destinations", AppMaterialIcons.Outlined.Storage, SettingsSection.Backups, DestinationsSubsection),
                AdvancedTab(SettingsSection.Backups),
            ]),
            Page("System", AppMaterialIcons.Outlined.DesktopWindows, SettingsSection.AdminOverview,
            [
                Tab("Health", AppMaterialIcons.Outlined.HealthAndSafety, SettingsSection.AdminOverview),
                Tab("Tools", AppMaterialIcons.Outlined.Build, SettingsSection.AdminOverview, ToolsSubsection),
                Tab("Scheduled tasks", AppMaterialIcons.Outlined.Schedule, SettingsSection.AdminOverview, ScheduledTasksSubsection),
                Tab("Logs", AppMaterialIcons.Outlined.List, SettingsSection.AdminOverview, LogsSubsection),
                AdvancedTab(SettingsSection.AdminOverview),
            ]),
        ]),
        new("developer", "Developer", AppMaterialIcons.Outlined.DataObject,
        [
            Page("Developer Tools", AppMaterialIcons.Outlined.Construction, SettingsSection.ProviderTester,
            [
                Tab("Provider Tester", AppMaterialIcons.Outlined.Biotech, SettingsSection.ProviderTester),
                Tab("Enrichment Tester", AppMaterialIcons.Outlined.Science, SettingsSection.EnrichmentTester),
                Tab("Development data", AppMaterialIcons.Outlined.Inventory2, SettingsSection.DevHarness),
            ]),
        ]),
    ];

    private static SettingsMenuNode Page(
        string label,
        string icon,
        SettingsSection section,
        IReadOnlyList<SettingsPageTab>? tabs = null,
        IReadOnlyList<SettingsSection>? also = null) =>
        new(label, icon, section, tabs, also);

    private static SettingsPageTab Tab(string label, string icon, SettingsSection section, string? subsection = null, string? labelKey = null) =>
        new(label, icon, section, subsection, SettingsPageTabKind.Standard, labelKey);

    /// <summary>The page's one Advanced tab: last in its row, drawn with a gear and an amber tint (D1).</summary>
    private static SettingsPageTab AdvancedTab(SettingsSection section) =>
        new("Advanced", AppMaterialIcons.Outlined.Settings, section, AdvancedSubsection, SettingsPageTabKind.Advanced);

    public static readonly IReadOnlyDictionary<SettingsSection, IReadOnlyList<SettingsSubsectionDef>> Subsections =
        new Dictionary<SettingsSection, IReadOnlyList<SettingsSubsectionDef>>
        {
            [SettingsSection.Overview] =
            [
                new(DeviceSubsection, "This device", AppMaterialIcons.Outlined.Devices),
                new(PreferencesSubsection, "Preferences", AppMaterialIcons.Outlined.Tune),
                new(AccessSubsection, "Access & safety", AppMaterialIcons.Outlined.Shield),
                new(ActivitySubsection, "Activity", AppMaterialIcons.Outlined.History),
                new(TasteSubsection, "Taste", AppMaterialIcons.Outlined.Category),
                new(ImportSubsection, "Import", AppMaterialIcons.Outlined.UploadFile),
                new(AccountsSubsection, "Linked accounts", AppMaterialIcons.Outlined.Link),
            ],
            [SettingsSection.Profiles] = [],
            [SettingsSection.Security] =
            [
                new(DevicesSubsection, "Devices", AppMaterialIcons.Outlined.Devices),
            ],
            [SettingsSection.AdminOverview] =
            [
                new(ToolsSubsection, "Tools", AppMaterialIcons.Outlined.Build),
                new(ScheduledTasksSubsection, "Scheduled Tasks", AppMaterialIcons.Outlined.Schedule),
                new(LogsSubsection, "Logs", AppMaterialIcons.Outlined.List),
                new(AdvancedSubsection, "Advanced", AppMaterialIcons.Outlined.Settings),
            ],
            [SettingsSection.Libraries] = [],
            [SettingsSection.DevHarness] = [],
            [SettingsSection.Connections] = [],
            [SettingsSection.LibraryRules] = [],
            [SettingsSection.LocalAi] =
            [
                new("status", "Default and usage", AppMaterialIcons.Outlined.Memory),
                new(AdvancedSubsection, "Models and hardware", AppMaterialIcons.Outlined.Memory),
            ],
            [SettingsSection.Plugins] = [],
            [SettingsSection.Playback] =
            [
                new(MobileVersionsSubsection, "Mobile versions", AppMaterialIcons.Outlined.Smartphone),
                new(WatchTogetherSubsection, "Watch together", AppMaterialIcons.Outlined.Groups),
                new(InternetRadioSubsection, "Internet radio", AppMaterialIcons.Outlined.Podcasts),
                new(AdvancedSubsection, "Advanced", AppMaterialIcons.Outlined.Settings),
            ],
            [SettingsSection.LiveTv] =
            [
                new(LiveTvRecordingSubsection, "Recording", AppMaterialIcons.Outlined.Videocam),
            ],
            [SettingsSection.Network] =
            [
                new(HomeNetworkSubsection, "Home network", AppMaterialIcons.Outlined.Lan),
                new(RemoteAccessSubsection, "Remote access", AppMaterialIcons.Outlined.Public),
                new(AdvancedSubsection, "Advanced", AppMaterialIcons.Outlined.Settings),
            ],
            [SettingsSection.Access] =
            [
                new("users", "Sign-ins", AppMaterialIcons.Outlined.ManageAccounts),
                new(HouseholdsSubsection, "Households", AppMaterialIcons.Outlined.Home),
                new(AdvancedSubsection, "Advanced", AppMaterialIcons.Outlined.Settings),
            ],
            [SettingsSection.Integrations] = [],
            [SettingsSection.ServerActivity] =
            [
                new(PlayingNowSubsection, "Now", AppMaterialIcons.Outlined.PlayCircle),
                new(HistorySubsection, "History", AppMaterialIcons.Outlined.History),
                new(UsageSubsection, "Usage", AppMaterialIcons.Outlined.Category),
                new(PerformanceSubsection, "Performance", AppMaterialIcons.Outlined.DesktopWindows),
                new(LibraryActivitySubsection, "Library jobs", AppMaterialIcons.Outlined.Storage),
            ],
            [SettingsSection.General] =
            [
                new(NotificationsSubsection, "Notifications", AppMaterialIcons.Outlined.Mail),
                new(LibraryActivitySubsection, "Library activity", AppMaterialIcons.Outlined.History),
                new(PlayingNowSubsection, "Playing now", AppMaterialIcons.Outlined.PlayCircle),
            ],
            [SettingsSection.Backups] =
            [
                new(DestinationsSubsection, "Destinations", AppMaterialIcons.Outlined.Storage),
                new(AdvancedSubsection, "Advanced", AppMaterialIcons.Outlined.Settings),
            ],
            [SettingsSection.Review] = [],
            [SettingsSection.ProviderTester] = [new("overview", "Overview", AppMaterialIcons.Outlined.Biotech)],
            [SettingsSection.EnrichmentTester] = [new("overview", "Overview", AppMaterialIcons.Outlined.Science)],
        };

    private static readonly Dictionary<SettingsSection, SettingsItemDef> _itemsBySection =
        AllItems.ToDictionary(item => item.Value);

    private static readonly Dictionary<string, SettingsItemDef> _itemsBySlug =
        AllItems
            .Where(item => !string.IsNullOrWhiteSpace(item.Slug))
            .ToDictionary(item => NormalizeKey(item.Slug!), item => item, StringComparer.OrdinalIgnoreCase);


    private static readonly Dictionary<string, SettingsGroupDef> _groupsByKey =
        AllGroups.ToDictionary(group => group.Key, StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<SettingsSection> _landingSections =
    [
        SettingsSection.Overview,
        SettingsSection.Profiles,
        SettingsSection.Security,
        SettingsSection.AdminOverview,
        SettingsSection.Libraries,
        SettingsSection.Review,
        SettingsSection.Connections,
        SettingsSection.LibraryRules,
        SettingsSection.Playback,
        SettingsSection.LiveTv,
        SettingsSection.General,
        SettingsSection.Access,
        SettingsSection.Integrations,
        SettingsSection.Backups,
        SettingsSection.LocalAi,
        SettingsSection.Plugins,
        SettingsSection.ProviderTester,
        SettingsSection.EnrichmentTester,
    ];

    public static IEnumerable<SettingsGroupDef> FilteredGroups(bool administrationAllowed) =>
        AllGroups.Where(group => !group.AdminOnly || administrationAllowed);

    /// <summary>
    /// The menu a person may see: every page they may open, in order, with groups that have no visible page removed. A page keeps
    /// only the tabs they may open, and a page left with none of its tabs is dropped. A Kids profile sees Profile and nothing else.
    /// <paramref name="extraFilter"/> and <paramref name="extraTabFilter"/> let the caller drop pages and tabs for reasons that are
    /// not about rights (a feature switched off, a page not offered on a phone).
    /// </summary>
    public static IReadOnlyList<SettingsMenuGroup> FilteredMenuGroups(
        bool administrationAllowed,
        Func<SettingsMenuNode, bool>? extraFilter = null,
        Func<SettingsPageTab, bool>? extraTabFilter = null,
        bool restricted = false)
    {
        return MenuGroups
            .Select(group => group with { Nodes = FilterNodes(group.Nodes, administrationAllowed, restricted, extraFilter, extraTabFilter) })
            .Where(group => group.Nodes.Count > 0)
            .ToList();
    }

    private static IReadOnlyList<SettingsMenuNode> FilterNodes(
        IReadOnlyList<SettingsMenuNode> nodes,
        bool administrationAllowed,
        bool restricted,
        Func<SettingsMenuNode, bool>? extraFilter,
        Func<SettingsPageTab, bool>? extraTabFilter)
    {
        var kept = new List<SettingsMenuNode>();
        foreach (var node in nodes)
        {
            if (!IsVisible(node.Section, administrationAllowed, restricted)
                || extraFilter is not null && !extraFilter(node))
            {
                continue;
            }

            var tabs = node.Tabs
                .Where(tab => IsVisible(tab.Section, administrationAllowed, restricted)
                              && (extraTabFilter is null || extraTabFilter(tab)))
                .ToList();
            if (node.Tabs.Count > 0 && tabs.Count == 0)
            {
                continue;
            }

            kept.Add(node with { PageTabs = node.Tabs.Count == 0 ? null : tabs });
        }

        return kept;
    }

    /// <summary>
    /// Finds where a page sits in the menu: the row that owns its section, and the tab it is on. A sub-page the tabs do not
    /// name (a landing view, a profile or provider detail) falls to the section's own tab. A page that opens beneath a row without
    /// being a tab (Apps under Profile) has no tab and names itself
    /// as the <see cref="SettingsMenuLocation.Leaf"/>, so its breadcrumb reads Personal, Profile, Apps.
    /// Returns <see langword="null"/> for a page the menu does not place.
    /// </summary>
    public static SettingsMenuLocation? FindMenuLocation(SettingsSection section, string? subsection = null)
    {
        if (section == SettingsSection.General && subsection is PlayingNowSubsection or LibraryActivitySubsection)
        {
            section = SettingsSection.ServerActivity;
        }

        foreach (var group in MenuGroups)
        {
            foreach (var node in group.Nodes)
            {
                if (!node.Sections.Contains(section))
                {
                    continue;
                }

                var requested = string.IsNullOrWhiteSpace(subsection) ? null : NormalizeSlug(subsection);
                if (requested is not null && OffMenuSubsections.Contains((section, requested))
                    && ResolveSubsection(section, requested) is { } offMenu)
                {
                    return new SettingsMenuLocation(group, node, null, offMenu.Label);
                }

                var tab = node.TabFor(section, subsection);
                if (tab is not null)
                {
                    return new SettingsMenuLocation(group, node, tab);
                }

                var item = GetItem(section);
                return new SettingsMenuLocation(group, node, null, string.Equals(item.Label, node.Label, StringComparison.Ordinal) ? null : item.Label);
            }
        }

        return null;
    }

    /// <summary>
    /// Sub-pages that have their own route but no tab, because a link on their page's main tab opens them. They sit beneath
    /// that tab in the breadcrumb. Import opens from the Import button on My profile &gt; Profile. Slugs are in their normalised form.
    /// </summary>
    public static readonly IReadOnlySet<(SettingsSection Section, string Subsection)> OffMenuSubsections =
        new HashSet<(SettingsSection, string)> { (SettingsSection.Overview, ImportSubsection) };

    public static IReadOnlyList<SettingsItemDef> FilteredItems(SettingsGroupDef group, bool administrationAllowed)
    {
        var hasAdmin = administrationAllowed;
        return AllItems
            .Where(item => string.Equals(item.GroupKey, group.Key, StringComparison.OrdinalIgnoreCase))
            .Where(item => !item.AdminOnly || hasAdmin)
            .ToList();
    }

    public static SettingsItemDef GetItem(SettingsSection section) => _itemsBySection[section];

    public static SettingsStatusKind GetStatus(SettingsSection section) => GetItem(section).Status;

    public static SettingsMobileAvailability GetMobileAvailability(SettingsSection section) =>
        GetItem(section).MobileAvailability;

    public static bool IsVisibleOnMobile(SettingsSection section) =>
        GetMobileAvailability(section) != SettingsMobileAvailability.DesktopOnly;

    /// <summary>
    /// Every page of a Settings section except Developer Tools works on a phone (look-pass-v3-2 D3): the same pages, tabs and
    /// actions as a computer, laid out as cards and sheets. Only the developer pages stay on larger screens.
    /// </summary>
    public static bool IsMobileRouteAvailable(SettingsSection section, string? subsection = null, string? detail = null) =>
        IsVisibleOnMobile(section);

    /// <summary>
    /// The first address segment under /settings/libraries that names a level of the Libraries screen: a library's own Id (its page),
    /// the Import folder, View (its kinds), or an older group address (watch, listen, read, vault, "other") that redirects.
    /// </summary>
    public static bool IsLibraryRouteSegment(string? value) =>
        value?.Trim().ToLowerInvariant() is "watch" or "listen" or "read" or "view" or "vault" or "import" or "other"
        || Guid.TryParse(value?.Trim(), out _);

    public static bool IsMobileSubsectionAvailable(SettingsSection section, string subsection) =>
        IsMobileRouteAvailable(section, subsection);

    public static SettingsGroupDef GetGroup(SettingsSection section) => _groupsByKey[GetItem(section).GroupKey];

    public static SettingsSection GetDefaultSection(string groupKey) => _groupsByKey[groupKey].DefaultSection;

    /// <summary>
    /// Whether this person may open the page. Profile is everyone's own page. A Kids profile (<paramref name="restricted"/>) never
    /// reaches Settings (the page sends it Home). Household and Security &amp; Devices are
    /// everyone's own to look after; the Engine still limits what a member can change to their own profile. Everything else in
    /// Settings is for server administrators.
    /// </summary>
    public static bool IsVisible(SettingsSection section, bool administrationAllowed, bool restricted = false)
    {
        var item = GetItem(section);
        if ((_scopedProductionMode.Value ?? _productionMode)
            && (item.Status != SettingsStatusKind.Live || !MeetsLaunchContract(section)))
        {
            return false;
        }

        if (restricted)
        {
            return section == SettingsSection.Overview;
        }

        return administrationAllowed || !item.AdminOnly;
    }

    public static SettingsSection FirstVisibleSection(bool administrationAllowed, bool restricted = false) =>
        AllItems.First(item => IsVisible(item.Value, administrationAllowed, restricted)).Value;

    public static string RouteFor(SettingsSection section)
    {
        if (section == SettingsSection.ServerActivity)
        {
            return RouteFor(section, PlayingNowSubsection);
        }

        var sectionRoute = SectionRouteFor(section);
        if (section == SettingsSection.Access)
        {
            return $"{sectionRoute}/users";
        }
        if (_landingSections.Contains(section))
        {
            return sectionRoute;
        }

        var defaultSubsection = GetSubsections(section).FirstOrDefault();
        return defaultSubsection is null
            ? sectionRoute
            : $"{sectionRoute}/{defaultSubsection.Slug}";
    }

    public static IReadOnlyList<SettingsSubsectionDef> GetSubsections(SettingsSection section) =>
        Subsections.TryGetValue(section, out var subsections) ? subsections : [];

    public static SettingsSubsectionDef GetDefaultSubsection(SettingsSection section) =>
        GetSubsections(section).First();

    public static SettingsSubsectionDef? ResolveSubsection(SettingsSection section, string? slug)
    {
        var subsections = GetSubsections(section);
        if (string.IsNullOrWhiteSpace(slug))
        {
            return subsections.FirstOrDefault();
        }

        var normalized = NormalizeKey(slug);
        return subsections.FirstOrDefault(subsection =>
            string.Equals(NormalizeKey(subsection.Slug), normalized, StringComparison.OrdinalIgnoreCase));
    }

    public static string RouteFor(SettingsSection section, string subsectionSlug)
    {
        var subsection = ResolveSubsection(section, subsectionSlug)
            ?? throw new ArgumentOutOfRangeException(nameof(subsectionSlug), subsectionSlug, "Unknown settings subsection.");

        if (GetSubsections(section).Count == 0)
        {
            return SectionRouteFor(section);
        }

        // The existing live and library-job addresses are also linked from the top bar.
        if (section == SettingsSection.ServerActivity && subsection.Slug is PlayingNowSubsection or LibraryActivitySubsection)
        {
            return $"{SectionRouteFor(SettingsSection.General)}/{subsection.Slug}";
        }

        return $"{SectionRouteFor(section)}/{subsection.Slug}";
    }

    /// <summary>
    /// The address of the Events tab of System &gt; Logs (the Activity log), optionally opened on one filter
    /// (<c>added</c>, <c>review</c>, <c>failed</c> or <c>system</c>; no filter means All). Every link to the log is built here.
    /// </summary>
    public static string ActivityLogRoute(string? filter = null)
    {
        var route = $"{RouteFor(SettingsSection.AdminOverview, LogsSubsection)}?tab=events";
        return string.IsNullOrWhiteSpace(filter) ? route : $"{route}&filter={Uri.EscapeDataString(filter)}";
    }

    public static SettingsRouteResolution ResolveRoute(string? segment, bool administrationAllowed, bool restricted = false)
    {
        if (string.IsNullOrWhiteSpace(segment))
        {
            // The bare /settings address opens the first page this person may see (Profile).
            var landing = FirstVisibleSection(administrationAllowed, restricted);
            return new SettingsRouteResolution(
                landing,
                RouteFor(landing),
                IsKnownRoute: true,
                RequestedSectionAllowed: true);
        }

        var normalized = NormalizeKey(segment);

        if (_itemsBySlug.TryGetValue(normalized, out var canonicalItem))
        {
            if (IsVisible(canonicalItem.Value, administrationAllowed, restricted))
            {
                return new SettingsRouteResolution(
                    canonicalItem.Value,
                    RouteFor(canonicalItem.Value),
                    IsKnownRoute: true,
                    RequestedSectionAllowed: true);
            }

            var fallback = FirstVisibleSection(administrationAllowed, restricted);
            return new SettingsRouteResolution(
                fallback,
                RouteFor(fallback),
                IsKnownRoute: true,
                RequestedSectionAllowed: false);
        }

        return new SettingsRouteResolution(
            FirstVisibleSection(administrationAllowed, restricted),
            "/not-found",
            IsKnownRoute: false,
            RequestedSectionAllowed: false);
    }

    public static SettingsSection? ParseFromRoute(string? segment)
    {
        if (string.IsNullOrWhiteSpace(segment))
        {
            return SettingsSection.Overview;
        }

        var resolution = ResolveRoute(segment, administrationAllowed: true);
        return resolution.IsKnownRoute ? resolution.Section : null;
    }

    /// <summary>A route segment trimmed and lower-cased, the form every slug is compared in.</summary>
    public static string NormalizeSlug(string value) => NormalizeKey(value);

    // An address segment matches a slug by its exact spelling (any letter case): a differently spelled address is not found.
    private static string NormalizeKey(string value) => value.Trim().ToLowerInvariant();

    /// <summary>The address every page of a section sits under (<c>/settings/network</c>), without a tab.</summary>
    public static string BaseRouteFor(SettingsSection section) => SectionRouteFor(section);

    private static string SectionRouteFor(SettingsSection section)
    {
        var item = GetItem(section);
        return $"/settings/{item.Slug}";
    }

}
