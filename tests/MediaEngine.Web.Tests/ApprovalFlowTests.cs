using Bunit;
using MediaEngine.Contracts.Ai;
using MediaEngine.Contracts.Approvals;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Plugins;
using MediaEngine.Contracts.Settings;
using MediaEngine.Web.Components.Settings;
using MediaEngine.Web.Components.Shared;
using MediaEngine.Web.Models.ViewDTOs;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Navigation;
using MediaEngine.Web.Services.Theming;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Web.Tests;

/// <summary>
/// The Dashboard half of the approval rule: a switch-on action that comes back approval-required shows the Engine's words in
/// one dialog per item, repeats the action with the hashes when every one is confirmed, and changes nothing when any is
/// cancelled.
/// </summary>
public sealed class ApprovalFlowTests : AsyncBunitContext
{
    private static readonly Guid AccountId = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid ProfileId = Guid.Parse("00000000-0000-0000-0000-0000000000b1");

    private readonly DashboardSessionAccessor _session = new();
    private readonly IEngineApiClient _api;
    private readonly List<(string PluginId, bool Enabled, string? Hash)> _pluginCalls = [];
    private List<PluginSummaryResponse> _plugins = [];
    private CloudOverview? _cloud;
    private readonly List<CloudCommand> _changes = [];
    private AiUsageResponse _usage = new() { Days = 7 };
    private List<ApprovalRecordResponse> _approvals = [];
    private bool _pluginNeedsApproval = true;

    public ApprovalFlowTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddLocalization();
        _api = EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.ChangeCloudSettingsAsync), args =>
            {
                var change = args!.OfType<CloudCommand>().Single();
                _changes.Add(change);
                var state = _cloud!;
                _cloud = state with { Limits = state.Limits with { Paused = change.Operation == "pause" }, Revision = state.Revision + 1 };
                return Task.FromResult<CloudResult?>(new(true, "Saved."));
            });
            stub.SetHandler(nameof(IEngineApiClient.CloudSettingsAsync), _ => Task.FromResult(_cloud));
            stub.SetHandler(nameof(IEngineApiClient.GetAiRoutingAsync), _ => Task.FromResult<AiRoutingSummary?>(
                new AiRoutingSummary(4, ProfileId.ToString(), "inherit", false,
                    [new AiServiceSummary(ProfileId, "Home GPU", "http://localhost:1234", "Qwen 4B", true, 12, 12, "Completed", true)], true,
                    [new("DescriptionIntelligence","inherit"),new("Contributors","off"),new("SeriesAlignment","builtin"),
                     new("TasteSummary","inherit"),new("SmartLabeling","off"),new("TypeLogic","off")],
                    new Dictionary<string, string> { { "catalog", "Books" } })));
            stub.SetHandler(nameof(IEngineApiClient.GetPluginsAsync), _ =>
                Task.FromResult<IReadOnlyList<PluginSummaryResponse>>(_plugins.ToList()));
            stub.SetHandler(nameof(IEngineApiClient.GetPluginSetupPageAsync), args =>
                Task.FromResult<PluginSetupPageResponse?>(new PluginSetupPageResponse { PluginId = (string)args![0]!, Cards = [new PluginSetupCardDto { Key = "about", Title = "About" }] }));
            stub.SetHandler(nameof(IEngineApiClient.GetAiUsageAsync), _ => Task.FromResult<AiUsageResponse?>(_usage));
            stub.SetHandler(nameof(IEngineApiClient.SetPluginEnabledAsync), args =>
            {
                var hash = (string?)args![2];
                _pluginCalls.Add(((string)args[0]!, (bool)args[1]!, hash));
                return Task.FromResult(_pluginNeedsApproval && hash is null && (bool)args[1]!
                    ? PluginActionResult.ApprovalRequired(new ApprovalRequiredResponse { Approvals = [Preview("plugin", "a.plugin", "Alpha", "plugin-hash")] })
                    : PluginActionResult.Success);
            });
            stub.SetHandler(nameof(IEngineApiClient.GetApprovalsAsync), _ =>
                Task.FromResult<IReadOnlyList<ApprovalRecordResponse>>(_approvals.ToList()));
        });
        Services.AddSingleton(_api);
        Services.AddSingleton(_session);
        Services.AddSingleton(new DeviceContextService(_api));
        Services.AddSingleton(serviceProvider => new UIOrchestratorService(
            _api,
            new UniverseStateContainer(),
            new ActiveProfileSessionService(
                serviceProvider.GetRequiredService<Microsoft.JSInterop.IJSRuntime>(), _api,
                authenticationStateProvider: new SessionOnlyAuthentication(), dashboardSession: _session),
            new ConfigurationBuilder().Build(),
            NullLogger<UIOrchestratorService>.Instance,
            dashboardSession: _session));
        Services.AddSingleton<SettingsAttentionState>();
        SignInAdministrator();
    }

    // ── Plugins ──────────────────────────────────────────────────────────────

    [Fact]
    public void PluginSwitch_ShowsTheEnginesWords_AndCancelLeavesItOffWithNoSecondRequest()
    {
        _plugins = [Plugin(enabled: false)];
        var dialogs = Render<AppDialogHost>();
        var cut = Render<PluginSettingsTab>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-state-card=plugin]")));

        cut.Find("[data-state-card=plugin] input[role=switch]").Change(true);

        dialogs.WaitForAssertion(() => Assert.Contains("Turn on Alpha?", dialogs.Markup));
        Assert.Contains("Reads your media files", dialogs.Find("[data-testid=approval-can-do]").TextContent, StringComparison.Ordinal);
        Assert.Contains("Yes, to the internet", dialogs.Find("[data-testid=approval-sends-data]").TextContent, StringComparison.Ordinal);
        Assert.Contains("Plugins run inside the server without a sandbox", dialogs.Find("[data-testid=approval-notes]").TextContent, StringComparison.Ordinal);
        dialogs.FindAll("button").Single(button => button.TextContent.Trim() == "Cancel").Click();

        dialogs.WaitForAssertion(() => Assert.DoesNotContain("Turn on Alpha?", dialogs.Markup));
        Assert.Single(_pluginCalls);
        Assert.Equal("off", cut.Find("[data-state-card=plugin]").GetAttribute("data-health"));
        Assert.False(cut.Find("[data-state-card=plugin] input[role=switch]").HasAttribute("checked"));
    }

    [Fact]
    public void PluginSwitch_TurnOn_RepeatsTheRequestCarryingTheHash_AndTheCardTurnsOn()
    {
        _plugins = [Plugin(enabled: false)];
        var dialogs = Render<AppDialogHost>();
        var cut = Render<PluginSettingsTab>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-state-card=plugin]")));
        cut.Find("[data-state-card=plugin] input[role=switch]").Change(true);
        dialogs.WaitForAssertion(() => Assert.Contains("Turn on Alpha?", dialogs.Markup));

        dialogs.FindAll("button").Single(button => button.TextContent.Trim() == "Turn on").Click();

        cut.WaitForAssertion(() => Assert.NotEqual("off", cut.Find("[data-state-card=plugin]").GetAttribute("data-health")));
        Assert.Equal(2, _pluginCalls.Count);
        Assert.Null(_pluginCalls[0].Hash);
        Assert.Equal("plugin-hash", _pluginCalls[1].Hash);
        Assert.All(_pluginCalls, call => Assert.True(call.Enabled));
    }

    [Fact]
    public void PluginSwitch_WhenTheEngineNeedsNoApproval_TurnsOnWithoutADialog()
    {
        _pluginNeedsApproval = false;
        _plugins = [Plugin(enabled: false)];
        var dialogs = Render<AppDialogHost>();
        var cut = Render<PluginSettingsTab>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-state-card=plugin]")));

        cut.Find("[data-state-card=plugin] input[role=switch]").Change(true);

        cut.WaitForAssertion(() => Assert.NotEqual("off", cut.Find("[data-state-card=plugin]").GetAttribute("data-health")));
        Assert.Single(_pluginCalls);
        Assert.DoesNotContain("Turn on Alpha?", dialogs.Markup);
    }

    [Fact]
    public void PluginSwitchOff_NeedsNoApproval()
    {
        _plugins = [Plugin(enabled: true)];
        var dialogs = Render<AppDialogHost>();
        var cut = Render<PluginSettingsTab>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-state-card=plugin]")));

        cut.Find("[data-state-card=plugin] input[role=switch]").Change(false);

        cut.WaitForAssertion(() => Assert.Equal("off", cut.Find("[data-state-card=plugin]").GetAttribute("data-health")));
        Assert.Single(_pluginCalls);
        Assert.DoesNotContain("approval-dialog", dialogs.Markup);
    }

    [Fact]
    public void PluginCard_ShowsTheEnginesWordsNotAMapOfItsOwn()
    {
        _plugins = [Plugin(enabled: false, allowedTo: ["Needs FFmpeg", "Engine-written line"], sendsDataTo: null)];

        var cut = Render<PluginSettingsTab>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-state-card=plugin]")));
        var card = cut.Find("[data-state-card=plugin]");
        // The permission lines left the tile (v4 D30); they are on the plugin's own page.
        Assert.DoesNotContain("Needs FFmpeg", card.TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("Reads your media files", card.TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void PluginDetails_ShowWhoTurnedItOnAndWhen()
    {
        _plugins = [Plugin(enabled: true)];
        _approvals =
        [
            new ApprovalRecordResponse
            {
                ApprovedByName = "Avery",
                ApprovedAt = new DateTimeOffset(2026, 10, 19, 9, 30, 0, TimeSpan.Zero),
                StatementHash = "plugin-hash",
            },
        ];

        var cut = Render<PluginSettingsTab>(parameters => parameters.Add(page => page.DetailPluginId, "a.plugin"));

        cut.WaitForAssertion(() =>
        {
            var line = cut.Find("[data-testid=plugin-approval]").TextContent;
            Assert.Contains("By Avery on", line, StringComparison.Ordinal);
            Assert.Contains("2026", line, StringComparison.Ordinal);
        });
    }

    // ── Local AI ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task LocalAiStatus_PointsAtThePluginsPage_AndHasNoFeatureListOrSwitchesOfItsOwn()
    {
        var cut = await RenderLocalAiAsync();

        var text = cut.Markup;
        Assert.Contains("AI features are plugins", text, StringComparison.Ordinal);
        // One link to Plugins on the whole tab, not one beside every plugin as well.
        Assert.Single(cut.FindAll("a"), link => (link.GetAttribute("href") ?? "").StartsWith("/settings/plugins", StringComparison.Ordinal));
        Assert.DoesNotContain("Save features", text, StringComparison.Ordinal);
        // The only switch is the Whisper pack of the models section, never an AI feature.
        Assert.All(cut.FindAll("input[role=switch]"), toggle => Assert.Equal("Local audiobook and subtitle tools", toggle.GetAttribute("aria-label")));
        Assert.Empty(cut.FindAll(".local-ai-settings__summary-card"));
    }

    [Fact]
    public void LocalAiUsage_ListsPluginsAgainstTheirAllowance_WithNoLinkOfItsOwn()
    {
        _usage = new AiUsageResponse
        {
            Days = 7,
            Since = DateTimeOffset.UtcNow.AddDays(-7),
            Plugins =
            [
                new AiPluginBudgetStandingDto { PluginId = "tuvima.ai-vibe-tags", PluginName = "Vibe tags", RequestsThisHour = 130, RequestsPerHour = 120, OverBudget = true },
                new AiPluginBudgetStandingDto { PluginId = "tuvima.ai-smart-labelling", PluginName = "Smart labelling", RequestsThisHour = 3, RequestsPerHour = 120 },
            ],
            Rows =
            [
                new AiUsageRowDto { CallerKind = "plugin", CallerId = "tuvima.ai-vibe-tags", CallerName = "Vibe tags", Ability = "Classify", Requests = 12, Succeeded = 12, BusySeconds = 4.5, LastUsedAt = DateTimeOffset.UtcNow },
            ],
        };

        // Status lists the plugins with this hour's counts and no table.
        var status = Render<LocalAiSettingsTab>(parameters => parameters.Add(p => p.Subsection, "status"));

        status.WaitForAssertion(() => Assert.Contains("Vibe tags", status.Markup, StringComparison.Ordinal));
        Assert.Contains("Plugins using Local AI", status.Markup, StringComparison.Ordinal);
        Assert.Contains("Smart labelling", status.Markup, StringComparison.Ordinal);
        Assert.Contains("130 of 120 requests this hour", status.Markup, StringComparison.Ordinal);
        Assert.Contains("Needs attention", status.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain(status.FindAll("a"), link => (link.GetAttribute("href") ?? "").Contains("?plugin=", StringComparison.Ordinal));
        Assert.Empty(status.FindAll("table"));

        // Advanced holds the detailed usage table and not the plugin list.
        var advanced = Render<LocalAiSettingsTab>(parameters => parameters.Add(p => p.Subsection, "advanced"));

        advanced.WaitForAssertion(() => Assert.Contains("Classify", advanced.Find("table").TextContent, StringComparison.Ordinal));
        Assert.DoesNotContain("Plugins using Local AI", advanced.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void LocalAiBudget_ShowsTheDefaultPluginAllowance_AndSavesWhatTheAdministratorChanges()
    {
        var cut = Render<LocalAiSettingsTab>(parameters => parameters.Add(p => p.Subsection, "advanced"));

        cut.WaitForAssertion(() => Assert.Contains("Plugin allowance", cut.Markup, StringComparison.Ordinal));
        Assert.Contains("Requests per hour", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("Busy seconds per hour", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("Longest wait", cut.Markup, StringComparison.Ordinal);
        Assert.Equal("Save changes", cut.Find("[data-testid=local-ai-budget] [data-settings-save-bar] button").TextContent.Trim());
    }

    [Fact]
    public void APluginThatNeedsApprovalAgain_ShowsNeedsAttentionWithTheReason_AndTurnOnAsksForApproval()
    {
        _plugins = [Plugin(enabled: false) with { NeedsApproval = true }];
        var dialogs = Render<AppDialogHost>();
        var cut = Render<PluginSettingsTab>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-state-card=plugin]")));

        var card = cut.Find("[data-state-card=plugin]");
        Assert.Equal("needsattention", card.GetAttribute("data-health"));
        Assert.Contains("Needs approval: its permissions changed", card.InnerHtml, StringComparison.Ordinal);
        Assert.False(cut.Find("[data-state-card=plugin] input[role=switch]").HasAttribute("checked"));

        cut.Find("[data-state-card=plugin] input[role=switch]").Change(true);

        dialogs.WaitForAssertion(() => Assert.Contains("Turn on Alpha?", dialogs.Markup));
    }

    // ── The dialog itself ────────────────────────────────────────────────────

    [Theory]
    [InlineData("plugin", "Turn on")]
    [InlineData("application_credential", "Issue key")]
    [InlineData("webhook", "Save")]
    [InlineData("application", "Allow")]
    public void TheDialog_ShowsTheEnginesWordsAndTheRightButtonForEachKind(string kind, string confirm)
    {
        var preview = new ApprovalPreviewResponse
        {
            Kind = kind,
            ItemId = "x",
            Title = "Thing",
            CanDo = ["First ability", "Second ability"],
            SendsDataOut = false,
            Notes = ["A note"],
            StatementHash = "h",
        };

        var cut = Render<ApprovalDialog>(parameters => parameters
            .Add(dialog => dialog.Preview, preview)
            .AddCascadingValue<MediaEngine.Web.Services.Ui.IAppDialogContext>(new NoOpDialogContext()));

        Assert.Equal("Thing", cut.Find("[data-testid=approval-title]").TextContent);
        Assert.Equal(["First ability", "Second ability"], cut.FindAll("[data-testid=approval-can-do] li").Select(li => li.TextContent).ToArray());
        Assert.Contains("No", cut.Find("[data-testid=approval-sends-data]").TextContent, StringComparison.Ordinal);
        Assert.Equal("A note", cut.Find("[data-testid=approval-notes] li").TextContent);
        Assert.Equal(["Cancel", confirm], cut.FindAll("footer button").Select(button => button.TextContent.Trim()).ToArray());
    }

    [Fact]
    public void TheDialog_SaysWhereDataGoes_WhenItLeavesTheMachine()
    {
        var preview = new ApprovalPreviewResponse { Kind = "webhook", Title = "T", SendsDataOut = true, SendsDataTo = "hooks.example.com", StatementHash = "h" };

        var cut = Render<ApprovalDialog>(parameters => parameters
            .Add(dialog => dialog.Preview, preview)
            .AddCascadingValue<MediaEngine.Web.Services.Ui.IAppDialogContext>(new NoOpDialogContext()));

        Assert.Contains("Yes, to hooks.example.com", cut.Find("[data-testid=approval-sends-data]").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void TheDialog_OnAPhone_IsPresentedAsASheet()
    {
        var options = typeof(MediaEngine.Web.Services.Settings.ApprovalFlow)
            .GetField("DialogOptions", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(null) as MediaEngine.Web.Services.Ui.AppDialogOptions;

        Assert.Equal(AppDialogSheetMode.Phone, options!.Sheet);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    [Fact]
    public void RoutingShowsOneOwnerForEachChoice()
    {
        var page = Render<LocalAiSettingsTab>();
        page.WaitForAssertion(() => Assert.Contains("Home GPU", page.Markup));
        Assert.Contains("12 of 12 completed", page.Markup);
        var hardware = Render<LocalAiSettingsTab>(p => p.Add(x => x.Subsection, "advanced"));
        var plugin = Render<AiConnectionPanel>(p => p.Add(x => x.Mode, "plugin"));
        Assert.Contains("Library default · Home GPU", plugin.Find("p").TextContent);
        Assert.True(plugin.Find("[data-settings-save-bar] button").HasAttribute("disabled"));
        var connections = Render<AiConnectionPanel>(p => p.Add(x => x.Mode, "connections"));
        Assert.Empty(connections.FindAll("input"));
        Assert.Contains("Description analysis", plugin.Markup);
        Assert.Contains("Contributor suggestions", plugin.Markup);
        foreach (var (id, label) in new[] { ("series-order", "Series order"), ("smart-filing", "Identify titles"), ("taste-summary", "Taste summary") })
        {
            var feature = Render<AiConnectionPanel>(p => p.Add(x => x.Mode, "plugin").Add(x => x.PluginId, "tuvima.ai-" + id).Add(x => x.ShowMood, false));
            Assert.Contains(label, feature.Markup);
            Capture(id, feature.Markup);
        }
        Capture("connections", connections.Markup);
        connections.FindAll("button").Single(b => b.TextContent.Trim() == "Add AI service").Click();
        Assert.Single(connections.FindAll("input[type=password]"));
        Capture("add", connections.Markup);
        Capture("default", page.Markup);
        Capture("hardware", hardware.Markup);
        Capture("plugin", plugin.Markup);
    }

    [Fact]
    public void CloudAiShowsSeparateSpendingAndConnectionControls()
    {
        _cloud = new("library", 1, new(2, 10), 0.2m, 1.3m, 0.2m,
            [new("Claude", "claude-haiku-4-5-20251001", 0.0059m, 0.072192m, true), new("OpenAI", "gpt-4.1-mini-2025-04-14", 0.0024m, 0.028672m, true)],
            [new("test", "Claude", "Claude", true, false)],
            [new("hold", "Claude", "Sample", 1780000000, 200128, 0.2m, "Held")]);
        foreach (var mode in new[] { "connections", "limits", "personal" })
        {
            var panel = Render<CloudAiPanel>(p => p.Add(x => x.Mode, mode));
            Capture("cloud-" + mode, panel.Markup);
            Assert.Empty(panel.FindAll("input[type=password]"));
            if (mode == "limits")
            {
                Assert.Contains("Daily limit", panel.Markup);
                Assert.DoesNotContain("Add cloud service", panel.Markup);
                continue;
            }
            panel.FindAll("button").Single(b => b.TextContent.Trim() == "Add cloud service").Click();
            Assert.Single(panel.FindAll("input[type=password]"));
            Assert.DoesNotContain("Gemini", panel.Markup);
            Capture("cloud-add-" + mode, panel.Markup);
        }
    }

    [Fact]
    public void CloudAiGuidesFirstUseAndKeepsPauseSeparateFromLimits()
    {
        _cloud = new("owner", 1, new(FollowMonthly: true), 0, 0, 0,
            [new("Claude", "Haiku", 0.005m, 0.072192m, true)], [], []);
        var empty = Render<CloudAiPanel>(p => p.Add(x => x.Mode, "personal"));
        Assert.DoesNotContain("Monthly limit", empty.Markup);
        Assert.Contains("Use Library settings", empty.Markup);
        Capture("personal-empty", empty.Markup);
        _cloud = _cloud with { Accounts = [new("test", "Claude", "Claude", false, false)] };
        var setup = Render<CloudAiPanel>();
        Assert.Contains("Monthly limit", setup.Markup);
        Assert.DoesNotContain("Daily limit (USD)", setup.Markup);
        Assert.Contains("available this month", setup.Markup);
        Assert.Empty(_changes);
        Capture("setup-limit", setup.Markup);
        _cloud = _cloud with { Limits = new(0, 5, FollowMonthly: true) };
        var funded = Render<CloudAiPanel>();
        Assert.DoesNotContain("available this month", funded.Markup);
        Capture("setup-funded", funded.Markup);
        var budget = Render<CloudAiPanel>(p => p.Add(x => x.Mode, "limits"));
        budget.FindAll("button").Single(b => b.TextContent.Trim() == "Pause cloud processing").Click();
        Assert.Equal("pause", Assert.Single(_changes).Operation);
        Assert.Equal(5, _cloud.Limits.Monthly);
        Capture("paused", budget.Markup);
        budget.FindAll("button").Single(b => b.TextContent.Trim() == "Resume cloud processing").Click();
        Assert.Equal("resume", _changes.Last().Operation);
        Assert.Equal(5, _cloud.Limits.Monthly);
    }

    private static void Capture(string page, string markup)
    {
        if (Environment.GetEnvironmentVariable("TUVIMA_AI_PREVIEW") is { Length: > 0 } directory)
        {
            File.WriteAllText(Path.Combine(directory, page + ".html"), markup);
        }
    }

    private async Task<IRenderedComponent<LocalAiSettingsTab>> RenderLocalAiAsync()
    {
        await Services.GetRequiredService<SettingsAttentionState>().StartAsync();
        var cut = Render<LocalAiSettingsTab>();
        cut.WaitForAssertion(() => Assert.Contains("AI features are plugins", cut.Markup));
        return cut;
    }

    private static PluginSummaryResponse AiPlugin(string id, string name, bool enabled) =>
        Plugin(enabled) with { Id = id, Name = name, Description = $"{name} runs on this machine." };

    private static ApprovalPreviewResponse Preview(string kind, string itemId, string title, string hash) => new()
    {
        Kind = kind,
        ItemId = itemId,
        Title = title,
        KindLabel = kind == "plugin" ? "Plugin" : "Local AI feature",
        CanDo = ["Reads your media files"],
        SendsDataOut = kind == "plugin",
        SendsDataTo = kind == "plugin" ? "the internet" : null,
        Notes = kind == "plugin" ? ["Plugins run inside the server without a sandbox. Only turn on plugins you trust."] : [],
        StatementHash = hash,
    };

    private static PluginSummaryResponse Plugin(bool enabled, List<string>? allowedTo = null, string? sendsDataTo = "the internet") => new()
    {
        Id = "a.plugin",
        Name = "Alpha",
        Description = "Alpha does something useful.",
        Enabled = enabled,
        TrustLevel = "official",
        Permissions = ["media.read", "network.http"],
        AllowedTo = allowedTo ?? ["Reads your media files", "Connects to the internet"],
        SendsDataTo = sendsDataTo,
    };

    private void SignInAdministrator()
    {
        AccountProfileGrantDto[] grants =
        [
            new(AccountId, ProfileId, "Test User", null, true, true, true,
                new ProfileAdminProtectionResponse(false, "None", null, 1), 1, DateTimeOffset.UtcNow),
        ];
        _session.Set("token", AccountId, ProfileId, Guid.NewGuid(),
            new DashboardAuthorityResponse(AccountId, ProfileId, true, true, 1, 1, true, true, null, 1, grants, ["settings.administration"], []));
    }

    private sealed class NoOpDialogContext : MediaEngine.Web.Services.Ui.IAppDialogContext
    {
        public Guid Id { get; } = Guid.NewGuid();

        public MediaEngine.Web.Services.Ui.AppDialogOptions Options { get; } = new();

        public string? PresentationClass => null;

        public void Close(MediaEngine.Web.Services.Ui.AppDialogResult? result = null)
        {
        }

        public void Cancel()
        {
        }

        public Task CloseAsync(MediaEngine.Web.Services.Ui.AppDialogResult? result = null) => Task.CompletedTask;

        public Task CancelAsync() => Task.CompletedTask;

        public Task SetOptionsAsync(MediaEngine.Web.Services.Ui.AppDialogOptions options) => Task.CompletedTask;

        public Task SetPresentationClassAsync(string? value) => Task.CompletedTask;

        public void SetCloseGuard(Func<Task<bool>>? guard)
        {
        }

        public IDisposable RegisterCloseGuard(Func<Task<bool>> guard) => new NoOpDisposable();

        private sealed class NoOpDisposable : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }

    /// <summary>The active person comes from the Dashboard session; the cookie principal adds nothing.</summary>
    private sealed class SessionOnlyAuthentication : Microsoft.AspNetCore.Components.Authorization.AuthenticationStateProvider
    {
        public override Task<Microsoft.AspNetCore.Components.Authorization.AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new Microsoft.AspNetCore.Components.Authorization.AuthenticationState(
                new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity())));
    }
}
