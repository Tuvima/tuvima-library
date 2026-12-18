using MediaEngine.Web.Models.ViewDTOs;

namespace MediaEngine.Web.Tests;

/// <summary>
/// The Server pages are regrouped by the question the administrator is asking (Network, Streaming, Tools and
/// requirements, Local AI, Plugins). Nothing a page could do is removed: every panel that moved is listed here with
/// where it used to be and where it is now, and each is checked against the pages' source and the menu.
/// </summary>
public sealed class ServerPageRegroupTests
{
    private const string Settings = "src/MediaEngine.Web/Components/Settings/";

    /// <summary>One moved panel: what it is called, its old and new address, and the markup that proves each side.</summary>
    public sealed record MovedPanel(
        string Panel,
        string OldLocation,
        string NewLocation,
        SettingsSection NewSection,
        string? NewSubsection,
        string NewComponent,
        string NewMarker,
        string? OldComponent,
        string? OldMarker)
    {
        public override string ToString() => $"{Panel}: {OldLocation} -> {NewLocation}";
    }

    public static TheoryData<MovedPanel> MovedPanels =>
    [
        new("Remote Streaming Quality", "/settings/network/streaming", "/settings/playback", SettingsSection.Playback, null,
            "StreamingLimitsPanel.razor", "Remote playback quality", "NetworkRemoteAccessSettings.razor", "StreamingLimits"),
        new("Upload Capacity and the bandwidth test", "/settings/network/streaming", "/settings/playback", SettingsSection.Playback, null,
            "StreamingLimitsPanel.razor", "TestNetworkBandwidthAsync", "NetworkRemoteAccessSettings.razor", "StreamingLimits"),
        new("Remote streams share the connection automatically", "/settings/network/streaming", "/settings/playback", SettingsSection.Playback, null,
            "StreamingLimitsPanel.razor", "shares your internet connection", "NetworkRemoteAccessSettings.razor", "StreamingLimits"),
        new("Hardware acceleration setting", "/settings/delivery (Delivery settings) and /settings/network/streaming (read-only)",
            "/settings/playback/advanced", SettingsSection.Playback, "advanced",
            "EncodeSettingsTab.razor", "Label=\"Hardware acceleration\"", "PlaybackDeliverySettingsTab.razor", "Hardware acceleration"),
        new("Prepared download quality and maximum active encodes", "/settings/delivery (Delivery settings)",
            "/settings/playback/advanced", SettingsSection.Playback, "advanced",
            "EncodeSettingsTab.razor", "Label=\"Maximum active encodes\"", "PlaybackDeliverySettingsTab.razor", "Maximum active encodes"),
        new("Scheduling", "/settings/delivery/scheduling", "/settings/playback/advanced", SettingsSection.Playback, "advanced",
            "EncodeSettingsTab.razor", "Title=\"Scheduling\"", null, null),
        new("Optimized copy storage", "/settings/delivery/storage", "/settings/playback/advanced", SettingsSection.Playback, "advanced",
            "EncodeSettingsTab.razor", "Title=\"Optimized copy storage\"", null, null),
        new("Active jobs", "/settings/delivery/active-jobs", "/settings/playback/advanced", SettingsSection.Playback, "advanced",
            "EncodeSettingsTab.razor", "<OfflineDownloadsTab />", "PlaybackDeliverySettingsTab.razor", "OfflineDownloadsTab"),
        new("Playback tools and services (was Current status)", "/settings/delivery", "/settings/system/tools", SettingsSection.AdminOverview, "tools",
            "PlaybackToolsStatusCard.razor", "Heading=\"Playback tools and services\"", "PlaybackDeliverySettingsTab.razor", "Current status"),
        // The runtime stays on Local AI > Runtime until Developer tools rebuilds Local AI; it is not on Tools and requirements.
        new("Resource profile and benchmark", "/settings/tools", "/settings/ai/status", SettingsSection.LocalAi, "status",
            "LocalAiSettingsTab.razor", "<ModelsTab />", "ToolsRequirementsTab.razor", "LocalAiRuntimePanel"),
        new("Runtime settings", "/settings/tools", "/settings/ai/advanced", SettingsSection.LocalAi, "advanced",
            "LocalAiRuntimePanel.razor", "Heading=\"Runtime settings\"", "ToolsRequirementsTab.razor", "LocalAiRuntimePanel"),
        new("Runtime diagnostics", "/settings/tools", "/settings/ai/advanced", SettingsSection.LocalAi, "advanced",
            "LocalAiRuntimePanel.razor", "Heading=\"Runtime diagnostics\"", "ToolsRequirementsTab.razor", "LocalAiRuntimePanel"),
        new("AI features", "/settings/ai/models", "/settings/ai/status", SettingsSection.LocalAi, null,
            "LocalAiSettingsTab.razor", "Title=\"AI features are plugins\"", null, null),
        new("Plugin health and jobs", "/settings/plugins/jobs-health", "/settings/plugins", SettingsSection.Plugins, null,
            "PluginSettingsTab.razor", "<PluginActivityTimeline", null, null),
        new("Plugin capabilities", "/settings/plugins/capabilities", "/settings/plugins", SettingsSection.Plugins, null,
            "PluginSettingsTab.razor", "PluginPrivacyExtra(plugin)", null, null),
        new("Plugin danger zone", "/settings/plugins/danger", "/settings/plugins", SettingsSection.Plugins, null,
            "PluginSettingsTab.razor", "DangerPanel(plugin)", null, null),
    ];

    [Theory]
    [MemberData(nameof(MovedPanels))]
    public void EveryMovedPanel_IsAtItsNewPlace_AndNoLongerAtItsOldOne(MovedPanel moved)
    {
        // The new address is a real page in the menu.
        var location = SettingsNav.FindMenuLocation(moved.NewSection, moved.NewSubsection);
        Assert.NotNull(location);
        Assert.Equal(moved.NewLocation, location!.Tab?.Route ?? location.Page.Route);

        // The panel is rendered by the page that now owns it, and not by the page it left.
        Assert.Contains(moved.NewMarker, Read(moved.NewComponent), StringComparison.Ordinal);
        if (moved.OldComponent is not null && moved.OldMarker is not null)
        {
            Assert.DoesNotContain(moved.OldMarker, Read(moved.OldComponent), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(SettingsSection.Network, "streaming")]
    [InlineData(SettingsSection.Playback, "scheduling")]
    [InlineData(SettingsSection.Playback, "storage")]
    [InlineData(SettingsSection.Playback, "active-jobs")]
    [InlineData(SettingsSection.Plugins, "jobs-health")]
    [InlineData(SettingsSection.Plugins, "catalog")]
    [InlineData(SettingsSection.Plugins, "capabilities")]
    [InlineData(SettingsSection.Plugins, "danger")]
    public void TheRetiredServerSubPages_AreNotInTheMenuAndHaveNoRoute(SettingsSection section, string slug)
    {
        Assert.Null(SettingsNav.ResolveSubsection(section, slug));
        var tabs = SettingsNav.MenuGroups.SelectMany(group => group.Nodes).SelectMany(node => node.Tabs);
        Assert.DoesNotContain(tabs, tab => tab.Section == section && string.Equals(tab.Subsection, slug, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void PlaybackIsListedOnceInTheMenu_AndEachServerPageHasItsOwnTabs()
    {
        var rows = SettingsNav.MenuGroups.SelectMany(group => group.Nodes).ToArray();

        Assert.Single(rows, node => node.Label == "Playback");
        Assert.DoesNotContain(rows, node => node.Label == "Streaming");
        Assert.Equal(["Home network", "Remote access", "Advanced"],
            rows.Single(node => node.Section == SettingsSection.Network).Tabs.Select(tab => tab.Label));
        Assert.Equal(["Streaming", "Mobile versions", "Watch together", "Internet radio", "Advanced"],
            rows.Single(node => node.Section == SettingsSection.Playback).Tabs.Select(tab => tab.Label));
        Assert.Equal(["Default and usage", "Models and hardware"],
            rows.Single(node => node.Section == SettingsSection.LocalAi).Tabs.Select(tab => tab.Label));
        Assert.Empty(rows.Single(node => node.Section == SettingsSection.Plugins).Tabs);
    }

    [Fact]
    public void UserFacingServerPages_SayOptimizedCopies_NotVariants()
    {
        foreach (var file in new[] { "EncodeSettingsTab.razor", "OfflineDownloadsTab.razor", "PlaybackDeliverySettingsTab.razor", "StreamingLimitsPanel.razor" })
        {
            // Field names such as _variantRoot are code; the words people read must not say "variant".
            Assert.DoesNotMatch(@"[Vv]ariants?", Read(file));
        }
    }

    private static string Read(string componentFile) => LocalizedSource.ReadAllText(Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "..", Settings + componentFile)));
}
