using MediaEngine.Application.TuvimaId;
using MediaEngine.Contracts.TuvimaId;

namespace MediaEngine.Application.Tests.TuvimaId;

/// <summary>Spec tuvima-id-sign-in D2/D10 and contract 10: grace, pause, renewal, and a clock that cannot be trusted.</summary>
public sealed class TuvimaIdPlanLapseTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
    private readonly TuvimaIdWorld _world = new();

    public void Dispose() => _world.Dispose();

    private static TuvimaIdPlanProof Proof(TuvimaIdPlanStatus status, DateTimeOffset? paidThrough, DateTimeOffset? graceUntil, DateTimeOffset expires) =>
        new(status, ["sign_in", "connect"], new Dictionary<string, long>(), paidThrough, graceUntil, Start, expires);

    [Fact]
    public void AnActivePlan_BeforeItsPaidThroughDate_IsActive_AndAfterIt_IsInGrace_AndAfterGraceUntil_IsPaused()
    {
        var paidThrough = Start.AddDays(10);
        var graceUntil = paidThrough.AddDays(7);
        var proof = Proof(TuvimaIdPlanStatus.Active, paidThrough, graceUntil, Start.AddDays(8));
        var longProof = proof with { ExpiresAt = graceUntil };

        Assert.Equal(TuvimaIdPlanState.Active, TuvimaIdPlanService.Evaluate(longProof, paidThrough).State);
        Assert.Equal(TuvimaIdPlanState.Grace, TuvimaIdPlanService.Evaluate(longProof, paidThrough.AddSeconds(1)).State);
        Assert.Equal(TuvimaIdPlanState.Grace, TuvimaIdPlanService.Evaluate(longProof, graceUntil.AddSeconds(-1)).State);
        Assert.Equal(TuvimaIdPlanState.Paused, TuvimaIdPlanService.Evaluate(longProof, graceUntil.AddSeconds(1)).State);
    }

    [Fact]
    public void GraceStaysSevenDaysFromThePaidThroughDate_InTheFacts()
    {
        var paidThrough = Start.AddDays(1);
        var facts = TuvimaIdPlanService.Evaluate(Proof(TuvimaIdPlanStatus.Active, paidThrough, paidThrough.AddDays(7), Start.AddDays(8)), Start);

        Assert.Equal(paidThrough, facts.PaidThrough);
        Assert.Equal(paidThrough.AddDays(7), facts.GraceUntil);
    }

    [Fact]
    public void AProofThatSaysPaused_IsPaused_WhateverTheClockSays()
    {
        var facts = TuvimaIdPlanService.Evaluate(Proof(TuvimaIdPlanStatus.Paused, Start.AddDays(-20), Start.AddDays(30), Start.AddDays(8)), Start);

        Assert.Equal(TuvimaIdPlanState.Paused, facts.State);
        Assert.Empty(facts.Features);
        Assert.False(facts.IsFeatureAvailable(TuvimaIdPlanFeatures.SignIn));
        Assert.True(facts.IdSignInPaused);
    }

    [Fact]
    public void AProofThatSaysGrace_IsInGrace_EvenWhenThisComputersClockIsStillBeforeThePaidThroughDate()
    {
        var facts = TuvimaIdPlanService.Evaluate(Proof(TuvimaIdPlanStatus.Grace, Start.AddDays(5), Start.AddDays(12), Start.AddDays(8)), Start);

        Assert.Equal(TuvimaIdPlanState.Grace, facts.State);
        Assert.True(facts.IdSignInAvailable);
    }

    [Fact]
    public void AClockPastGraceUntil_PausesSignIn_EvenIfTheProofItselfSaidActive()
    {
        var facts = TuvimaIdPlanService.Evaluate(Proof(TuvimaIdPlanStatus.Active, null, Start.AddDays(2), Start.AddDays(2)), Start.AddDays(3));

        Assert.Equal(TuvimaIdPlanState.Paused, facts.State);
        Assert.False(facts.IdSignInAvailable);
    }

    [Fact]
    public async Task AsTheClockCrossesPaidThroughAndThenGraceUntil_TheStoredPlanMovesFromActiveToGraceToPaused()
    {
        var paidThrough = Start.AddDays(2);
        var graceUntil = Start.AddDays(5);
        await _world.LinkWithSignedProofsAsync(fake =>
        {
            fake.PlanPaidThrough = paidThrough;
            fake.PlanGraceUntil = graceUntil;
        });

        var active = await _world.Plan.GetAsync();
        _world.Clock.Advance(paidThrough - _world.Clock.GetUtcNow() + TimeSpan.FromHours(1));
        var grace = await _world.Plan.GetAsync();
        _world.Clock.Advance(graceUntil - _world.Clock.GetUtcNow() - TimeSpan.FromSeconds(1));
        var lastGraceSecond = await _world.Plan.GetAsync();
        _world.Clock.Advance(TimeSpan.FromSeconds(2));
        var paused = await _world.Plan.GetAsync();

        Assert.Equal(TuvimaIdPlanState.Active, active.State);
        Assert.Equal(TuvimaIdPlanState.Grace, grace.State);
        Assert.True(grace.IdSignInAvailable);
        Assert.Equal(TuvimaIdPlanState.Grace, lastGraceSecond.State);
        Assert.Equal(TuvimaIdPlanState.Paused, paused.State);
        Assert.False(paused.IdSignInAvailable);
        Assert.Empty(paused.Features);
    }

    [Fact]
    public async Task SettingTheClockBack_AfterTheClockPausedThePlan_DoesNotBringSignInBack()
    {
        await _world.LinkWithSignedProofsAsync(fake =>
        {
            fake.PlanPaidThrough = Start.AddDays(-2);
            fake.PlanGraceUntil = Start.AddDays(5);
        });
        _world.Clock.Advance(TimeSpan.FromDays(6));
        Assert.Equal(TuvimaIdPlanState.Paused, (await _world.Plan.GetAsync()).State);

        _world.Clock.Advance(TimeSpan.FromDays(-6));
        var back = await _world.Plan.GetAsync();

        Assert.Equal(TuvimaIdPlanState.Paused, back.State);
        Assert.False(back.IdSignInAvailable);
        Assert.Equal(TuvimaIdPlanStates.Paused, (await _world.Plan.GetStatusPlanAsync()).State);
    }

    [Fact]
    public async Task SettingTheClockBack_AfterTheProofEnded_DoesNotReviveIt_EvenAfterARestart()
    {
        await _world.LinkWithSignedProofsAsync();
        _world.Clock.Advance(TimeSpan.FromDays(9));
        var ended = await _world.Plan.GetAsync();
        Assert.Equal(TuvimaIdPlanUnknownReason.Expired, ended.UnknownReason);

        _world.Clock.Advance(TimeSpan.FromDays(-8));
        var restarted = new TuvimaIdPlanService(_world.Configuration, _world.Repository, _world.SyncRepository, _world.People, _world.Clock);

        Assert.Equal(TuvimaIdPlanUnknownReason.Expired, (await _world.Plan.GetAsync()).UnknownReason);
        var afterRestart = await restarted.GetAsync();
        Assert.Equal(TuvimaIdPlanState.Unknown, afterRestart.State);
        Assert.False(afterRestart.IdSignInAvailable);
    }

    [Fact]
    public async Task WhenTheClockRunsForwardNormally_TheStoredTimeFollowsIt_AndNothingIsHeldBack()
    {
        await _world.LinkWithSignedProofsAsync();

        _world.Clock.Advance(TimeSpan.FromDays(2));
        var later = await _world.Plan.GetAsync();

        Assert.Equal(TuvimaIdPlanState.Active, later.State);
        Assert.Equal(_world.Clock.GetUtcNow(), (await _world.SyncRepository.GetAsync()).LatestTimeSeenAt);
    }

    [Fact]
    public async Task ReadingThePlanFromManyRequestsAtOnce_AlwaysGivesTheSameAnswer()
    {
        await _world.LinkWithSignedProofsAsync();

        var answers = await Task.WhenAll(Enumerable.Range(0, 40).Select(_ => Task.Run(() => _world.Plan.GetAsync())));

        Assert.All(answers, facts => Assert.Equal(TuvimaIdPlanState.Active, facts.State));
    }

    [Fact]
    public async Task APausedProofFromTuvimaId_PausesSignIn_EvenThoughThisComputersClockIsFarBeforeGraceUntil()
    {
        await _world.LinkWithSignedProofsAsync(fake =>
        {
            fake.PlanStatus = "paused";
            fake.PlanPaidThrough = Start.AddDays(-30);
            fake.PlanGraceUntil = Start.AddDays(400);
        });

        var facts = await _world.Plan.GetAsync();

        Assert.Equal(TuvimaIdPlanState.Paused, facts.State);
        Assert.True(facts.IdSignInPaused);
        Assert.False(facts.IdSignInAvailable);
        var wire = await _world.Plan.GetStatusPlanAsync();
        Assert.Equal(TuvimaIdPlanStates.Paused, wire.State);
        Assert.True(wire.IdSignInPaused);
    }

    [Fact]
    public async Task APausedProofThatIsAlreadyOutOfDate_IsStillBelievedWhenFetched()
    {
        // After grace, Tuvima ID may issue a paused proof whose own life has already ended; it grants nothing, so it is accepted and read as paused.
        await _world.LinkWithSignedProofsAsync(fake =>
        {
            fake.PlanStatus = "paused";
            fake.PlanPaidThrough = Start.AddDays(-30);
            fake.PlanGraceUntil = Start.AddDays(-23);
        });

        var facts = await _world.Plan.GetAsync();

        Assert.Equal(TuvimaIdPlanState.Paused, facts.State);
        Assert.Null((await _world.SyncRepository.GetAsync()).PlanProofRejectedAt);
    }

    [Fact]
    public async Task WhenThePersonHasOnlyATuvimaIdSignIn_ThePlanEnding_IsToldOnce_AndOffersALocalPassword()
    {
        var graceUntil = Start.AddDays(5);
        await _world.LinkWithSignedProofsAsync(fake =>
        {
            fake.PlanStatus = "grace";
            fake.PlanPaidThrough = Start.AddDays(-2);
            fake.PlanGraceUntil = graceUntil;
        });
        var onlyId = TuvimaIdPeopleSeed.Seed(_world);
        var hasPassword = TuvimaIdPeopleSeed.Seed(_world, withLocalPassword: true);

        var first = await _world.Plan.GetLapseNoticeAsync(onlyId.AccountId);
        await _world.Plan.MarkLapseNoticeShownAsync(onlyId.AccountId);
        var again = await _world.Plan.GetLapseNoticeAsync(onlyId.AccountId);
        var covered = await _world.Plan.GetLapseNoticeAsync(hasPassword.AccountId);

        Assert.True(first.NeedsLocalPassword);
        Assert.True(first.PlanLapsing);
        Assert.True(first.ShouldTell);
        Assert.True(again.AlreadyTold);
        Assert.False(again.ShouldTell);
        Assert.False(covered.NeedsLocalPassword);
        Assert.False(covered.ShouldTell);
        Assert.Equal(1, (await _world.Plan.GetStatusPlanAsync()).PeopleNeedingLocalPassword);
    }

    [Fact]
    public async Task WhenThePlanReturnsToActive_TheNextLapseIsToldAgain_NotJustTheFirstOne()
    {
        await _world.LinkWithSignedProofsAsync(fake =>
        {
            fake.PlanStatus = "grace";
            fake.PlanPaidThrough = Start.AddDays(-2);
            fake.PlanGraceUntil = Start.AddDays(5);
        });
        var person = TuvimaIdPeopleSeed.Seed(_world);
        Assert.True((await _world.Plan.GetLapseNoticeAsync(person.AccountId)).ShouldTell);
        await _world.Plan.MarkLapseNoticeShownAsync(person.AccountId);
        Assert.False((await _world.Plan.GetLapseNoticeAsync(person.AccountId)).ShouldTell);

        // Renewal.
        _world.Fake.PlanStatus = "active";
        _world.Fake.PlanPaidThrough = _world.Clock.GetUtcNow().AddDays(30);
        _world.Fake.PlanGraceUntil = _world.Clock.GetUtcNow().AddDays(37);
        _world.Fake.QueueChange("plan_changed");
        _world.Clock.Advance(TimeSpan.FromMinutes(16));
        await _world.Sync.RunDueWorkAsync();
        Assert.Equal(TuvimaIdPlanState.Active, (await _world.Plan.GetAsync()).State);

        // A later lapse.
        _world.Fake.PlanStatus = "grace";
        _world.Fake.PlanPaidThrough = _world.Clock.GetUtcNow().AddDays(-1);
        _world.Fake.PlanGraceUntil = _world.Clock.GetUtcNow().AddDays(6);
        _world.Fake.QueueChange("plan_changed");
        _world.Clock.Advance(TimeSpan.FromMinutes(16));
        await _world.Sync.RunDueWorkAsync();
        Assert.Equal(TuvimaIdPlanState.Grace, (await _world.Plan.GetAsync()).State);

        Assert.True((await _world.Plan.GetLapseNoticeAsync(person.AccountId)).ShouldTell);
    }

    [Fact]
    public async Task DuringGrace_EveryTuvimaIdSignIn_OffersALocalPasswordToAPersonWhoHasOnlyTheTuvimaId_UntilTheySetOne()
    {
        await _world.LinkWithSignedProofsAsync(fake =>
        {
            fake.PlanStatus = "grace";
            fake.PlanPaidThrough = Start.AddDays(-2);
            fake.PlanGraceUntil = Start.AddDays(5);
        });
        var onlyId = TuvimaIdPeopleSeed.Seed(_world);
        var hasPassword = TuvimaIdPeopleSeed.Seed(_world, withLocalPassword: true);

        // Asked again at every sign-in: nothing is remembered as "told", even once the told-once notice has been marked.
        Assert.True((await _world.Plan.GetLapseNoticeAsync(onlyId.AccountId)).ShouldOfferAtSignIn);
        await _world.Plan.MarkLapseNoticeShownAsync(onlyId.AccountId);
        var again = await _world.Plan.GetLapseNoticeAsync(onlyId.AccountId);
        Assert.False(again.ShouldTell);
        Assert.True(again.ShouldOfferAtSignIn);

        Assert.False((await _world.Plan.GetLapseNoticeAsync(hasPassword.AccountId)).ShouldOfferAtSignIn);
    }

    [Fact]
    public async Task WhileThePlanIsActive_NoLocalPasswordIsOffered_AtATuvimaIdSignIn()
    {
        await _world.LinkWithSignedProofsAsync();
        var onlyId = TuvimaIdPeopleSeed.Seed(_world);

        Assert.False((await _world.Plan.GetLapseNoticeAsync(onlyId.AccountId)).ShouldOfferAtSignIn);
    }

    [Fact]
    public async Task WhileThePlanIsActive_NobodyIsToldAnything()
    {
        await _world.LinkWithSignedProofsAsync();
        var person = TuvimaIdPeopleSeed.Seed(_world);

        var notice = await _world.Plan.GetLapseNoticeAsync(person.AccountId);

        Assert.True(notice.NeedsLocalPassword);
        Assert.False(notice.PlanLapsing);
        Assert.False(notice.ShouldTell);
    }

    [Fact]
    public async Task AccountsWithNoTuvimaIdSignIn_HaveNothingToBeToldAbout()
    {
        await _world.LinkWithSignedProofsAsync(fake => fake.PlanStatus = "paused");
        var localOnly = TuvimaIdPeopleSeed.Seed(_world, provider: "oidc");

        var notice = await _world.Plan.GetLapseNoticeAsync(localOnly.AccountId);

        Assert.False(notice.NeedsLocalPassword);
        Assert.False(notice.ShouldTell);
    }

    [Fact]
    public async Task WhenThePlanPauses_NothingLocalIsDeleted_AndRenewalBringsTheSameSignInsBack()
    {
        var graceUntil = Start.AddDays(5);
        await _world.LinkWithSignedProofsAsync(fake =>
        {
            fake.PlanPaidThrough = Start.AddDays(-2);
            fake.PlanGraceUntil = graceUntil;
        });
        var person = TuvimaIdPeopleSeed.Seed(_world);
        _world.Clock.Advance(TimeSpan.FromDays(6));
        Assert.Equal(TuvimaIdPlanState.Paused, (await _world.Plan.GetAsync()).State);

        // The pass after the pause: Tuvima ID now answers with a paused proof, and nothing local is touched.
        _world.Fake.PlanStatus = "paused";
        _world.Fake.PlanPaidThrough = Start.AddDays(-2);
        await _world.Sync.RunDueWorkAsync();
        Assert.Equal(TuvimaIdPlanState.Paused, (await _world.Plan.GetAsync()).State);
        Assert.True(TuvimaIdPeopleSeed.AccountExists(_world, person.AccountId));
        Assert.Equal(1, TuvimaIdPeopleSeed.ExternalLoginCount(_world, person.AccountId));
        Assert.True(TuvimaIdPeopleSeed.SessionIsActive(_world, person.TuvimaSessionId));
        var loginBefore = Assert.Single(await _world.People.GetForAccountAsync(person.AccountId)).ExternalLoginId;

        // Renewal: Tuvima ID says plan_changed and the next proof is active again.
        _world.Fake.PlanStatus = "active";
        _world.Fake.PlanPaidThrough = _world.Clock.GetUtcNow().AddDays(30);
        _world.Fake.PlanGraceUntil = _world.Clock.GetUtcNow().AddDays(37);
        _world.Fake.QueueChange("plan_changed");
        _world.Clock.Advance(TimeSpan.FromMinutes(16));
        await _world.Sync.RunDueWorkAsync();

        var facts = await _world.Plan.GetAsync();
        Assert.Equal(TuvimaIdPlanState.Active, facts.State);
        Assert.True(facts.IdSignInAvailable);
        Assert.Equal(loginBefore, Assert.Single(await _world.People.GetForAccountAsync(person.AccountId)).ExternalLoginId);
    }

    [Fact]
    public async Task TheStatusPlan_CarriesTheDatesForTheAmberLine_AndNeverAKeyTokenOrAddress()
    {
        await _world.LinkWithSignedProofsAsync(fake =>
        {
            fake.PlanStatus = "grace";
            fake.PlanPaidThrough = Start.AddDays(-1);
            fake.PlanGraceUntil = Start.AddDays(6);
        });

        var wire = await _world.Plan.GetStatusPlanAsync();
        var json = System.Text.Json.JsonSerializer.Serialize(wire);

        Assert.Equal(TuvimaIdPlanStates.Grace, wire.State);
        Assert.Equal(Start.AddDays(-1), wire.PaidThrough);
        Assert.Equal(Start.AddDays(6), wire.GraceUntil);
        Assert.True(wire.IdSignInAvailable);
        Assert.False(wire.IdSignInPaused);
        Assert.DoesNotContain("localtest.me", json, StringComparison.Ordinal);
        Assert.DoesNotContain("srv_", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WhenNotLinked_ThereIsNoPlan_AndNoFeatureIsOn()
    {
        var facts = await _world.Plan.GetAsync();

        Assert.Equal(TuvimaIdPlanState.NotLinked, facts.State);
        Assert.False(await _world.Plan.IsFeatureAvailableAsync(TuvimaIdPlanFeatures.SignIn));
    }
}
