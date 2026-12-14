using System.Globalization;
using Bunit;
using MediaEngine.Contracts.Details;
using MediaEngine.Contracts.Playback;
using MediaEngine.Web.Components.Details;
using MediaEngine.Web.Components.Editor;
using MediaEngine.Web.Components.Settings.MobileVersions;
using MediaEngine.Web.Services.Editing;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Settings;
using MediaEngine.Web.Services.Theming;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

/// <summary>
/// Mobile versions of films, Dashboard side (spec mobile-versions-of-films WP5 and WP12): the shared card and the weekly hours grid, the film menu's
/// "Mobile version" row, the editor's Versions tab, and the Tools and setup rows. The Engine is a hand-written stub; nothing here reaches a real one.
/// </summary>
public sealed class MobileVersionsDashboardTests : AsyncBunitContext
{
    private static readonly Guid FilmId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private MobileVersionSettingsDto _settings = new() { Enabled = true, ActiveHours = MobileVersionHoursGrid.Nights().ToDto() };
    private MobileVersionStatusDto _status = new()
    {
        State = "running",
        DoneCount = 112,
        WaitingCount = 368,
        Libraries = [new MobileVersionLibraryDto { LibraryId = "films", Name = "Films", Enabled = true }],
    };
    private FilmVersionsDto _film = new() { WorkId = FilmId };
    private readonly List<MobileVersionSettingsDto> _saved = [];
    private readonly List<string> _filmCalls = [];

    public MobileVersionsDashboardTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLocalization();
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetMobileVersionSettingsAsync), _ => Task.FromResult<MobileVersionSettingsDto?>(Copy(_settings)));
            stub.SetHandler(nameof(IEngineApiClient.SaveMobileVersionSettingsAsync), args =>
            {
                var posted = (MobileVersionSettingsDto)args![0]!;
                _saved.Add(Copy(posted));
                _settings = Copy(posted);
                return Task.FromResult<MobileVersionSettingsDto?>(Copy(posted));
            });
            stub.SetHandler(nameof(IEngineApiClient.GetMobileVersionStatusAsync), _ => Task.FromResult<MobileVersionStatusDto?>(_status));
            stub.SetHandler(nameof(IEngineApiClient.GetFilmVersionsAsync), _ => Task.FromResult<FilmVersionsDto?>(_film));
            stub.SetHandler(nameof(IEngineApiClient.MakeFilmVersionNowAsync), args =>
            {
                _filmCalls.Add($"make:{args![1]}");
                return Task.FromResult<FilmVersionsDto?>(_film);
            });
            stub.SetHandler(nameof(IEngineApiClient.RemoveFilmVersionAsync), args =>
            {
                _filmCalls.Add($"remove:{args![1]}");
                return Task.FromResult<FilmVersionsDto?>(_film);
            });
            stub.SetHandler(nameof(IEngineApiClient.AddFilmVersionAsync), args =>
            {
                _filmCalls.Add($"add:{args![1]}");
                _film.Versions.Add(new FilmVersionDto { Id = Guid.NewGuid(), Label = (string)args[1]!, State = MobileVersionWire.StateWaiting });
                return Task.FromResult<FilmVersionsDto?>(_film);
            });
            stub.SetHandler(nameof(IEngineApiClient.KeepFilmVersionAsync), args =>
            {
                _filmCalls.Add($"keep:{args![1]}:{args[2]}");
                return Task.FromResult<FilmVersionsDto?>(_film);
            });
            stub.SetHandler(nameof(IEngineApiClient.CancelFilmVersionAsync), args =>
            {
                _filmCalls.Add($"cancel:{args![1]}");
                return Task.FromResult<FilmVersionsDto?>(_film);
            });
            stub.SetHandler(nameof(IEngineApiClient.KeepFilmVersionForNowAsync), args =>
            {
                _filmCalls.Add($"keep-for-now:{args![1]}");
                return Task.FromResult<FilmVersionsDto?>(_film);
            });
            stub.SetHandler(nameof(IEngineApiClient.KeepAllPlannedMobileVersionsAsync), _ =>
            {
                _filmCalls.Add("keep-all");
                _status.CleanupWarning = null;
                return Task.FromResult<MobileVersionStatusDto?>(_status);
            });
            stub.SetHandler(nameof(IEngineApiClient.RunMobileVersionsNowAsync), _ =>
            {
                _filmCalls.Add("run-now");
                _status.RunNowActive = true;
                _status.State = "running";
                return Task.FromResult<MobileVersionStatusDto?>(_status);
            });
        }));
        Services.AddScoped<MobileVersionsState>();
    }

    private static MobileVersionSettingsDto Copy(MobileVersionSettingsDto source) => new()
    {
        Enabled = source.Enabled,
        ActiveHours = source.ActiveHours.Select(day => new MobileVersionActiveDayDto { Day = day.Day, Hours = [.. day.Hours] }).ToList(),
        AlsoWhenIdle = source.AlsoWhenIdle,
        PausedUntil = source.PausedUntil,
        PausedUntilResumed = source.PausedUntilResumed,
        BackgroundSlotShare = source.BackgroundSlotShare,
        High = source.High,
        Cleanup = source.Cleanup,
    };

    private async Task<MobileVersionsState> LoadedStateAsync()
    {
        var state = Services.GetRequiredService<MobileVersionsState>();
        await state.LoadAsync();
        return state;
    }

    // ---- The hours grid model ----

    [Fact]
    public void TheNightsShortcut_ReadsAsNightlyOneToFive_AndRoundTripsThroughTheWire()
    {
        var grid = MobileVersionHoursGrid.Nights();

        // The clock text uses the region's own spacing before AM; to the eye it reads "Nightly, 1:00 AM to 5:00 AM".
        Assert.Equal("Nightly, 1:00 AM to 5:00 AM", grid.Summary(CultureInfo.GetCultureInfo("en-US")).Replace(' ', ' '));
        var again = MobileVersionHoursGrid.FromDto(grid.ToDto());
        Assert.Equal(grid.TotalHoursOn, again.TotalHoursOn);
        Assert.True(again.IsOn(3, 2));
        Assert.False(again.IsOn(3, 9));
    }

    [Fact]
    public void ClearingTheGrid_SaysNoHoursChosen()
    {
        Assert.Equal("No hours chosen", MobileVersionHoursGrid.Nights().Clear().Summary(CultureInfo.GetCultureInfo("en-US")));
    }

    [Fact]
    public void ADifferentDayPattern_ReadsAsCustomHoursWithTheWeeklyTotal()
    {
        var grid = MobileVersionHoursGrid.Nights();
        grid.Set(0, 12, true);

        Assert.StartsWith("Custom hours", grid.Summary(CultureInfo.GetCultureInfo("en-US")), StringComparison.Ordinal);
    }

    // ---- The shared card ----

    [Fact]
    public async Task TheCard_ShowsTheSwitchOnAndTheNightlySummary_FromTheSavedValue()
    {
        await LoadedStateAsync();

        var cut = Render<MobileVersionsCard>();

        Assert.True(cut.Find("[data-testid=mv-enabled] input").HasAttribute("checked"));
        Assert.Contains("Nightly", cut.Find("[data-testid=mv-summary]").TextContent, StringComparison.Ordinal);
        Assert.Contains("Change hours", cut.Find("[data-testid=mv-change-hours]").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SwitchingTheCardOff_SavesDisabledAtOnce_AndKeepsTheHours()
    {
        await LoadedStateAsync();
        var cut = Render<MobileVersionsCard>();

        cut.Find("[data-testid=mv-enabled] input").Change(false);

        cut.WaitForAssertion(() => Assert.Single(_saved));
        Assert.False(_saved[0].Enabled);
        Assert.Equal(MobileVersionHoursGrid.Nights().TotalHoursOn, MobileVersionHoursGrid.FromDto(_saved[0].ActiveHours).TotalHoursOn);
    }

    [Fact]
    public async Task TheAlsoWhenIdleSwitch_SavesAtOnce_WithoutTouchingTheOtherSettings()
    {
        await LoadedStateAsync();
        var cut = Render<MobileVersionsCard>();

        cut.Find("[data-testid=mv-idle] input").Change(true);

        cut.WaitForAssertion(() => Assert.Single(_saved));
        Assert.True(_saved[0].AlsoWhenIdle);
        Assert.True(_saved[0].Enabled);
    }

    [Fact]
    public async Task ChangeHoursInSetup_OpensTheWeeklyGridUnderTheCard()
    {
        await LoadedStateAsync();
        var cut = Render<MobileVersionsCard>(parameters => parameters.Add(card => card.InlineHours, true).Add(card => card.ShowIdleSwitch, false));
        Assert.Empty(cut.FindAll("[data-testid=mv-grid]"));
        Assert.Empty(cut.FindAll("[data-testid=mv-idle]"));

        cut.Find("[data-testid=mv-change-hours]").Click();

        Assert.Single(cut.FindAll("[data-testid=mv-grid]"));
    }

    // ---- The hours grid component ----

    [Fact]
    public void TheWeekGrid_DrawsSevenDaysOfTwentyFourHours_AndAClickChangesOneHour()
    {
        MobileVersionHoursGrid? changed = null;
        var grid = MobileVersionHoursGrid.Nights();
        var cut = Render<MobileVersionHoursEditor>(parameters => parameters
            .Add(editor => editor.Grid, grid)
            .Add(editor => editor.Changed, next => changed = next));

        var cells = cut.FindAll("[data-testid=mv-grid] button.mv-hours__cell");
        Assert.Equal(7 * 24, cells.Count);

        // Monday 12 AM is off: pressing it switches it on and letting go says the change is finished.
        cells[0].PointerDown();
        cut.Find("[data-testid=mv-hours]").PointerUp();

        Assert.NotNull(changed);
        Assert.True(changed!.IsOn(0, 0));
    }

    [Fact]
    public void TheWeekGrid_AKeyboardActivation_TogglesTheHourAtOnce()
    {
        MobileVersionHoursGrid? changed = null;
        var cut = Render<MobileVersionHoursEditor>(parameters => parameters
            .Add(editor => editor.Grid, MobileVersionHoursGrid.Nights())
            .Add(editor => editor.Changed, next => changed = next));

        // A click with no pointer behind it (Detail 0) is Enter or Space on the focused hour.
        cut.FindAll("[data-testid=mv-grid] button.mv-hours__cell")[1].Click(new Microsoft.AspNetCore.Components.Web.MouseEventArgs { Detail = 0 });

        Assert.NotNull(changed);
        Assert.False(changed!.IsOn(0, 1));
    }

    [Fact]
    public void TheClearShortcut_EmptiesTheGridAndReportsIt()
    {
        MobileVersionHoursGrid? changed = null;
        var cut = Render<MobileVersionHoursEditor>(parameters => parameters
            .Add(editor => editor.Grid, MobileVersionHoursGrid.Nights())
            .Add(editor => editor.Changed, next => changed = next));

        cut.Find("[data-testid=mv-shortcut-clear]").Click();

        Assert.NotNull(changed);
        Assert.Equal(0, changed!.TotalHoursOn);
    }

    // ---- The film's "..." menu row ----

    [Theory]
    [InlineData(MobileVersionWire.StateReady, MobileVersionWire.QueueReady, 966_367_641L, 0, "Ready · 0.9 GB")]
    [InlineData(MobileVersionWire.StatePreparing, MobileVersionWire.QueuePreparing, 0L, 35, "Preparing · 35%")]
    [InlineData(MobileVersionWire.StateWaiting, MobileVersionWire.QueueQueuedForTonight, 0L, 0, "Waiting for tonight")]
    [InlineData(MobileVersionWire.StateWaiting, MobileVersionWire.QueueNotEnoughSpace, 0L, 0, "Not enough space")]
    [InlineData(MobileVersionWire.StateWaiting, MobileVersionWire.QueueCheckingComputer, 0L, 0, "Checking this computer")]
    [InlineData(MobileVersionWire.StateWaiting, MobileVersionWire.QueueTryingAgain, 0L, 0, "Trying again")]
    [InlineData(MobileVersionWire.StateFailed, null, 0L, 0, "Trying again")]
    public void TheMenuRow_SaysOnlyTheStateInWords(string state, string? queueState, long bytes, int percent, string expected)
    {
        var film = new FilmVersionsDto
        {
            WorkId = FilmId,
            Versions = [new FilmVersionDto { Label = MobileVersionWire.LabelMobile, State = state, QueueState = queueState, SizeBytes = bytes, ProgressPct = percent }],
        };

        Assert.Equal(expected, MobileVersionWords.MenuState(film));
    }

    [Fact]
    public void TheMenuRow_ForAFilmInAReadOnlyFolder_SaysNotAvailableAndWhy()
    {
        var film = new FilmVersionsDto { WorkId = FilmId, ReadOnlyReason = "folder is read-only" };

        Assert.Equal("Not available · folder is read-only", MobileVersionWords.MenuState(film));
    }

    [Fact]
    public void TheMenuRow_WhileEverythingIsPaused_SaysPausedFromTheQueueStateWithoutTheAdministratorStatus()
    {
        var film = new FilmVersionsDto
        {
            WorkId = FilmId,
            Versions = [new FilmVersionDto { State = MobileVersionWire.StateWaiting, QueueState = MobileVersionWire.QueuePaused }],
        };

        Assert.Equal("Paused", MobileVersionWords.MenuState(film));
    }

    [Fact]
    public void TheMenuRow_IsADashboardOnlyAction_ThatTheMenuDrawsWithItsStateOnTheSameLine()
    {
        var film = new FilmVersionsDto
        {
            WorkId = FilmId,
            Versions = [new FilmVersionDto { Label = MobileVersionWire.LabelMobile, State = MobileVersionWire.StateReady, QueueState = MobileVersionWire.QueueReady, SizeBytes = 966_367_641L }],
        };
        var action = MobileVersionDetailAction.For(film);

        var cut = Render<ManageActionsMenu>(parameters => parameters.Add(menu => menu.Actions, [action]));

        Assert.Equal("Mobile version", cut.Find(".tl-detail-menu-item__split > span").TextContent);
        Assert.Equal("Ready · 0.9 GB", cut.Find("[data-testid=detail-menu-state]").TextContent);
        Assert.DoesNotContain(MobileVersionDetailAction.Key, DetailActionKeys.Handled);
        Assert.True(DetailMenuGrouping.IsEditShortcut(action));
    }

    [Fact]
    public void TheMenuRow_SitsBetweenMarkAsWatchedAndEdit()
    {
        var actions = new List<DetailAction>
        {
            new() { Key = DetailActionKeys.Edit, Label = "Edit" },
            MobileVersionDetailAction.For(new FilmVersionsDto { WorkId = FilmId }),
            new() { Key = DetailActionKeys.StatusComplete, Label = "Mark as watched" },
        };

        var order = DetailMenuGrouping.Arrange(actions).Select(entry => entry.Action.Label).ToList();

        Assert.True(order.IndexOf("Mark as watched") < order.IndexOf("Mobile version"));
        Assert.True(order.IndexOf("Mobile version") < order.IndexOf("Edit"));
    }

    // ---- The editor's Versions tab ----

    [Fact]
    public void AFilmEditor_HasAVersionsTabAfterHistory_AndOtherKindsDoNot()
    {
        var fields = new ItemFieldEditSession(EngineApiClientStub.CreateDefault());

        var film = EditorTabRules.For(EditorHeaderTestData.Config("movie", "details", "artwork", "match", "bookmarks", "history"), fields, showHistory: true);
        var episode = EditorTabRules.For(EditorHeaderTestData.Config("episode", "details", "artwork", "match", "history"), fields, showHistory: true);

        Assert.Equal(EditTool.Versions, film[^1].Tool);
        Assert.Equal("Versions", film[^1].Label);
        Assert.Equal(EditTool.History, film[^2].Tool);
        Assert.DoesNotContain(episode, tab => tab.Tool == EditTool.Versions);
    }

    [Fact]
    public async Task TheVersionsTab_ListsMobileFirstThenTheExtras_EachWithItsState()
    {
        _film.Versions =
        [
            new FilmVersionDto { Id = Guid.NewGuid(), Label = MobileVersionWire.LabelHigh, State = MobileVersionWire.StateReady, SizeBytes = 3_000_000_000L },
            new FilmVersionDto { Id = Guid.NewGuid(), Label = MobileVersionWire.LabelMobile, State = MobileVersionWire.StatePreparing, ProgressPct = 35 },
        ];

        var cut = Render<EditorVersionsTool>(parameters => parameters.Add(tool => tool.EntityId, FilmId));
        await cut.WaitForStateAsync(() => cut.FindAll("[data-testid=editor-version-row]").Count == 2);

        var rows = cut.FindAll("[data-testid=editor-version-row]");
        Assert.Equal("mobile", rows[0].GetAttribute("data-version"));
        Assert.Equal("high", rows[1].GetAttribute("data-version"));
        Assert.Contains("Preparing · 35%", rows[0].TextContent, StringComparison.Ordinal);
        Assert.Contains("Ready", rows[1].TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void TheVersionsTab_MakeNowAndRemove_ActAtOnceOnTheEngine()
    {
        _film.Versions =
        [
            new FilmVersionDto { Id = Guid.NewGuid(), Label = MobileVersionWire.LabelMobile, State = MobileVersionWire.StateWaiting },
            new FilmVersionDto { Id = Guid.NewGuid(), Label = MobileVersionWire.LabelHigh, State = MobileVersionWire.StateReady, SizeBytes = 3_000_000_000L },
        ];
        var cut = Render<EditorVersionsTool>(parameters => parameters.Add(tool => tool.EntityId, FilmId));
        cut.WaitForElement("[data-testid=editor-version-make-now]");

        cut.Find("[data-testid=editor-version-make-now]").Click();
        cut.Find("[data-testid=editor-version-remove]").Click();

        cut.WaitForAssertion(() => Assert.Equal(["make:mobile", "remove:high"], _filmCalls));
    }

    [Fact]
    public void TheVersionsTab_KeepForGood_IsOfferedForAnExtraOnly_AndSavesAtOnce()
    {
        _film.Versions =
        [
            new FilmVersionDto { Id = Guid.NewGuid(), Label = MobileVersionWire.LabelMobile, State = MobileVersionWire.StateReady, SizeBytes = 900_000_000L },
            new FilmVersionDto { Id = Guid.NewGuid(), Label = MobileVersionWire.LabelHigh, State = MobileVersionWire.StateReady, SizeBytes = 3_000_000_000L },
        ];
        var cut = Render<EditorVersionsTool>(parameters => parameters.Add(tool => tool.EntityId, FilmId));
        cut.WaitForElement("[data-testid=editor-version-keep]");

        Assert.Single(cut.FindAll("[data-testid=editor-version-keep]"));
        cut.Find("[data-testid=editor-version-keep] input").Change(true);

        cut.WaitForAssertion(() => Assert.Equal(["keep:high:True"], _filmCalls));
    }

    [Fact]
    public void TheVersionsTab_AddHigh_IsOfferedOnlyWhenTheFilmHasNoHighYet()
    {
        _film.Versions = [new FilmVersionDto { Id = Guid.NewGuid(), Label = MobileVersionWire.LabelMobile, State = MobileVersionWire.StateReady }];
        var cut = Render<EditorVersionsTool>(parameters => parameters.Add(tool => tool.EntityId, FilmId));
        cut.WaitForElement("[data-testid=editor-version-add-high]");

        cut.Find("[data-testid=editor-version-add-high]").Click();

        cut.WaitForAssertion(() => Assert.Equal(["add:high"], _filmCalls));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=editor-version-add-high]")));
    }

    [Fact]
    public void TheVersionsTab_ForAFilmInAReadOnlyFolder_SaysWhyAndOffersNoButtons()
    {
        _film.ReadOnlyReason = "folder is read-only";
        _film.Versions = [];
        var cut = Render<EditorVersionsTool>(parameters => parameters.Add(tool => tool.EntityId, FilmId));
        cut.WaitForElement("[data-testid=editor-versions-readonly]");

        Assert.Contains("Not available · folder is read-only", cut.Find("[data-testid=editor-versions-readonly]").TextContent, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll(".ev__actions"));
        Assert.Empty(cut.FindAll("[data-testid=editor-version-add]"));
    }

    [Fact]
    public void TheVersionsTab_AddHigh_IsHiddenWhenHighWouldAddNothing()
    {
        _film.HighAddsNothing = true;
        _film.HighAddsNothingReason = "This film is already 1080p or lower and plays on every device Library knows about.";
        _film.Versions = [new FilmVersionDto { Id = Guid.NewGuid(), Label = MobileVersionWire.LabelMobile, State = MobileVersionWire.StateReady }];

        var cut = Render<EditorVersionsTool>(parameters => parameters.Add(tool => tool.EntityId, FilmId));
        cut.WaitForElement("[data-testid=editor-version-row]");

        Assert.Empty(cut.FindAll("[data-testid=editor-version-add]"));
        Assert.Empty(cut.FindAll("[data-testid=editor-version-add-high]"));
    }

    [Fact]
    public void TheVersionsTab_AddHigh_ShowsTheSizeAndTheTimeItWouldTake()
    {
        _film.HighSizeEstimateBytes = 5L * 1024 * 1024 * 1024;
        _film.HighTimeEstimateMinutes = 30;
        _film.Versions = [new FilmVersionDto { Id = Guid.NewGuid(), Label = MobileVersionWire.LabelMobile, State = MobileVersionWire.StateReady }];

        var cut = Render<EditorVersionsTool>(parameters => parameters.Add(tool => tool.EntityId, FilmId));
        cut.WaitForElement("[data-testid=editor-version-add-high-estimate]");

        Assert.Equal("About 5.0 GB · about 30 minutes", cut.Find("[data-testid=editor-version-add-high-estimate]").TextContent.Trim());
    }

    [Fact]
    public void TheVersionsTab_Cancel_IsOfferedWhileAVersionIsWaitingOrBeingMade_AndStopsItAtOnce()
    {
        _film.Versions =
        [
            new FilmVersionDto { Id = Guid.NewGuid(), Label = MobileVersionWire.LabelMobile, State = MobileVersionWire.StateReady, SizeBytes = 900_000_000L },
            new FilmVersionDto { Id = Guid.NewGuid(), Label = MobileVersionWire.LabelHigh, State = MobileVersionWire.StatePreparing, ProgressPct = 20 },
        ];
        var cut = Render<EditorVersionsTool>(parameters => parameters.Add(tool => tool.EntityId, FilmId));
        cut.WaitForElement("[data-testid=editor-version-cancel]");

        Assert.Single(cut.FindAll("[data-testid=editor-version-cancel]"));
        cut.Find("[data-testid=editor-version-cancel]").Click();

        cut.WaitForAssertion(() => Assert.Equal(["cancel:high"], _filmCalls));
    }

    [Fact]
    public async Task TheCleanUpWarning_NamesEachFilm_AndKeepAndKeepAllAskTheEngine()
    {
        _status = new MobileVersionStatusDto
        {
            State = "running",
            CleanupWarning = new MobileVersionCleanupWarningDto
            {
                Count = 1,
                BytesToFree = 4_000_000_000L,
                StartsAt = DateTimeOffset.UtcNow.AddDays(3),
                PlannedRemovals = [new MobileVersionPlannedRemovalDto { WorkId = FilmId, Title = "Heat", Label = MobileVersionWire.LabelHigh, SizeBytes = 4_000_000_000L, RemoveAfter = DateTimeOffset.UtcNow.AddDays(3) }],
            },
        };
        await LoadedStateAsync();
        var cut = Render<MobileVersionsWarning>();
        cut.Find("[data-testid=mv-warning-review]").Click();

        Assert.Contains("Heat", cut.Find("[data-testid=mv-planned-row]").TextContent, StringComparison.Ordinal);
        cut.Find("[data-testid=mv-planned-keep]").Click();
        cut.WaitForAssertion(() => Assert.Equal(["keep-for-now:high"], _filmCalls));

        cut.Find("[data-testid=mv-warning-keep-all]").Click();
        cut.WaitForAssertion(() => Assert.Equal(["keep-for-now:high", "keep-all"], _filmCalls));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=mv-warning]")));
    }

    [Fact]
    public async Task RunNow_IsOfferedWhileFilmsWaitForTheActiveHours_AndStartsThemAtOnce()
    {
        _status = new MobileVersionStatusDto { State = "waiting", WaitingCount = 4, DoneCount = 1 };
        await LoadedStateAsync();
        var cut = Render<MobileVersionsStatusGroup>();

        cut.Find("[data-testid=mv-run-now]").Click();

        cut.WaitForAssertion(() => Assert.Equal(["run-now"], _filmCalls));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=mv-run-now]")));
    }

    [Fact]
    public async Task RunNow_IsNotOfferedWhenNothingWaits()
    {
        _status = new MobileVersionStatusDto { State = "up_to_date", WaitingCount = 0, DoneCount = 5 };
        await LoadedStateAsync();

        var cut = Render<MobileVersionsStatusGroup>();

        Assert.Empty(cut.FindAll("[data-testid=mv-run-now]"));
    }

    // ---- The Tools row and the setup row ----

    [Fact]
    public async Task TheToolsRow_IsHidden_UntilAManagedFilmLibraryExists()
    {
        _status = new MobileVersionStatusDto { State = "running", Libraries = [new MobileVersionLibraryDto { LibraryId = "films", Name = "Films", Enabled = false, Reason = "folder is read-only" }] };
        await LoadedStateAsync();

        var cut = Render<MobileVersionsToolsRow>(parameters => parameters.Add(row => row.FfmpegReady, true));

        Assert.Empty(cut.FindAll("[data-feature-id=mobile-versions]"));
    }

    [Fact]
    public async Task TheToolsRow_ShowsHowManyFilmsAreDone_WithABarAndTheCount_AndManageGoesToPlayback()
    {
        await LoadedStateAsync();

        var cut = Render<MobileVersionsToolsRow>(parameters => parameters.Add(row => row.FfmpegReady, true));

        var row = cut.Find("[data-feature-id=mobile-versions]");
        Assert.Contains("On · 112 of 480 films done", row.TextContent, StringComparison.Ordinal);
        Assert.NotEmpty(cut.FindAll("[data-feature-id=mobile-versions] [role=progressbar]"));
        Assert.Equal("/settings/playback/mobile-versions", cut.Find("[data-feature-id=mobile-versions] a").GetAttribute("href"));
    }

    [Fact]
    public async Task TheToolsRow_WhileFfmpegIsNotReady_SaysWaitingForFfmpeg()
    {
        await LoadedStateAsync();

        var cut = Render<MobileVersionsToolsRow>(parameters => parameters.Add(row => row.FfmpegReady, false));

        Assert.Contains("Waiting for FFmpeg", cut.Find("[data-feature-id=mobile-versions]").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheToolsRow_WhenSwitchedOff_SaysOff()
    {
        _status.State = "off";
        await LoadedStateAsync();

        var cut = Render<MobileVersionsToolsRow>(parameters => parameters.Add(row => row.FfmpegReady, true));

        Assert.Contains("Off", cut.Find("[data-feature-id=mobile-versions] .tool-feature__status").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheSetupRow_HasTheSwitchOnByDefault_AndChangeHoursOpensTheSameGrid_WhichSavesTheSettingsValue()
    {
        await LoadedStateAsync();
        var cut = Render<MobileVersionsToolsRow>(parameters => parameters.Add(row => row.InSetup, true).Add(row => row.FfmpegReady, true));

        Assert.True(cut.Find("[data-feature-id=mobile-versions] input[role=switch]").HasAttribute("checked"));
        Assert.Contains("Nightly", cut.Find("[data-feature-id=mobile-versions]").TextContent, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("[data-testid=mv-grid]"));

        cut.Find("[data-feature-id=mobile-versions] button").Click();
        cut.Find("[data-testid=mv-shortcut-every-hour]").Click();

        cut.WaitForAssertion(() => Assert.Single(_saved));
        Assert.Equal(7 * 24, MobileVersionHoursGrid.FromDto(_saved[0].ActiveHours).TotalHoursOn);
        Assert.Equal(7 * 24, MobileVersionHoursGrid.FromDto(_settings.ActiveHours).TotalHoursOn);
    }
}
