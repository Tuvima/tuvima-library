using MediaEngine.Application.TuvimaId;
using MediaEngine.Domain.Contracts;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.Tests.TuvimaId;

/// <summary>Spec tuvima-id-sign-in ID-WP5, amendments A5 and A9, and contract 5: what each change in the changes feed does.</summary>
public sealed class TuvimaIdChangesFeedTests : IDisposable
{
    private const string ChangesPath = "/api/servers/me/changes";
    private readonly TuvimaIdWorld _world = new();

    public void Dispose() => _world.Dispose();

    private static int Count(FakeTuvimaId fake, string path) => fake.Requests.Count(request => request.Path == path);

    /// <summary>Links, runs the first pass (which reads the feed and the plan proof), and lets the next feed look come due.</summary>
    private async Task LinkedAsync()
    {
        await _world.LinkWithSignedProofsAsync();
    }

    private async Task NextLookAsync(TimeSpan? after = null)
    {
        _world.Clock.Advance(after ?? TimeSpan.FromMinutes(16));
        await _world.Sync.RunDueWorkAsync();
    }

    [Theory]
    [InlineData("person_removed")]
    [InlineData("account_closed")]
    public async Task APersonWhoRemovedTheServer_HasTheirTuvimaIdSessionsEnded_AndTheirLoginRemoved_ButTheAccountAndItsDataStay(string type)
    {
        await LinkedAsync();
        var person = TuvimaIdPeopleSeed.Seed(_world, withLocalPassword: true);
        var other = TuvimaIdPeopleSeed.Seed(_world);
        _world.Fake.QueueChange(type, sub: person.Subject);

        await NextLookAsync();

        Assert.False(TuvimaIdPeopleSeed.SessionIsActive(_world, person.TuvimaSessionId));
        Assert.True(TuvimaIdPeopleSeed.SessionIsActive(_world, person.PasswordSessionId));
        Assert.Equal(0, TuvimaIdPeopleSeed.ExternalLoginCount(_world, person.AccountId));
        Assert.True(TuvimaIdPeopleSeed.AccountExists(_world, person.AccountId));
        Assert.True(TuvimaIdPeopleSeed.SessionIsActive(_world, other.TuvimaSessionId));
        Assert.Equal(1, TuvimaIdPeopleSeed.ExternalLoginCount(_world, other.AccountId));
    }

    [Theory]
    [InlineData("person_removed")]
    [InlineData("account_closed")]
    public async Task WhenThePersonWhoLinkedTheHouseholdRemovesTheServer_TheWholeHouseholdsTuvimaIdSessionsEnd_AndTheHouseholdIsUnlinked_ButLocalProfilesDataAndPasswordsStay(string type)
    {
        await LinkedAsync();
        var person = TuvimaIdPeopleSeed.Seed(_world, withLocalPassword: true);
        // The household shares the person's Tuvima ID: someone chose another profile in the same session.
        var otherProfile = TuvimaIdPeopleSeed.SwitchSessionToAnotherProfile(_world, person.TuvimaSessionId);
        _world.Fake.QueueChange(type, sub: person.Subject);

        await NextLookAsync();

        Assert.False(TuvimaIdPeopleSeed.SessionIsActive(_world, person.TuvimaSessionId));
        Assert.Empty(await _world.People.GetForAccountAsync(person.AccountId));
        Assert.Equal(0, TuvimaIdPeopleSeed.ExternalLoginCount(_world, person.AccountId));
        Assert.True(TuvimaIdPeopleSeed.AccountExists(_world, person.AccountId));
        Assert.True(TuvimaIdPeopleSeed.ProfileExists(_world, otherProfile));
        Assert.True(TuvimaIdPeopleSeed.HasLocalPassword(_world, person.AccountId));
        Assert.True(TuvimaIdPeopleSeed.SessionIsActive(_world, person.PasswordSessionId));
    }

    [Fact]
    public async Task ARemovedPersonWhoIsNotKnownHere_ChangesNothing_AndTheFeedMovesOn()
    {
        await LinkedAsync();
        var person = TuvimaIdPeopleSeed.Seed(_world);
        _world.Fake.QueueChange("person_removed", sub: "somebody-else");

        await NextLookAsync();

        Assert.True(TuvimaIdPeopleSeed.SessionIsActive(_world, person.TuvimaSessionId));
        Assert.Equal(1, TuvimaIdPeopleSeed.ExternalLoginCount(_world, person.AccountId));
        Assert.Equal("cur-1-1", (await _world.SyncRepository.GetAsync()).ChangesCursor);
    }

    [Fact]
    public async Task WhenTheVerifiedEmailChanges_NothingIsDoubted_BecauseLibrarySendsNoEmail()
    {
        await LinkedAsync();
        var person = TuvimaIdPeopleSeed.Seed(_world, withLocalPassword: true);
        _world.Fake.QueueChange("email_match_changed", sub: person.Subject);

        await NextLookAsync();

        // The change is read and set aside: the household's link, its session and its state stay exactly as they were.
        Assert.Single(await _world.People.GetForAccountAsync(person.AccountId));
        Assert.True(TuvimaIdPeopleSeed.SessionIsActive(_world, person.TuvimaSessionId));
        Assert.Equal(1, TuvimaIdPeopleSeed.ExternalLoginCount(_world, person.AccountId));
        Assert.Equal("cur-1-1", (await _world.SyncRepository.GetAsync()).ChangesCursor);
    }

    [Fact]
    public async Task APlanChange_FetchesANewPlanProofAtOnce()
    {
        await LinkedAsync();
        _world.Fake.PlanStatus = "grace";
        _world.Fake.PlanPaidThrough = _world.Clock.GetUtcNow().AddDays(-1);
        _world.Fake.PlanGraceUntil = _world.Clock.GetUtcNow().AddDays(6);
        var fetchesBefore = Count(_world.Fake, "/api/servers/me/plan-proof");
        _world.Fake.QueueChange("plan_changed");

        await NextLookAsync();

        Assert.Equal(fetchesBefore + 1, Count(_world.Fake, "/api/servers/me/plan-proof"));
        Assert.Equal(TuvimaIdPlanState.Grace, (await _world.Plan.GetAsync()).State);
        Assert.False((await _world.SyncRepository.GetAsync()).PlanRefreshRequested);
    }

    [Fact]
    public async Task APlanChangeSeenWhileAProofWasJustFetched_WaitsForTheOneAMinuteLimit_AndIsNotLost()
    {
        await LinkedAsync();
        _world.Clock.Advance(TimeSpan.FromSeconds(61));
        _world.Sync.RequestChangesCheck();
        _world.Fake.QueueChange("plan_changed");
        var fetchesBefore = Count(_world.Fake, "/api/servers/me/plan-proof");

        await _world.Sync.RunDueWorkAsync();   // reads plan_changed; the proof was fetched about a minute ago, so this one is allowed
        var afterFirst = Count(_world.Fake, "/api/servers/me/plan-proof");
        _world.Fake.QueueChange("plan_changed");
        _world.Clock.Advance(TimeSpan.FromSeconds(61));
        _world.Sync.RequestChangesCheck();
        await _world.Sync.RunDueWorkAsync();

        Assert.Equal(fetchesBefore + 1, afterFirst);
        Assert.Equal(fetchesBefore + 2, Count(_world.Fake, "/api/servers/me/plan-proof"));
    }

    [Fact]
    public async Task ARenamedServer_UpdatesTheStoredName_ButAnUnusableNameIsIgnored()
    {
        await LinkedAsync();
        _world.Fake.QueueChange("server_renamed", name: "Family Library");
        await NextLookAsync();
        Assert.Equal("Family Library", (await _world.Repository.GetAsync())!.ServerName);

        _world.Fake.QueueChange("server_renamed", name: new string('x', 61));
        _world.Fake.QueueChange("server_renamed", name: "bad\u0007name");
        await NextLookAsync();

        Assert.Equal("Family Library", (await _world.Repository.GetAsync())!.ServerName);
    }

    [Fact]
    public async Task InvisibleFormatCharacters_AreStrippedFromAServerNameAndASuspensionReason()
    {
        await LinkedAsync();
        _world.Fake.QueueChange("server_renamed", name: "Fam\u202Eily\u200B Library");
        _world.Fake.QueueChange("server_suspended", reason: "\u202EPay\u200Bment dispute.");
        await NextLookAsync();

        Assert.Equal("Family Library", (await _world.Repository.GetAsync())!.ServerName);
        Assert.Equal("Payment dispute.", (await _world.Plan.GetAsync()).SuspendedReason);
    }

    [Fact]
    public async Task ASuspendedServer_ShowsTheReasonAndStopsIdSignIn_AndARestoredServerComesBack()
    {
        await LinkedAsync();
        _world.Fake.QueueChange("server_suspended", reason: "Payment dispute.");
        await NextLookAsync();

        var suspended = await _world.Plan.GetAsync();
        Assert.Equal(TuvimaIdPlanState.Suspended, suspended.State);
        Assert.Equal("Payment dispute.", suspended.SuspendedReason);
        Assert.False(suspended.IdSignInAvailable);
        Assert.True(suspended.IdSignInPaused);

        _world.Fake.QueueChange("server_restored");
        await NextLookAsync();

        var restored = await _world.Plan.GetAsync();
        Assert.Equal(TuvimaIdPlanState.Active, restored.State);
        Assert.True(restored.IdSignInAvailable);
    }

    [Fact]
    public async Task AnUnknownKindOfChange_IsIgnored_AndTheFeedStillMovesOn()
    {
        await LinkedAsync();
        _world.Fake.QueueChange("something_new", sub: "x");
        _world.Fake.QueueChange(new System.Text.Json.Nodes.JsonObject { ["no_type"] = true });

        await NextLookAsync();

        Assert.Equal("cur-1-2", (await _world.SyncRepository.GetAsync()).ChangesCursor);
    }

    [Fact]
    public async Task WhenMoreChangesAreWaiting_TheFeedIsReadAgainStraightAway_UntilItIsAllRead()
    {
        await LinkedAsync();
        _world.Fake.ChangesPageSize = 2;
        var people = Enumerable.Range(0, 5).Select(_ => TuvimaIdPeopleSeed.Seed(_world)).ToList();
        foreach (var person in people)
        {
            _world.Fake.QueueChange("person_removed", sub: person.Subject);
        }

        var callsBefore = Count(_world.Fake, ChangesPath);
        await NextLookAsync();

        Assert.Equal(callsBefore + 3, Count(_world.Fake, ChangesPath));
        Assert.All(people, person => Assert.Equal(0, TuvimaIdPeopleSeed.ExternalLoginCount(_world, person.AccountId)));
        Assert.Equal("cur-1-5", (await _world.SyncRepository.GetAsync()).ChangesCursor);
    }

    [Fact]
    public async Task TheCursor_IsKept_SoANewServerRunReadsOnlyWhatIsNew()
    {
        await LinkedAsync();
        var first = TuvimaIdPeopleSeed.Seed(_world);
        _world.Fake.QueueChange("person_removed", sub: first.Subject);
        await NextLookAsync();

        var restarted = new TuvimaIdSyncService(
            _world.Configuration, _world.Store, _world.RestartedClient(), _world.SyncRepository, _world.Repository, _world.People, _world.KeySource,
            _world.Clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<TuvimaIdSyncService>.Instance);
        var second = TuvimaIdPeopleSeed.Seed(_world);
        _world.Fake.QueueChange("person_removed", sub: second.Subject);

        var run = await restarted.RunDueWorkAsync();

        Assert.True(run.ChangesPolled);
        var last = _world.Fake.Requests.Last(request => request.Path == ChangesPath);
        Assert.Equal("?after=cur-1-1", last.Query);
        Assert.Equal(0, TuvimaIdPeopleSeed.ExternalLoginCount(_world, first.AccountId));
        Assert.Equal(0, TuvimaIdPeopleSeed.ExternalLoginCount(_world, second.AccountId));
    }

    [Fact]
    public async Task AnExpiredCursor_IsFollowedByACallWithoutOne_WhichGivesTheFullSnapshotAndAFreshCursor()
    {
        await LinkedAsync();
        var person = TuvimaIdPeopleSeed.Seed(_world, withLocalPassword: true);
        _world.Fake.QueueChange("person_removed", sub: person.Subject);
        _world.Fake.ExpireChangesCursors();
        var before = _world.Fake.Requests.Count;

        await NextLookAsync();

        var calls = _world.Fake.Requests.Skip(before).Where(request => request.Path.StartsWith("/api/servers/me", StringComparison.Ordinal)).ToList();
        Assert.Equal(["?after=cur-1-0", string.Empty], calls.Where(call => call.Path == ChangesPath).Select(call => call.Query).ToArray());
        Assert.False(TuvimaIdPeopleSeed.SessionIsActive(_world, person.TuvimaSessionId));
        Assert.Equal(0, TuvimaIdPeopleSeed.ExternalLoginCount(_world, person.AccountId));
        Assert.Equal("cur-2-1", (await _world.SyncRepository.GetAsync()).ChangesCursor);
        Assert.Contains(calls, call => call.Path == "/api/servers/me");
    }

    [Fact]
    public async Task WhenTuvimaIdHasLetGoOfTheServer_TheLinkReadsAsUnlinkedFromTuvimaId_TheKeyStays_AndNothingMoreIsSent()
    {
        await LinkedAsync();
        _world.Fake.UnlinkOnTuvimaSide(await _world.ClientIdAsync());

        await NextLookAsync();
        var afterDrop = _world.Fake.Requests.Count;
        await NextLookAsync(TimeSpan.FromHours(25));
        await NextLookAsync(TimeSpan.FromHours(25));

        var record = await _world.Repository.GetAsync();
        Assert.NotNull(record!.DroppedByTuvimaIdAt);
        Assert.False(record.IsLinked);
        Assert.Equal(TuvimaIdKeyState.Present, await _world.Keys.GetStateAsync());
        Assert.Equal(TuvimaIdPlanState.NotLinked, (await _world.Plan.GetAsync()).State);
        Assert.Equal(afterDrop, _world.Fake.Requests.Count);
        Assert.Equal("Unlinked from Tuvima ID.", (await _world.Links.GetStatusAsync()).Message);
    }

    [Fact]
    public async Task TheLogs_NeverCarryAPersonsIdentifierOrATextTuvimaSent()
    {
        await LinkedAsync();
        var logger = new CapturingLogger<TuvimaIdSyncService>();
        var sync = new TuvimaIdSyncService(
            _world.Configuration, _world.Store, _world.ServerClient, _world.SyncRepository, _world.Repository, _world.People, _world.KeySource, _world.Clock, logger);
        var person = TuvimaIdPeopleSeed.Seed(_world, subject: "secret-subject-value");
        _world.Fake.QueueChange("person_removed", sub: "secret-subject-value");
        _world.Fake.QueueChange("email_match_changed", sub: "secret-subject-value");
        _world.Fake.QueueChange("server_suspended", reason: "secret reason words");
        _world.Fake.QueueChange("server_renamed", name: "Secret Name");
        _world.Clock.Advance(TimeSpan.FromMinutes(16));

        await sync.RunDueWorkAsync();

        Assert.NotEmpty(logger.Messages);
        Assert.DoesNotContain(logger.Messages, message => message.Contains("secret", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(0, TuvimaIdPeopleSeed.ExternalLoginCount(_world, person.AccountId));
    }
}

/// <summary>A hand-written logger that keeps every formatted line, so a test can look for what must never be logged.</summary>
internal sealed class CapturingLogger<T> : ILogger<T>
{
    public List<string> Messages { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Messages.Add(formatter(state, exception));
}
