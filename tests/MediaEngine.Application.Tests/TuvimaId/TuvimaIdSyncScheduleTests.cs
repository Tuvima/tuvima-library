using MediaEngine.Application.TuvimaId;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Application.Tests.TuvimaId;

/// <summary>Spec tuvima-id-sign-in ID-WP5, amendment A9 and contract 10: when the Engine looks at Tuvima ID, how often, and that it never does while unlinked.</summary>
public sealed class TuvimaIdSyncScheduleTests
{
    private const string ChangesPath = "/api/servers/me/changes";
    private const string ProofPath = "/api/servers/me/plan-proof";

    private static int Count(TuvimaIdWorld world, string path) => world.Fake.Requests.Count(request => request.Path == path);

    [Fact]
    public async Task WhileUnlinked_TheSyncSendsNothing_NoMatterHowOftenItIsAsked()
    {
        var spy = new SpyHandler();
        using var world = new TuvimaIdWorld(spy);

        world.Sync.RequestChangesCheck();
        var first = await world.Sync.RunDueWorkAsync();
        world.Clock.Advance(TimeSpan.FromDays(3));
        var second = await world.Sync.RunDueWorkAsync();

        Assert.False(first.Linked);
        Assert.False(second.Linked);
        Assert.False(first.ChangesPolled || first.PlanProofFetched || second.ChangesPolled || second.PlanProofFetched);
        Assert.Equal(0, spy.Count);
    }

    [Fact]
    public async Task WhenTheFeatureIsNotConfigured_TheSyncSendsNothing()
    {
        var spy = new SpyHandler();
        using var world = new TuvimaIdWorld(spy, enabled: false);

        var run = await world.Sync.RunDueWorkAsync();

        Assert.False(run.Linked);
        Assert.Equal(0, spy.Count);
        Assert.Equal(TuvimaIdPlanState.NotLinked, (await world.Plan.GetAsync()).State);
    }

    [Fact]
    public async Task AfterLinkingWasStartedButNeverApproved_TheSyncStillSendsNothing()
    {
        using var world = new TuvimaIdWorld();
        await world.Links.StartLinkAsync(TuvimaIdWorld.ServerName);
        var before = world.Fake.Requests.Count;

        var run = await world.Sync.RunDueWorkAsync();

        Assert.False(run.Linked);
        Assert.Equal(before, world.Fake.Requests.Count);
    }

    [Fact]
    public async Task AfterUnlinking_TheSyncSendsNothing_AndAFreshLinkStartsItsOwnRhythm()
    {
        using var world = new TuvimaIdWorld();
        await world.LinkWithSignedProofsAsync();
        await world.Links.UnlinkAsync();
        var before = world.Fake.Requests.Count;

        world.Clock.Advance(TimeSpan.FromDays(2));
        var run = await world.Sync.RunDueWorkAsync();

        Assert.False(run.Linked);
        Assert.Equal(before, world.Fake.Requests.Count);
        Assert.Equal(Domain.Contracts.TuvimaIdSyncRecord.Empty, await world.SyncRepository.GetAsync());

        // Linked again, the first pass reads the feed and the plan proof straight away, as after any start.
        await world.LinkWithSignedProofsAsync();
        Assert.True(Count(world, ChangesPath) >= 1);
        Assert.Equal(TuvimaIdPlanState.Active, (await world.Plan.GetAsync()).State);
    }

    [Fact]
    public async Task WhenLinked_TheFirstPass_ReadsTheFeed_AndFetchesThePlanProof()
    {
        using var world = new TuvimaIdWorld();
        world.Fake.SignedPlanProofs = true;
        await world.LinkAsync();

        var run = await world.Sync.RunDueWorkAsync();

        Assert.True(run.Linked && run.ChangesPolled && run.PlanProofFetched);
        Assert.Equal(1, Count(world, ChangesPath));
        Assert.Equal(1, Count(world, ProofPath));
    }

    [Fact]
    public async Task TheFeed_IsReadEveryFifteenMinutes_NotSooner()
    {
        using var world = new TuvimaIdWorld();
        await world.LinkWithSignedProofsAsync();

        world.Clock.Advance(TimeSpan.FromMinutes(14));
        var early = await world.Sync.RunDueWorkAsync();
        world.Clock.Advance(TimeSpan.FromMinutes(1));
        var due = await world.Sync.RunDueWorkAsync();
        world.Clock.Advance(TimeSpan.FromMinutes(14));
        var early2 = await world.Sync.RunDueWorkAsync();

        Assert.False(early.ChangesPolled);
        Assert.True(due.ChangesPolled);
        Assert.False(early2.ChangesPolled);
        Assert.Equal(2, Count(world, ChangesPath));
    }

    [Fact]
    public async Task ThePlanProof_IsFetchedDaily_NotSooner()
    {
        using var world = new TuvimaIdWorld();
        await world.LinkWithSignedProofsAsync();

        world.Clock.Advance(TimeSpan.FromHours(23));
        var early = await world.Sync.RunDueWorkAsync();
        world.Clock.Advance(TimeSpan.FromHours(2));
        var due = await world.Sync.RunDueWorkAsync();

        Assert.False(early.PlanProofFetched);
        Assert.True(due.PlanProofFetched);
        Assert.Equal(2, Count(world, ProofPath));
    }

    [Fact]
    public async Task AfterATuvimaIdSignIn_TheFeedIsReadSoon_ButNeverMoreThanOnceAMinute()
    {
        using var world = new TuvimaIdWorld();
        await world.LinkWithSignedProofsAsync();
        var baseline = Count(world, ChangesPath);

        world.Clock.Advance(TimeSpan.FromSeconds(30));
        world.Sync.RequestChangesCheck();
        var tooSoon = await world.Sync.RunDueWorkAsync();
        world.Clock.Advance(TimeSpan.FromSeconds(31));
        var allowed = await world.Sync.RunDueWorkAsync();
        world.Sync.RequestChangesCheck();
        var again = await world.Sync.RunDueWorkAsync();
        world.Clock.Advance(TimeSpan.FromSeconds(10));
        world.Sync.RequestChangesCheck();
        var tooSoonAgain = await world.Sync.RunDueWorkAsync();

        Assert.False(tooSoon.ChangesPolled);
        Assert.True(allowed.ChangesPolled);
        Assert.False(again.ChangesPolled);
        Assert.False(tooSoonAgain.ChangesPolled);
        Assert.Equal(baseline + 1, Count(world, ChangesPath));
    }

    [Fact]
    public async Task ManyPassesInAMinute_NeverReadTheFeedOrTheProofMoreThanOnce()
    {
        using var world = new TuvimaIdWorld();
        await world.LinkWithSignedProofsAsync();
        await world.SyncRepository.RequestPlanRefreshAsync();
        var feedBefore = Count(world, ChangesPath);
        var proofBefore = Count(world, ProofPath);

        world.Clock.Advance(TimeSpan.FromSeconds(61));
        for (var i = 0; i < 10; i++)
        {
            world.Sync.RequestChangesCheck();
            await world.Sync.RunDueWorkAsync();
            world.Clock.Advance(TimeSpan.FromSeconds(3));
        }

        Assert.Equal(feedBefore + 1, Count(world, ChangesPath));
        Assert.Equal(proofBefore + 1, Count(world, ProofPath));
    }

    [Fact]
    public async Task WhenTuvimaIdCannotBeReached_ItIsTriedAgainAfterOneThenTwoThenFiveMinutes_AndNeverMoreThanOnceAMinute()
    {
        using var world = new TuvimaIdWorld();
        await world.LinkWithSignedProofsAsync();
        var attempts = 0;
        world.Network.Intercept = _ =>
        {
            attempts++;
            throw new HttpRequestException("down");
        };

        // Attempt 1 is when the feed first comes due; each later attempt waits 1, 2, then 5 minutes (the longest): at minutes 1, 3, 8, 13 after it.
        world.Clock.Advance(TimeSpan.FromMinutes(16));
        await world.Sync.RunDueWorkAsync();
        var afterFirst = attempts;
        var gaps = new List<int>();
        for (var wait = 1; wait <= 50; wait++)
        {
            world.Clock.Advance(TimeSpan.FromMinutes(1));
            var before = attempts;
            await world.Sync.RunDueWorkAsync();
            if (attempts > before)
            {
                gaps.Add(wait);
            }
        }

        Assert.Equal(1, afterFirst);
        Assert.Equal([1, 3, 8, 13], gaps.Take(4).ToArray());
        Assert.True(world.Sync.Health.Unreachable);
        Assert.True(world.Sync.Health.FailedAttempts >= 3);
    }

    [Fact]
    public async Task OnceTuvimaIdIsBack_TheNextAllowedAttemptSucceeds_AndTheWaitsStartOver()
    {
        using var world = new TuvimaIdWorld();
        await world.LinkWithSignedProofsAsync();
        world.Network.Intercept = _ => throw new HttpRequestException("down");
        world.Clock.Advance(TimeSpan.FromMinutes(16));
        await world.Sync.RunDueWorkAsync();
        Assert.True(world.Sync.Health.Unreachable);

        world.Network.Intercept = null;
        world.Clock.Advance(TimeSpan.FromMinutes(5));
        var run = await world.Sync.RunDueWorkAsync();

        Assert.True(run.ChangesPolled);
        Assert.False(world.Sync.Health.Unreachable);
        Assert.Equal(0, world.Sync.Health.FailedAttempts);
    }

    [Fact]
    public async Task AClockMovedBackwards_DoesNotStopTheFeedOrTheDailyProofFromComingDue()
    {
        using var world = new TuvimaIdWorld();
        await world.LinkWithSignedProofsAsync();
        var feedBefore = Count(world, ChangesPath);
        var proofBefore = Count(world, ProofPath);

        // A day and a half back from the last look: neither the 15-minute feed nor the daily proof would ever come due by "now minus then" alone.
        world.Clock.Advance(TimeSpan.FromHours(-36));
        await world.Sync.RunDueWorkAsync();

        Assert.Equal(feedBefore + 1, Count(world, ChangesPath));
        Assert.Equal(proofBefore + 1, Count(world, ProofPath));
    }

    [Fact]
    public async Task AFailureWaitSetBeforeTheClockWasMovedBack_IsNotHeldForHours()
    {
        using var world = new TuvimaIdWorld();
        await world.LinkWithSignedProofsAsync();
        world.Network.Intercept = _ => throw new HttpRequestException("down");
        world.Clock.Advance(TimeSpan.FromMinutes(16));
        await world.Sync.RunDueWorkAsync();
        Assert.True(world.Sync.Health.Unreachable);

        world.Network.Intercept = null;
        world.Clock.Advance(TimeSpan.FromHours(-5));
        var run = await world.Sync.RunDueWorkAsync();

        Assert.True(run.ChangesPolled);
        Assert.False(world.Sync.Health.Unreachable);
    }

    [Fact]
    public async Task ABrokenAnswerFromTuvimaId_IsATroubleToWaitOut_NotACrash()
    {
        using var world = new TuvimaIdWorld();
        await world.LinkWithSignedProofsAsync();
        world.Network.Intercept = request => request.RequestUri!.AbsolutePath == ChangesPath
            ? new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("<html>not json</html>") }
            : null;

        world.Clock.Advance(TimeSpan.FromMinutes(16));
        var run = await world.Sync.RunDueWorkAsync();

        Assert.True(run.ChangesPolled);
        Assert.Equal("cur-1-0", (await world.SyncRepository.GetAsync()).ChangesCursor);
        Assert.Equal(1, world.Sync.Health.FailedAttempts);
    }

    [Fact]
    public async Task TheBackgroundLoop_DoesNothingWhileUnlinked_AndStopsCleanly()
    {
        var spy = new SpyHandler();
        using var world = new TuvimaIdWorld(spy);
        var loop = new TuvimaIdSyncHostedService(world.Sync, new TuvimaIdSyncOptions(TimeSpan.Zero, TimeSpan.FromMilliseconds(20)), NullLogger<TuvimaIdSyncHostedService>.Instance);

        await loop.StartAsync(CancellationToken.None);
        await Task.Delay(300);
        await loop.StopAsync(CancellationToken.None);

        Assert.Equal(0, spy.Count);
    }

    [Fact]
    public async Task TheBackgroundLoop_WhenLinked_DoesTheFirstPass_AndAnswersATuvimaIdSignInWithoutWaitingTheWholeTick()
    {
        using var world = new TuvimaIdWorld();
        await world.LinkWithSignedProofsAsync();
        var sync = world.RestartedSync();
        var loop = new TuvimaIdSyncHostedService(sync, new TuvimaIdSyncOptions(TimeSpan.Zero, TimeSpan.FromMinutes(30)), NullLogger<TuvimaIdSyncHostedService>.Instance);
        var before = Count(world, ChangesPath);

        // A new run of the Engine reads the feed again at start-up (this loop's own pass), and a sign-in wakes it before its 30-minute tick ends.
        world.Clock.Advance(TimeSpan.FromMinutes(2));
        await loop.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => Count(world, ChangesPath) > before);
        var afterStart = Count(world, ChangesPath);
        world.Clock.Advance(TimeSpan.FromMinutes(2));
        sync.RequestChangesCheck();
        await WaitUntilAsync(() => Count(world, ChangesPath) > afterStart);
        await loop.StopAsync(CancellationToken.None);

        Assert.Equal(before + 2, Count(world, ChangesPath));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
        {
            await Task.Delay(50);
        }
    }
}
