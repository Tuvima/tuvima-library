using Bunit;
using MediaEngine.Contracts.Ingestion;
using MediaEngine.Contracts.Library;
using MediaEngine.Web.Components.Settings.LibraryActivity;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Playback;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Web.Tests;

/// <summary>
/// The built Activity page against the approved mockup (spec library-activity, screens 2 to 4, issue 690): the Live tag, the area chips,
/// one compact row of History controls, month headings that read "November 2026 · 3 batches", left-aligned entries with a subtitle, real
/// pictures with a neutral stand-in, and the progress card's ring.
/// </summary>
public sealed class LibraryActivityMatchesMockupTests : AsyncBunitContext
{
    private static readonly Guid Work = Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb");
    private readonly UniverseStateContainer _state = new();
    private IReadOnlyList<ActivityRunDto> _runs = [];
    private IReadOnlyList<MediaEngine.Contracts.Settings.LibraryFolderDto> _libraries = [new() { Id = "movies", Name = "Movies" }];

    private IReadOnlyCollection<string>? _lastRunLibraries;
    private IReadOnlyCollection<string>? _lastRunMediaTypes;
    private IReadOnlyCollection<string>? _lastGroupLibraries;
    private IReadOnlyCollection<string>? _lastGroupMediaTypes;

    public LibraryActivityMatchesMockupTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLocalization();
        Services.AddLogging();
        var api = EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler("get_LastError", _ => null);
            stub.SetHandler(nameof(IEngineApiClient.GetIngestionPresentationAsync), _ => Task.FromResult<IngestionPresentationSnapshotDto?>(new IngestionPresentationSnapshotDto()));
            stub.SetHandler(nameof(IEngineApiClient.GetIngestionQueueProgressAsync), _ => Task.FromResult<IngestionQueueProgressDto?>(new IngestionQueueProgressDto { State = "idle" }));
            stub.SetHandler(nameof(IEngineApiClient.GetLibrariesAsync), _ => Task.FromResult<MediaEngine.Contracts.Settings.LibrariesConfigurationDto?>(
                new MediaEngine.Contracts.Settings.LibrariesConfigurationDto { Libraries = [.. _libraries] }));
            stub.SetHandler(nameof(IEngineApiClient.GetActivityRunsAsync), args =>
            {
                _lastRunLibraries = (IReadOnlyCollection<string>?)args![0];
                _lastRunMediaTypes = (IReadOnlyCollection<string>?)args[8];
                return Task.FromResult<ActivityRunsDto?>(new ActivityRunsDto(_runs, false, DateTimeOffset.UtcNow.AddMinutes(-12)));
            });
            stub.SetHandler(nameof(IEngineApiClient.GetActivityRunGroupsAsync), args =>
            {
                _lastGroupLibraries = (IReadOnlyCollection<string>?)args![1];
                _lastGroupMediaTypes = (IReadOnlyCollection<string>?)args[2];
                return Task.FromResult<ActivityRunGroupsDto?>(new ActivityRunGroupsDto(
                    Guid.NewGuid(),
                    [new ActivityGroupDto("movie:dune", "Dune", "Movies", 1, $"/engine-image/stream/entity/work/{Work:D}/cover?size=s", $"/details/work/{Work:D}?context=watch")],
                    false));
            });
        });
        Services.AddSingleton(api);
        Services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        Services.AddSingleton(_state);
        Services.AddSingleton(provider =>
        {
            var orchestrator = new UIOrchestratorService(
                api,
                _state,
                new ActiveProfileSessionService(provider.GetRequiredService<Microsoft.JSInterop.IJSRuntime>(), api),
                provider.GetRequiredService<IConfiguration>(),
                NullLogger<UIOrchestratorService>.Instance);
            // A normal circuit: the live connection to the Engine is up.
            orchestrator.SetEngineConnectionState(EngineConnectionState.Online);
            return orchestrator;
        });
        Services.AddSingleton(provider => new IngestionLiveDashboardState(api, provider.GetRequiredService<UIOrchestratorService>(), _state));
        Services.AddSingleton(new PlaybackSessionController(null!, api));
        Services.AddSingleton<ActivityNotificationQueue>();
        Services.AddSingleton<ShellActivityState>(); Services.AddSingleton<MediaEngine.Web.Services.Integration.PlayingNowState>();
        Services.AddScoped<MediaEngine.Web.Services.Settings.LibraryKindsState>();
    }

    [Fact]
    public void AnUpdateThatEndsWithFailuresWhileActivityIsOpen_DoesNotTurnTheIndicatorAmber()
    {
        var queue = Services.GetRequiredService<ActivityNotificationQueue>();
        Services.GetRequiredService<ShellActivityState>();
        var cut = Render<LibraryActivityPage>();

        _state.PushIngestionQueueProgress(new IngestionQueueProgressDto { State = "idle", UpdatedAt = DateTimeOffset.UtcNow });
        _state.PushIngestionQueueProgress(new IngestionQueueProgressDto { State = "working", FilesFound = 10, FilesDone = 2, Progress = 0.2, UpdatedAt = DateTimeOffset.UtcNow });
        _state.PushIngestionQueueProgress(new IngestionQueueProgressDto
        {
            State = "idle",
            UpdatedAt = DateTimeOffset.UtcNow,
            Outcomes = new IngestionQueueOutcomesDto { Failed = 1 },
        });

        cut.WaitForAssertion(() => Assert.False(queue.NeedsAttention));
    }

    [Fact]
    public void TheHeader_SaysLiveInGreenWhileConnected_AndNotLiveWhenTheEngineCannotBeReached()
    {
        var cut = Render<LibraryActivityPage>();

        var live = cut.Find("[data-testid='lact-live']");
        Assert.Equal("true", live.GetAttribute("data-live"));
        Assert.Contains("is-live", live.ClassName, StringComparison.Ordinal);
        Assert.Equal("Live", live.TextContent.Trim());

        Services.GetRequiredService<UIOrchestratorService>().SetEngineConnectionState(EngineConnectionState.Offline);
        cut.Render();

        live = cut.Find("[data-testid='lact-live']");
        Assert.Equal("false", live.GetAttribute("data-live"));
        Assert.Equal("Not live", live.TextContent.Trim());
    }

    [Fact]
    public void TheAreaChips_AreOutlinedInTheirAreaColour_AndAllLibrariesIsAPlainOnOffChipWithNoArrow()
    {
        var cut = Render<LibraryActivityPage>();

        var chips = cut.FindAll("[data-testid='lact-chips'] button");
        Assert.Equal(["All libraries", "Watch", "Listen", "Read"], chips.Select(chip => chip.TextContent.Trim()).ToArray());
        Assert.Contains("lact-chip--all", chips[0].ClassName, StringComparison.Ordinal);
        Assert.All(chips, chip => Assert.Contains("lact-chip", chip.ClassName, StringComparison.Ordinal));
        Assert.Contains("lib-area--watch", chips[1].ClassName, StringComparison.Ordinal);
        Assert.Contains("lib-area--listen", chips[2].ClassName, StringComparison.Ordinal);
        Assert.Contains("lib-area--read", chips[3].ClassName, StringComparison.Ordinal);
        Assert.Empty(chips[0].QuerySelectorAll("svg"));
        Assert.Empty(chips[1].QuerySelectorAll("svg"));
        Assert.Equal("true", chips[0].GetAttribute("aria-pressed"));

        chips[1].Click();

        chips = cut.FindAll("[data-testid='lact-chips'] button");
        Assert.Equal("true", chips[1].GetAttribute("aria-pressed"));
        Assert.Equal("false", chips[0].GetAttribute("aria-pressed"));
    }

    [Fact]
    public void ThePageDrawsItsOwnTitleOnlyWhenItsHostDoesNotNameIt_SoTheTitleAppearsOnceInEachPlace()
    {
        var standalone = Render<LibraryActivityPage>();
        Assert.Equal("Activity", Assert.Single(standalone.FindAll("h1")).TextContent.Trim());

        var hosted = Render<LibraryActivityPage>(parameters => parameters.Add(page => page.ShowTitle, false));
        Assert.Empty(hosted.FindAll("h1"));
        Assert.Single(hosted.FindAll("[data-testid='lact-live']"));
    }

    [Fact]
    public void BothHosts_TheSettingsFrameAndALibrarysActivityTab_NameThePageThemselves()
    {
        var root = FindRepoRoot();
        var settings = File.ReadAllText(Path.Combine(root, "src", "MediaEngine.Web", "Components", "Pages", "Settings.razor"));
        var shell = File.ReadAllText(Path.Combine(root, "src", "MediaEngine.Web", "Components", "Settings", "Libraries", "LibraryShell.razor"));

        Assert.Contains("<LibraryActivityPage ShowTitle=\"false\" />", File.ReadAllText(Path.Combine(root, "src", "MediaEngine.Web", "Components", "Settings", "PlayingNow", "ServerActivityPage.razor")), StringComparison.Ordinal);
        Assert.Contains("<LibraryActivityPage LibraryId=\"@Library.Id\" ShowTitle=\"false\" />", shell, StringComparison.Ordinal);
    }

    [Fact]
    public void WithNoLibrariesAtAll_AnEmptyHistoryOffersAddLibrary()
    {
        _libraries = [];

        var cut = Render<LibraryActivityPage>();

        cut.WaitForAssertion(() => Assert.Contains("Nothing has been added yet", cut.Markup, StringComparison.Ordinal));
        Assert.Contains("Add library", cut.Find(".lact-history .app-page-state").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void WithLibraries_AnEmptyHistoryDoesNotOfferAddLibrary()
    {
        var cut = Render<LibraryActivityPage>();

        cut.WaitForAssertion(() => Assert.Contains("Nothing has been added in this time", cut.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain("Add library", cut.Find(".lact-history").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void TheHistoryControls_SitInOneRowBesideTheHeading_WithNoLabelsAboveAndLast30DaysChosen()
    {
        var cut = Render<LibraryActivityPage>();

        var head = cut.Find(".lact-history__head");
        Assert.Equal("History", cut.Find("#lact-history-title").TextContent.Trim());
        var row = head.QuerySelector(".app-filter-row.lact-controls");
        Assert.NotNull(row);
        Assert.Single(row!.QuerySelectorAll(".lact-controls__search"));
        Assert.Equal(3, row.QuerySelectorAll(".lact-controls__select").Length);
        Assert.Empty(cut.FindAll(".lact-history .app-field__label"));
        Assert.Contains("Search history", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("Last 30 days", row.QuerySelector(".lact-controls__select--range")!.TextContent, StringComparison.Ordinal);
        Assert.Contains("Newest first", row.QuerySelector(".lact-controls__select--sort")!.TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void AMonthHeading_ReadsTheMonthAndYearThenAMutedBatchCount_AndCollapsesOnClick()
    {
        // Both batches start at the very beginning of the current local month, so they share one month heading whatever the clock says
        // (a "90 minutes ago" batch lands in the previous month during the first hours of the 1st).
        var now = DateTimeOffset.Now;
        var monthStart = new DateTimeOffset(new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Local));
        _runs = [Run(monthStart), Run(monthStart.AddMilliseconds(1))];

        var cut = Render<LibraryActivityPage>();

        var toggle = cut.WaitForElement("[data-testid='lact-month-toggle']");
        var expected = $"{now:MMMM yyyy} · 2 batches";
        Assert.Equal(expected, string.Join(' ', toggle.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
        Assert.DoesNotContain("batches" + "batches", toggle.TextContent, StringComparison.Ordinal);
        Assert.Contains("lact-group__count", toggle.QuerySelector("span")!.ClassName, StringComparison.Ordinal);
        Assert.Equal("true", toggle.GetAttribute("aria-expanded"));
        Assert.Equal(2, cut.FindAll("[data-testid='lact-entry']").Count);

        toggle.Click();

        Assert.Empty(cut.FindAll("[data-testid='lact-entry']"));
        Assert.Equal("false", cut.Find("[data-testid='lact-month-toggle']").GetAttribute("aria-expanded"));
    }

    [Fact]
    public void AnOlderYear_StartsCollapsedWithItsBatchCount()
    {
        _runs = [Run(new DateTimeOffset(DateTimeOffset.Now.Year - 1, 6, 5, 12, 0, 0, DateTimeOffset.Now.Offset))];

        var cut = Render<LibraryActivityPage>();

        var toggle = cut.WaitForElement("[data-testid='lact-year-toggle']");
        Assert.Equal($"{DateTimeOffset.Now.Year - 1} · 1 batch", string.Join(' ', toggle.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
        Assert.Equal("false", toggle.GetAttribute("aria-expanded"));
        Assert.Empty(cut.FindAll("[data-testid='lact-entry']"));
    }

    [Fact]
    public void AnEntry_IsOneLeftAlignedRow_WithATitleOneCountsLineCoversAndCompleted()
    {
        _runs =
        [
            Run(DateTimeOffset.Now.AddMinutes(-30), [new ActivityRunCountDto("Movies", 12), new ActivityRunCountDto("TV", 85), new ActivityRunCountDto("Music", 51)],
                [new ActivityCoverDto($"/engine-image/stream/entity/work/{Work:D}/cover?size=t", "Movies", "Dune"), new ActivityCoverDto(null, "Movies", "No art")]),
        ];

        var cut = Render<LibraryActivityPage>();

        var entry = cut.WaitForElement("[data-testid='lact-entry']");
        Assert.Contains("lact-box__toggle", entry.QuerySelector("[data-testid='lact-entry-toggle']")!.ClassName, StringComparison.Ordinal);
        Assert.Equal("148 items added", entry.QuerySelector(".lact-box__what strong")!.TextContent.Trim());
        Assert.Equal("85 episodes · 51 tracks · 12 movies", entry.QuerySelector("[data-testid='lact-entry-line']")!.TextContent.Trim());
        Assert.Equal("Completed · Took 5 min", entry.QuerySelector("[data-testid='lact-entry-status']")!.TextContent.Trim());
        // The row order is what, covers, status, chevron: left to right, never one centred stack.
        var order = entry.QuerySelectorAll(".lact-box__toggle > span").Select(span => (span.ClassName ?? string.Empty).Split(' ')[0]).ToArray();
        Assert.Equal(["lact-box__what", "lact-box__covers", "lact-box__status", "lact-box__chevron"], order);
    }

    [Fact]
    public void ACoverOnTheDashboardsOwnOrigin_IsDrawnAsAnImage_AndANoCoverOrBrokenOneAsANeutralStandIn()
    {
        _runs =
        [
            Run(DateTimeOffset.Now.AddMinutes(-30), [new ActivityRunCountDto("Movies", 2)],
                [new ActivityCoverDto($"/engine-image/stream/entity/work/{Work:D}/cover?size=t", "Movies", "Dune"), new ActivityCoverDto(null, "Movies", "No art")]),
        ];

        var cut = Render<LibraryActivityPage>();

        var covers = cut.WaitForElements(".lact-box__covers .lact-cover");
        var image = Assert.Single(covers[0].QuerySelectorAll("img"));
        Assert.StartsWith("/engine-image/stream/entity/work/", image.GetAttribute("src"), StringComparison.Ordinal);
        Assert.Single(covers[1].QuerySelectorAll("[data-testid='lact-picture-empty']"));
        Assert.Empty(covers[1].QuerySelectorAll("img"));

        // A picture that will not load is replaced by the same stand-in, never the browser's broken-image mark.
        cut.Find(".lact-box__covers img").TriggerEvent("onerror", new Microsoft.AspNetCore.Components.Web.ErrorEventArgs());

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(2, cut.FindAll(".lact-box__covers [data-testid='lact-picture-empty']").Count);
            Assert.Empty(cut.FindAll(".lact-box__covers img"));
        });
    }

    [Fact]
    public void AnOpenedBatchThatHoldsSeveralKinds_OffersAChipForEachKindWithItsCount_AndAllFirst()
    {
        _runs = [Run(DateTimeOffset.Now.AddMinutes(-30), [new ActivityRunCountDto("Books", 3), new ActivityRunCountDto("Movies", 2)], [])];

        var cut = Render<LibraryActivityPage>();
        cut.WaitForElement("[data-testid='lact-entry-toggle']").Click();

        var open = cut.WaitForElement("[data-testid='lact-open']");
        var chips = open.QuerySelectorAll("[data-testid='lact-batch-chips'] button").Select(chip => string.Join(' ', chip.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))).ToList();
        Assert.Equal(["All 5", "Books 3", "Movies 2"], chips);
        Assert.Empty(cut.FindAll(".lact-kind-chip"));
        Assert.Empty(cut.FindAll(".lact-kinds"));
    }

    [Fact]
    public void WithWatchPicked_TheTimelineAndAnOpenedBatchAreBothAskedForOnlyTheWatchKinds()
    {
        _runs = [Run(DateTimeOffset.Now.AddMinutes(-30), [new ActivityRunCountDto("Movies", 2)], [])];
        var cut = Render<LibraryActivityPage>();
        cut.WaitForAssertion(() => Assert.Empty(_lastRunMediaTypes ?? []));

        ClickChip(cut, 1);

        cut.WaitForAssertion(() => Assert.Equal(["Movies", "TV", "Videos"], _lastRunMediaTypes));
        cut.WaitForElement("[data-testid='lact-entry-toggle']").Click();
        cut.WaitForAssertion(() => Assert.Equal(["Movies", "TV", "Videos"], _lastGroupMediaTypes));

        ClickChip(cut, 3);

        cut.WaitForAssertion(() => Assert.Equal(["Books", "Comics"], _lastRunMediaTypes));
    }

    /// <summary>
    /// Clicks a chip found fresh from the current render. A re-render between finding and clicking (the page reloads while a chip is
    /// picked) leaves the found button without its handler, so the click is tried again on the new render instead of failing the test.
    /// </summary>
    private static void ClickChip(IRenderedComponent<LibraryActivityPage> cut, int index) =>
        cut.WaitForAssertion(
            () =>
            {
                try
                {
                    cut.FindAll("[data-testid='lact-chips'] button")[index].Click();
                }
                catch (Bunit.Rendering.UnknownEventHandlerIdException)
                {
                    Assert.Fail("The chip was re-rendered before the click; trying again on the new render.");
                }
            },
            TimeSpan.FromSeconds(10));

    [Fact]
    public void ALibrarysOwnActivityTab_AsksTheTimelineAndAnOpenedBatchForThatLibraryOnly()
    {
        _runs = [Run(DateTimeOffset.Now.AddMinutes(-30), [new ActivityRunCountDto("Movies", 2)], [])];

        var cut = Render<LibraryActivityPage>(parameters => parameters.Add(page => page.LibraryId, "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"));
        cut.WaitForElement("[data-testid='lact-entry-toggle']").Click();

        cut.WaitForAssertion(() => Assert.Equal(["aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"], _lastGroupLibraries));
        Assert.Equal(["aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"], _lastRunLibraries);
        Assert.Empty(_lastRunMediaTypes ?? []);
        Assert.Empty(cut.FindAll("[data-testid='lact-chips']"));
    }

    [Fact]
    public void AnOpenedBatch_IsItsOwnPanelUnderTheLine_AndARowWithAPageLinksToItWithASmallCover()
    {
        _runs = [Run(DateTimeOffset.Now.AddMinutes(-30), [new ActivityRunCountDto("Movies", 1)], [])];

        var cut = Render<LibraryActivityPage>();
        cut.WaitForElement("[data-testid='lact-entry-toggle']").Click();

        var open = cut.WaitForElement("[data-testid='lact-open']");
        Assert.Empty(cut.FindAll(".lact-box [data-testid='lact-open']"));
        // The oversized tiles are gone (#1107): one table row with a small cover, the title as a link, and Type, Size and Status.
        Assert.Empty(open.QuerySelectorAll("[data-testid='activity-tile']"));
        var row = open.QuerySelector("[data-testid='lact-batch-row']")!;
        Assert.Equal($"/details/work/{Work:D}?context=watch", row.QuerySelector("a")!.GetAttribute("href"));
        Assert.Equal("Dune", row.QuerySelector("a")!.TextContent.Trim());
        Assert.Single(row.QuerySelectorAll(".lact-batch__cover img"));
        Assert.Equal("Movies", row.QuerySelector(".lact-batch__type")!.TextContent.Trim());
        Assert.Equal("Done", row.QuerySelector(".lact-batch__status")!.TextContent.Trim());
    }

    [Fact]
    public void WhileSomethingRuns_TheProgressCardIsTheSlimCard_WithTheSharedIconAndTheNeedReviewPillInTheWarningColour()
    {
        var cut = Render<LibraryActivityProgressCard>(parameters => parameters
            .Add(card => card.Queue, new IngestionQueueProgressDto { State = "working", FilesFound = 10, FilesDone = 4, Progress = 0.4, StartedAt = DateTimeOffset.UtcNow.AddMinutes(-8) })
            .Add(card => card.Presentation, new IngestionPresentationSnapshotDto { IsRunning = true, NeedReviewCount = 20, ReadyGroups = 920 }));

        Assert.Empty(cut.FindAll("[data-testid='activity-progress-started']"));
        Assert.NotNull(cut.Find(".lact-progress .app-sync-icon .app-sync-icon__ring"));
        Assert.Equal("40%", string.Join(' ', cut.Find(".app-progress-bar__value").TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
        var review = cut.Find("a.lact-progress__pill");
        Assert.Equal("/settings/review", review.GetAttribute("href"));
        Assert.Contains("20 need review", review.TextContent, StringComparison.Ordinal);

        var css = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "MediaEngine.Web", "Components", "Settings", "LibraryActivity", "LibraryActivityProgressCard.razor.css"));
        var pill = css[css.IndexOf(".lact-progress__pill {", StringComparison.Ordinal)..];
        pill = pill[..pill.IndexOf('}', StringComparison.Ordinal)];
        Assert.Contains("var(--tl-status-warning)", pill, StringComparison.Ordinal);
        Assert.Contains("var(--tl-status-warning-soft)", pill, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0.996, "working", 99)]
    [InlineData(0.4, "working", 40)]
    [InlineData(1.0, "idle", 100)]
    public void ThePercent_IsRoundedDown_AndNeverHundredWhileStillWorking(double progress, string state, int expected)
    {
        var snapshot = new IngestionQueueProgressDto { State = state, Progress = progress, FilesFound = 10 };

        Assert.Equal(expected, MediaEngine.Web.Components.Settings.IngestionQueueProgressText.Percent(snapshot));
    }

    [Fact]
    public void WhenNothingRuns_TheUpToDateCardIsOnePlainLine_WithNoIconAndNoBar()
    {
        var cut = Render<LibraryActivityProgressCard>(parameters => parameters.Add(card => card.LastCompleted, DateTimeOffset.UtcNow.AddMinutes(-12)));

        var line = cut.Find("[data-testid='activity-up-to-date']");
        Assert.Equal("Everything is up to date · Last completed scan 12 minutes ago", string.Join(' ', line.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
        Assert.Empty(line.QuerySelectorAll("svg"));
        Assert.Empty(cut.FindAll(".app-progress-bar"));
    }

    [Fact]
    public void TheWords_ForTheTitleCountAndTheMarkerFollowTheMockup()
    {
        Assert.Equal("2 titles", LibraryActivityText.TitlesCount(2));
        Assert.Equal("1 title", LibraryActivityText.TitlesCount(1));
        Assert.Equal("4 new episodes", LibraryActivityText.MarkerLine(new ActivityTitleMarkerDto(Guid.NewGuid(), ActivityRunKindNames.Added, DateTimeOffset.Now, 4), "TV"));
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MediaEngine.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }

    private static ActivityRunDto Run(
        DateTimeOffset started,
        IReadOnlyList<ActivityRunCountDto>? counts = null,
        IReadOnlyList<ActivityCoverDto>? covers = null,
        string kind = ActivityRunKindNames.Added)
        => new(
            Guid.NewGuid(), "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa", "Library", kind, ActivityRunStatusNames.Completed,
            started, started.AddMinutes(5), counts?.Sum(count => count.Count) ?? 1,
            counts ?? [new ActivityRunCountDto("Movies", 1)], covers ?? []);
}

