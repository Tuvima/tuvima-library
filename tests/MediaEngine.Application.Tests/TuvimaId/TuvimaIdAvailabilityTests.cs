using MediaEngine.Application.TuvimaId;
using MediaEngine.Contracts.TuvimaId;

namespace MediaEngine.Application.Tests.TuvimaId;

/// <summary>
/// What the sign-in page and a person's own security page may offer about Tuvima ID (spec tuvima-id-sign-in, ID-WP6; contract 10): on only while the server is
/// linked and its proven plan allows sign-in, and never by calling Tuvima ID.
/// </summary>
public sealed class TuvimaIdAvailabilityTests : IDisposable
{
    private readonly TuvimaIdWorld _world = new();

    public void Dispose() => _world.Dispose();

    private TuvimaIdAvailability Availability() => new(_world.Links, _world.Plan, _world.People, _world.Sync);

    [Fact]
    public async Task WhenTheServerIsNotLinked_SignInIsNotAvailable_AndNothingLeavesTheServer()
    {
        var spy = new SpyHandler();
        using var world = new TuvimaIdWorld(spy);
        var availability = new TuvimaIdAvailability(world.Links, world.Plan, world.People, world.Sync);

        var answer = await availability.GetSignInAsync();

        Assert.False(answer.Available);
        Assert.Null(answer.Notice);
        Assert.Equal(0, spy.Count);
    }

    [Fact]
    public async Task WhenTheFeatureIsNotConfigured_SignInIsNotAvailable()
    {
        using var world = new TuvimaIdWorld(enabled: false);
        var availability = new TuvimaIdAvailability(world.Links, world.Plan, world.People, world.Sync);

        Assert.False((await availability.GetSignInAsync()).Available);
    }

    [Fact]
    public async Task WhenLinkedAndThePlanAllowsSignIn_SignInIsAvailable_WithNothingToSay()
    {
        await _world.LinkWithSignedProofsAsync();

        var answer = await Availability().GetSignInAsync();

        Assert.True(answer.Available);
        Assert.Null(answer.Notice);
    }

    [Fact]
    public async Task WhileThePlanIsInGrace_SignInIsStillAvailable()
    {
        await _world.LinkWithSignedProofsAsync(fake =>
        {
            fake.PlanStatus = "grace";
            fake.PlanPaidThrough = _world.Clock.GetUtcNow().AddDays(-2);
            fake.PlanGraceUntil = _world.Clock.GetUtcNow().AddDays(5);
        });

        Assert.True((await Availability().GetSignInAsync()).Available);
    }

    [Fact]
    public async Task WhenThePlanIsPaused_SignInIsNotAvailable_AndTheButtonIsSimplyNotThere()
    {
        await _world.LinkWithSignedProofsAsync(fake =>
        {
            fake.PlanStatus = "paused";
            fake.PlanPaidThrough = _world.Clock.GetUtcNow().AddDays(-20);
            fake.PlanGraceUntil = _world.Clock.GetUtcNow().AddDays(-13);
        });

        var answer = await Availability().GetSignInAsync();

        Assert.False(answer.Available);
        Assert.Null(answer.Notice);
    }

    [Fact]
    public async Task WhenThePlanCannotBeChecked_SignInIsNotAvailable()
    {
        var linked = await _world.LinkAsync();
        Assert.Equal(TuvimaIdPollOutcomes.Linked, linked.Outcome);

        Assert.False((await Availability().GetSignInAsync()).Available);
    }

    [Fact]
    public async Task WhenTuvimaIdCouldNotBeReachedLastTime_SignInIsAvailableButSaysSo_AndIsBackOnceItAnswers()
    {
        await _world.LinkWithSignedProofsAsync();
        _world.Network.Intercept = _ => throw new HttpRequestException("down");
        _world.Clock.Advance(TimeSpan.FromMinutes(16));
        await _world.Sync.RunDueWorkAsync();

        var down = await Availability().GetSignInAsync();

        Assert.True(down.Available);
        Assert.Equal(TuvimaIdAvailabilityNotices.Unreachable, down.Notice);

        _world.Network.Intercept = null;
        _world.Clock.Advance(TimeSpan.FromMinutes(5));
        await _world.Sync.RunDueWorkAsync();

        var back = await Availability().GetSignInAsync();
        Assert.True(back.Available);
        Assert.Null(back.Notice);
    }

    [Fact]
    public async Task ForAPersonWhoHasNoTuvimaId_TheyAreNotLinked_AndAreToldNothing()
    {
        await _world.LinkWithSignedProofsAsync();
        var stranger = Guid.NewGuid();

        var answer = await Availability().GetForAccountAsync(stranger);

        Assert.True(answer.SignIn.Available);
        Assert.False(answer.Linked);
        Assert.Null(answer.LapseNotice);
    }

    [Fact]
    public async Task ForAPersonWithOnlyTuvimaId_WhileThePlanIsInGrace_TheNoticeCarriesTheDay_AndIsToldOnce()
    {
        var graceUntil = _world.Clock.GetUtcNow().AddDays(5);
        await _world.LinkWithSignedProofsAsync(fake =>
        {
            fake.PlanStatus = "grace";
            fake.PlanPaidThrough = _world.Clock.GetUtcNow().AddDays(-2);
            fake.PlanGraceUntil = graceUntil;
        });
        var person = TuvimaIdPeopleSeed.Seed(_world);

        var first = await Availability().GetForAccountAsync(person.AccountId);
        await Availability().MarkLapseNoticeShownAsync(person.AccountId);
        var again = await Availability().GetForAccountAsync(person.AccountId);

        Assert.True(first.Linked);
        Assert.NotNull(first.LapseNotice);
        Assert.Equal(TuvimaIdLapseStates.Grace, first.LapseNotice!.State);
        Assert.Equal(graceUntil, first.LapseNotice.PausesOn);
        Assert.Null(again.LapseNotice);
    }

    [Fact]
    public async Task ForAPersonWhoAlsoHasALocalPassword_ThereIsNoNotice()
    {
        await _world.LinkWithSignedProofsAsync(fake =>
        {
            fake.PlanStatus = "grace";
            fake.PlanPaidThrough = _world.Clock.GetUtcNow().AddDays(-2);
            fake.PlanGraceUntil = _world.Clock.GetUtcNow().AddDays(5);
        });
        var person = TuvimaIdPeopleSeed.Seed(_world, withLocalPassword: true);

        var answer = await Availability().GetForAccountAsync(person.AccountId);

        Assert.True(answer.Linked);
        Assert.Null(answer.LapseNotice);
    }

    [Fact]
    public async Task WhenThePlanIsPaused_APersonWithOnlyTuvimaIdIsToldItIsPaused()
    {
        await _world.LinkWithSignedProofsAsync(fake =>
        {
            fake.PlanStatus = "paused";
            fake.PlanPaidThrough = _world.Clock.GetUtcNow().AddDays(-20);
            fake.PlanGraceUntil = _world.Clock.GetUtcNow().AddDays(-13);
        });
        var person = TuvimaIdPeopleSeed.Seed(_world);

        var answer = await Availability().GetForAccountAsync(person.AccountId);

        Assert.False(answer.SignIn.Available);
        Assert.Equal(TuvimaIdLapseStates.Paused, answer.LapseNotice?.State);
    }

    [Fact]
    public async Task TheStatusPlan_CountsEveryPersonWhoSignsInWithTuvimaId()
    {
        await _world.LinkWithSignedProofsAsync();
        Assert.Equal(0, (await _world.Plan.GetStatusPlanAsync()).PeopleCount);

        TuvimaIdPeopleSeed.Seed(_world);
        TuvimaIdPeopleSeed.Seed(_world, withLocalPassword: true);

        Assert.Equal(2, (await _world.Plan.GetStatusPlanAsync()).PeopleCount);
    }
}
