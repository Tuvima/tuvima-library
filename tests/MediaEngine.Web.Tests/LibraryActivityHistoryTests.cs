using Bunit;
using MediaEngine.Contracts.Library;
using MediaEngine.Web.Components.Settings.LibraryActivity;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

/// <summary>
/// The History list on the Activity page (spec library-activity, issue 690): it loads on its own first render even with no library chosen,
/// and it shows loading, empty, error (with Try again) and list states rather than a silent empty list.
/// </summary>
public sealed class LibraryActivityHistoryTests : AsyncBunitContext
{
    private Func<CancellationToken, Task<ActivityRunsDto?>> _runs = _ => Task.FromResult<ActivityRunsDto?>(new ActivityRunsDto([], false, null));
    private int _runCalls;
    private DateTimeOffset? _lastFrom;
    private DateTimeOffset? _lastTo;
    private DateTimeOffset? _lastCompleted;
    private bool _lastCompletedReported;

    public LibraryActivityHistoryTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
            stub.SetHandler(nameof(IEngineApiClient.GetActivityRunsAsync), args =>
            {
                Interlocked.Increment(ref _runCalls);
                _lastFrom = (DateTimeOffset?)args![2];
                _lastTo = (DateTimeOffset?)args[3];
                return _runs((CancellationToken)args![9]!);
            })));
    }

    [Fact]
    public void TheFirstRender_WithNoLibraryChosen_LoadsTheRunsAndDrawsOneEntryEach()
    {
        _runs = _ => Task.FromResult<ActivityRunsDto?>(new ActivityRunsDto([Run("Movies", 14), Run("Books", 3)], false, DateTimeOffset.UtcNow));

        var cut = RenderHistory();

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("[data-testid='lact-entry']").Count));
        Assert.Equal(1, _runCalls);
        Assert.True(_lastCompletedReported);
        Assert.NotNull(_lastCompleted);
    }

    [Fact]
    public void FullPage_ProgressUpdatesKeepTheCurrentHistoryUntilARefresh()
    {
        var runs = Enumerable.Range(1, 50).Select(index => Run("Books", index) with
        {
            StartedAt = DateTimeOffset.Now,
            Covers = Enumerable.Range(1, 5).Select(i => new ActivityCoverDto(null, "Books", $"Title {i}")).ToList(),
        }).ToList();
        _runs = _ => Task.FromResult<ActivityRunsDto?>(new ActivityRunsDto(runs, true, null));

        var cut = RenderHistory();
        Assert.Equal(50, cut.FindAll("[data-testid='lact-entry']").Count);
        cut.Render(parameters => parameters.Add(history => history.WorkingIds, new HashSet<Guid> { Guid.NewGuid() }));
        Assert.Equal(1, _runCalls);
        cut.Render(parameters => parameters.Add(history => history.RefreshToken, 1));
        Assert.Equal(2, _runCalls);
        Assert.Equal(50, cut.FindAll("[data-testid='lact-entry']").Count);
    }

    [Fact]
    public void WhileTheRunsAreLoading_TheListShowsAProgressBarAndNoEmptyState()
    {
        var gate = new TaskCompletionSource<ActivityRunsDto?>();
        _runs = _ => gate.Task;

        var cut = RenderHistory();

        Assert.Empty(cut.FindAll("[data-testid='lact-timeline']"));
        Assert.DoesNotContain("Nothing has been added yet", cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("could not be loaded", cut.Markup, StringComparison.Ordinal);

        gate.SetResult(new ActivityRunsDto([Run("Movies", 1)], false, null));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='lact-entry']")));
    }

    [Fact]
    public void WhenTheEngineHasNoRunsInTheLast30Days_TheListSaysNothingWasAddedInThisTime()
    {
        var cut = RenderHistory();

        // The date range starts on Last 30 days (the mockup), so an empty answer means "none in this time", not "never".
        cut.WaitForAssertion(() => Assert.Contains("Nothing has been added in this time", cut.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain("Nothing has been added yet", cut.Markup, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("[data-testid='lact-entry']"));
    }

    [Fact]
    public void TheTypeFilterStartsWithAllTypes_AndTheDateRangeOffersTodaySevenThirtyYearAndCustomOnly()
    {
        var cut = RenderHistory();

        var selects = cut.FindComponents<MediaEngine.Web.Components.Shared.AppSelect>();
        Assert.Equal(["All types", "Added", "Updated", "Fixed", "Removed"], selects[0].Instance.Options!.Select(option => option.Label).ToArray());
        Assert.Equal(["Today", "Last 7 days", "Last 30 days", "This year", "Custom"], selects[1].Instance.Options!.Select(option => option.Label).ToArray());
    }

    [Fact]
    public void ChoosingACustomRange_ShowsFromAndToDates_AndAsksForThoseDays()
    {
        var cut = RenderHistory();
        Assert.Empty(cut.FindAll("[data-testid='lact-custom-dates']"));

        var range = cut.FindComponents<MediaEngine.Web.Components.Shared.AppSelect>()[1];
        cut.InvokeAsync(() => range.Instance.ValueChanged.InvokeAsync("custom"));

        var group = cut.WaitForElement("[data-testid='lact-custom-dates']");
        Assert.Equal("Dates", group.GetAttribute("aria-label"));
        var dates = group.QuerySelectorAll("input[type='date']");
        Assert.Equal(2, dates.Length);

        dates[0].Input("2026-11-01");
        cut.Find("[data-testid='lact-custom-dates']").QuerySelectorAll("input[type='date']")[1].Input("2026-11-05");

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 11, 1))), _lastFrom);
            Assert.Equal(new DateTimeOffset(2026, 11, 6, 0, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 11, 6))), _lastTo);
        });
    }

    [Fact]
    public void WithNoLibraries_TheEmptyStateOffersAddLibrary_ThatRaisesTheCallback()
    {
        var clicked = 0;
        var cut = Render<LibraryActivityHistory>(parameters => parameters
            .Add(history => history.NoLibraries, true)
            .Add(history => history.OnAddLibrary, Microsoft.AspNetCore.Components.EventCallback.Factory.Create(this, () => clicked++)));

        cut.WaitForAssertion(() => Assert.Contains("Nothing has been added yet", cut.Markup, StringComparison.Ordinal));
        cut.Find("button:contains('Add library')").Click();

        Assert.Equal(1, clicked);
    }

    [Fact]
    public void WithNoLibrariesButNoWayToAddOne_ThePhone_TheEmptyStateHasNoAddLibraryButton()
    {
        var cut = Render<LibraryActivityHistory>(parameters => parameters.Add(history => history.NoLibraries, true));

        cut.WaitForAssertion(() => Assert.Contains("Nothing has been added yet", cut.Markup, StringComparison.Ordinal));
        Assert.Empty(cut.FindAll("button:contains('Add library')"));
    }

    [Fact]
    public void TheFirstLoad_AsksForTheLast30DaysOnly()
    {
        DateTimeOffset? from = null;
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
            stub.SetHandler(nameof(IEngineApiClient.GetActivityRunsAsync), args =>
            {
                from = (DateTimeOffset?)args![2];
                return Task.FromResult<ActivityRunsDto?>(new ActivityRunsDto([], false, null));
            })));

        RenderHistory();

        Assert.NotNull(from);
        Assert.InRange((DateTimeOffset.Now - from!.Value).TotalDays, 29.9, 30.1);
    }

    [Fact]
    public void WhenTheRunsCannotBeLoaded_TheListShowsAnErrorWithTryAgainAndTryAgainLoadsThem()
    {
        var healthy = false;
        _runs = _ => Task.FromResult<ActivityRunsDto?>(healthy ? new ActivityRunsDto([Run("TV", 85)], false, null) : null);

        var cut = RenderHistory();

        cut.WaitForAssertion(() => Assert.Contains("Activity could not be loaded", cut.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain("Nothing has been added yet", cut.Markup, StringComparison.Ordinal);

        healthy = true;
        cut.Find("button:contains('Try again')").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='lact-entry']")));
        Assert.DoesNotContain("Activity could not be loaded", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void ALoadThatANewerLoadReplaced_IsNotReportedAsAFailure()
    {
        var first = true;
        _runs = ct =>
        {
            if (first)
            {
                first = false;
                // The Dashboard client answers null when a call is cancelled.
                var pending = new TaskCompletionSource<ActivityRunsDto?>();
                ct.Register(() => pending.TrySetResult(null));
                return pending.Task;
            }

            return Task.FromResult<ActivityRunsDto?>(new ActivityRunsDto([Run("Movies", 2)], false, null));
        };

        var cut = RenderHistory();
        cut.Render(parameters => parameters.Add(history => history.RefreshToken, 1));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='lact-entry']")));
        Assert.DoesNotContain("Activity could not be loaded", cut.Markup, StringComparison.Ordinal);
        Assert.Equal(2, _runCalls);
    }

    private IRenderedComponent<LibraryActivityHistory> RenderHistory()
        => Render<LibraryActivityHistory>(parameters => parameters
            .Add(history => history.LastCompletedChanged, Microsoft.AspNetCore.Components.EventCallback.Factory.Create<DateTimeOffset?>(this, value =>
            {
                _lastCompleted = value;
                _lastCompletedReported = true;
            })));

    private static ActivityRunDto Run(string mediaType, int count) => new(
        Guid.NewGuid(),
        "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa",
        "Library",
        ActivityRunKindNames.Added,
        ActivityRunStatusNames.Completed,
        DateTimeOffset.UtcNow.AddMinutes(-30),
        DateTimeOffset.UtcNow.AddMinutes(-20),
        count,
        [new ActivityRunCountDto(mediaType, count)],
        []);
}
