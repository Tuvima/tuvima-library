using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Settings;
using MediaEngine.Web.Tests.Support;

namespace MediaEngine.Web.Tests;

/// <summary>The Tuvima ID card's state (spec tuvima-id-sign-in, ID-WP3): the link as the Engine reports it and the linking while the owner approves the code.</summary>
public sealed class TuvimaIdLinkStateTests
{
    private const string Address = "https://id.example.test/link?code=KQ7M-4TXD";

    private readonly Engine _engine = new();

    [Fact]
    public async Task Load_WhenTheEngineDoesNotAnswer_ReportsTheStatusAsUnreadable()
    {
        var state = _engine.NewState();
        _engine.Status = null;

        await state.LoadAsync();

        Assert.False(state.Loading);
        Assert.True(state.StatusUnreadable);
        Assert.Null(state.Status);
    }

    [Fact]
    public async Task Start_WhenTheEngineSendsACode_ShowsItAndKeepsAskingUntilTheOwnerApproves()
    {
        var state = _engine.NewState();
        _engine.Polls.Enqueue(Poll(TuvimaIdPollOutcomes.Pending));
        _engine.Polls.Enqueue(Poll(TuvimaIdPollOutcomes.Pending));
        _engine.Polls.Enqueue(Poll(TuvimaIdPollOutcomes.Linked));
        _engine.StatusAfterLinked = new TuvimaIdStatusResponse { State = TuvimaIdLinkStates.Linked, ServerName = "Home", HasKey = true };

        await state.StartLinkAsync();

        Assert.True(state.WaitingForApproval);
        Assert.Equal("KQ7M-4TXD", state.UserCode);
        Assert.Equal(Address, state.VerificationAddress);

        await state.PollingTask.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(state.WaitingForApproval);
        Assert.Null(state.UserCode);
        Assert.Equal(TuvimaIdLinkStates.Linked, state.Status!.State);
        Assert.Equal(3, _engine.PollCount);
    }

    [Theory]
    [InlineData(TuvimaIdPollOutcomes.Denied, TuvimaIdLinkProblem.Denied)]
    [InlineData(TuvimaIdPollOutcomes.Expired, TuvimaIdLinkProblem.Expired)]
    [InlineData(TuvimaIdPollOutcomes.NotStarted, TuvimaIdLinkProblem.Expired)]
    [InlineData(TuvimaIdPollOutcomes.Unauthorized, TuvimaIdLinkProblem.Unauthorized)]
    [InlineData(TuvimaIdPollOutcomes.Rejected, TuvimaIdLinkProblem.Rejected)]
    [InlineData(TuvimaIdPollOutcomes.AppUnavailable, TuvimaIdLinkProblem.AppUnavailable)]
    [InlineData(TuvimaIdPollOutcomes.ServerLimit, TuvimaIdLinkProblem.ServerLimit)]
    public async Task Check_WhenLinkingEndsWithoutALink_StopsAndSaysWhy(string outcome, TuvimaIdLinkProblem expected)
    {
        var state = _engine.NewState();
        _engine.Polls.Enqueue(Poll(outcome));

        await state.StartLinkAsync();
        await state.PollingTask.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(expected, state.Problem);
        Assert.False(state.WaitingForApproval);
        Assert.Null(state.UserCode);
        Assert.Equal(1, _engine.PollCount);
    }

    [Fact]
    public async Task Check_WhenAPlanIsNeeded_KeepsTheSubscribeAddressOnlyIfItIsHttps()
    {
        var state = _engine.NewState();
        _engine.Polls.Enqueue(new TuvimaIdLinkPollResponse { Outcome = TuvimaIdPollOutcomes.PlanRequired, SubscribeUrl = "https://id.example.test/subscribe" });
        await state.StartLinkAsync();
        await state.PollingTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(TuvimaIdLinkProblem.PlanRequired, state.Problem);
        Assert.Equal("https://id.example.test/subscribe", state.SubscribeAddress);

        var other = _engine.NewState();
        _engine.Polls.Enqueue(new TuvimaIdLinkPollResponse { Outcome = TuvimaIdPollOutcomes.PlanRequired, SubscribeUrl = "javascript:alert(1)" });
        await other.StartLinkAsync();
        await other.PollingTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(TuvimaIdLinkProblem.PlanRequired, other.Problem);
        Assert.Null(other.SubscribeAddress);
    }

    [Fact]
    public async Task Check_WhenTuvimaIdCannotBeReached_KeepsTryingWhileTheCodeLasts()
    {
        var state = _engine.NewState();
        _engine.Polls.Enqueue(Poll(TuvimaIdPollOutcomes.Unreachable));
        _engine.Polls.Enqueue(null);
        _engine.Polls.Enqueue(Poll(TuvimaIdPollOutcomes.Linked));
        _engine.StatusAfterLinked = new TuvimaIdStatusResponse { State = TuvimaIdLinkStates.Linked, HasKey = true };
        var sawUnreachable = false;
        var sawEngineFailed = false;
        state.Changed += () =>
        {
            sawUnreachable |= state.CheckUnreachable;
            sawEngineFailed |= state.CheckEngineFailed;
        };

        await state.StartLinkAsync();
        await state.PollingTask.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(sawUnreachable);
        Assert.True(sawEngineFailed);
        Assert.False(state.CheckUnreachable);
        Assert.False(state.CheckEngineFailed);
        Assert.Equal(TuvimaIdLinkStates.Linked, state.Status!.State);
        Assert.Equal(TuvimaIdLinkProblem.None, state.Problem);
    }

    [Fact]
    public async Task Check_WhenTheCodeRanOutWhileTuvimaIdWasUnreachable_SaysTheCodeRanOut()
    {
        var state = _engine.NewState();
        _engine.StartAnswer = Started(expiresAt: DateTimeOffset.UtcNow.AddMinutes(-1));
        _engine.Polls.Enqueue(null);

        await state.StartLinkAsync();
        await state.PollingTask.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(TuvimaIdLinkProblem.Expired, state.Problem);
    }

    [Fact]
    public async Task Start_WhenTuvimaIdCannotBeReached_SaysSoAndNothingIsWaiting()
    {
        var state = _engine.NewState();
        _engine.StartAnswer = new TuvimaIdStartLinkResponse { Outcome = TuvimaIdStartOutcomes.Unreachable };

        await state.StartLinkAsync();

        Assert.Equal(TuvimaIdLinkProblem.Unreachable, state.Problem);
        Assert.False(state.WaitingForApproval);
        Assert.Equal(0, _engine.PollCount);
    }

    [Fact]
    public async Task Start_WhenTheEngineDoesNotAnswer_SaysTheEngineFailed_NotThatTuvimaIdIsUnreachable()
    {
        var state = _engine.NewState();
        _engine.StartAnswer = null;

        await state.StartLinkAsync();

        Assert.Equal(TuvimaIdLinkProblem.EngineFailed, state.Problem);
    }

    [Theory]
    [InlineData("http://id.example.test/link")]
    [InlineData("javascript:alert(1)")]
    [InlineData("")]
    public async Task Start_WhenTheOpenAddressIsNotHttps_DoesNotShowACodeToTheOwner(string address)
    {
        var state = _engine.NewState();
        _engine.StartAnswer = new TuvimaIdStartLinkResponse
        {
            Outcome = TuvimaIdStartOutcomes.Started,
            UserCode = "KQ7M-4TXD",
            VerificationUriComplete = address,
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10),
        };

        await state.StartLinkAsync();

        Assert.False(state.WaitingForApproval);
        Assert.Null(state.VerificationAddress);
        Assert.Equal(TuvimaIdLinkProblem.Unreachable, state.Problem);
    }

    [Theory]
    [InlineData(TuvimaIdStartOutcomes.ComingSoon)]
    [InlineData(TuvimaIdStartOutcomes.AlreadyLinked)]
    public async Task Start_WhenTheCardWasOutOfDate_ReadsTheLinkAgain(string outcome)
    {
        var state = _engine.NewState();
        _engine.StartAnswer = new TuvimaIdStartLinkResponse { Outcome = outcome };
        _engine.Status = new TuvimaIdStatusResponse { State = TuvimaIdLinkStates.Linked, HasKey = true };

        await state.StartLinkAsync();

        Assert.Equal(TuvimaIdLinkStates.Linked, state.Status!.State);
        Assert.Equal(TuvimaIdLinkProblem.None, state.Problem);
        Assert.False(state.WaitingForApproval);
    }

    [Fact]
    public async Task Cancel_StopsAskingAndTellsTheEngineToForgetTheCode()
    {
        var state = _engine.NewState();
        _engine.Polls.Enqueue(Poll(TuvimaIdPollOutcomes.Pending));
        state.PollIntervalOverride = TimeSpan.FromMilliseconds(40);
        await state.StartLinkAsync();

        await state.CancelLinkAsync();
        await state.PollingTask.WaitAsync(TimeSpan.FromSeconds(10));
        var pollsAtCancel = _engine.PollCount;
        await Task.Delay(150);

        Assert.False(state.WaitingForApproval);
        Assert.Equal(1, _engine.UnlinkCount);
        Assert.Equal(pollsAtCancel, _engine.PollCount);
    }

    [Fact]
    public async Task Dispose_StopsTheCheck()
    {
        var state = _engine.NewState();
        state.PollIntervalOverride = TimeSpan.FromMilliseconds(40);
        await state.StartLinkAsync();

        state.Dispose();
        await state.PollingTask.WaitAsync(TimeSpan.FromSeconds(10));
        var pollsAtDispose = _engine.PollCount;
        await Task.Delay(150);

        Assert.Equal(pollsAtDispose, _engine.PollCount);
    }

    [Fact]
    public async Task Unlink_WhenTheEngineLetsGo_ReadsTheLinkAgain()
    {
        var state = _engine.NewState();
        _engine.Status = new TuvimaIdStatusResponse { State = TuvimaIdLinkStates.Linked, ServerName = "Home", HasKey = true };
        await state.LoadAsync();
        _engine.UnlinkAnswer = new TuvimaIdUnlinkResponse { Outcome = TuvimaIdUnlinkOutcomes.Unlinked };
        _engine.Status = new TuvimaIdStatusResponse { State = TuvimaIdLinkStates.NotLinked };

        var removed = await state.UnlinkAsync();

        Assert.True(removed);
        Assert.False(state.UnlinkFailed);
        Assert.Equal(TuvimaIdLinkStates.NotLinked, state.Status!.State);
    }

    [Fact]
    public async Task Unlink_WhenTuvimaIdCannotBeReached_KeepsTheLinkAndSaysNothingChanged()
    {
        var state = _engine.NewState();
        _engine.Status = new TuvimaIdStatusResponse { State = TuvimaIdLinkStates.Linked, ServerName = "Home", HasKey = true };
        await state.LoadAsync();
        _engine.UnlinkAnswer = new TuvimaIdUnlinkResponse { Outcome = TuvimaIdUnlinkOutcomes.Unreachable, Message = "Nothing was changed." };

        var removed = await state.UnlinkAsync();

        Assert.False(removed);
        Assert.True(state.UnlinkFailed);
        Assert.Equal("Nothing was changed.", state.UnlinkMessage);
        Assert.Equal(TuvimaIdLinkStates.Linked, state.Status!.State);
    }

    [Fact]
    public async Task Load_WhileSettingsAreLocked_AsksTheEngineNothing_AndOwesTheReadUntilUnlocked()
    {
        _engine.Unlocked = false;
        var state = _engine.NewState();

        await state.LoadAsync();
        await state.StartLinkAsync();

        Assert.False(state.IsUnlocked);
        Assert.True(state.LoadPending);
        Assert.True(state.Loading);
        Assert.Equal(0, _engine.StatusReads);
        Assert.False(state.WaitingForApproval);

        _engine.SetAuthority(unlocked: true);
        await state.LoadAsync();

        Assert.False(state.LoadPending);
        Assert.False(state.Loading);
        Assert.Equal(1, _engine.StatusReads);
    }

    [Fact]
    public async Task Check_WhenSettingsAreLockedMidLink_PausesAndKeepsTheCode_ThenFinishesTheLinkAfterUnlock()
    {
        var state = _engine.NewState();
        state.PollIntervalOverride = TimeSpan.FromMilliseconds(5);
        _engine.StatusAfterLinked = new TuvimaIdStatusResponse { State = TuvimaIdLinkStates.Linked, ServerName = "Home", HasKey = true };
        await state.StartLinkAsync();

        _engine.SetAuthority(unlocked: false);
        await Task.Delay(60);
        var pollsWhileLocked = _engine.PollCount;
        await Task.Delay(60);

        Assert.True(state.Paused);
        Assert.True(state.WaitingForApproval);
        Assert.Equal("KQ7M-4TXD", state.UserCode);
        Assert.Equal(TuvimaIdLinkProblem.None, state.Problem);
        Assert.False(state.CheckEngineFailed);
        Assert.Equal(pollsWhileLocked, _engine.PollCount);

        _engine.Polls.Enqueue(Poll(TuvimaIdPollOutcomes.Linked));
        _engine.SetAuthority(unlocked: true);
        await state.PollingTask.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(state.WaitingForApproval);
        Assert.Equal(TuvimaIdLinkStates.Linked, state.Status!.State);
    }

    [Fact]
    public async Task Check_WhenTheEngineRefusesBecauseSettingsJustLocked_IsNotShownAsAFailure()
    {
        var state = _engine.NewState();
        state.PollIntervalOverride = TimeSpan.FromMilliseconds(5);
        _engine.OnCheck = () =>
        {
            _engine.SetAuthority(unlocked: false);
            return null;
        };

        await state.StartLinkAsync();
        await Task.Delay(60);

        Assert.True(state.WaitingForApproval);
        Assert.False(state.CheckEngineFailed);
        Assert.Equal(TuvimaIdLinkProblem.None, state.Problem);
        state.Dispose();
    }

    [Fact]
    public async Task WhenAnotherPersonSignsIn_StopsChecking_AndForgetsTheCodeAndTheLink()
    {
        var state = _engine.NewState();
        state.PollIntervalOverride = TimeSpan.FromMilliseconds(5);
        _engine.Status = new TuvimaIdStatusResponse { State = TuvimaIdLinkStates.Linked, ServerName = "Home", HasKey = true };
        await state.LoadAsync();
        await state.StartLinkAsync();
        var raised = 0;
        state.Changed += () => Interlocked.Increment(ref raised);

        _engine.SetAuthority(unlocked: true, newPerson: true);
        await state.PollingTask.WaitAsync(TimeSpan.FromSeconds(10));
        var pollsAtChange = _engine.PollCount;
        await Task.Delay(60);

        Assert.False(state.WaitingForApproval);
        Assert.Null(state.UserCode);
        Assert.Null(state.VerificationAddress);
        Assert.Null(state.Status);
        Assert.True(state.Loading);
        Assert.True(state.LoadPending);
        Assert.Equal(TuvimaIdLinkProblem.None, state.Problem);
        Assert.True(raised > 0);
        Assert.Equal(pollsAtChange, _engine.PollCount);
    }

    [Fact]
    public async Task WhenSettingsAreOnlyLockedOrUnlocked_TheCodeIsNotForgotten()
    {
        var state = _engine.NewState();
        state.PollIntervalOverride = TimeSpan.FromMinutes(5);
        await state.StartLinkAsync();

        _engine.SetAuthority(unlocked: false);
        _engine.SetAuthority(unlocked: true);

        Assert.True(state.WaitingForApproval);
        Assert.Equal("KQ7M-4TXD", state.UserCode);
        state.Dispose();
    }

    [Fact]
    public async Task Dispose_StopsListeningForAuthorityChanges()
    {
        var state = _engine.NewState();
        _engine.Status = new TuvimaIdStatusResponse { State = TuvimaIdLinkStates.Linked, HasKey = true };
        await state.LoadAsync();

        state.Dispose();
        _engine.SetAuthority(unlocked: true, newPerson: true);

        Assert.NotNull(state.Status);
    }

    [Fact]
    public async Task Load_WhenTheReloadAfterUnlinkFails_SaysTheLinkCannotBeRead_InsteadOfKeepingWhatItKnew()
    {
        var state = _engine.NewState();
        _engine.Status = new TuvimaIdStatusResponse { State = TuvimaIdLinkStates.Linked, ServerName = "Home", HasKey = true };
        await state.LoadAsync();
        _engine.UnlinkAnswer = new TuvimaIdUnlinkResponse { Outcome = TuvimaIdUnlinkOutcomes.Unlinked };
        _engine.Status = null;

        await state.UnlinkAsync();

        Assert.True(state.StatusUnreadable);
    }

    [Fact]
    public async Task Unlink_WhenTheEngineDoesNotAnswer_SaysTheEngineFailed()
    {
        var state = _engine.NewState();
        _engine.UnlinkAnswer = null;

        await state.UnlinkAsync();

        Assert.True(state.UnlinkFailed);
        Assert.True(state.UnlinkEngineFailed);
    }

    private static TuvimaIdLinkPollResponse Poll(string outcome) => new() { Outcome = outcome };

    private static TuvimaIdStartLinkResponse Started(DateTimeOffset? expiresAt = null) => new()
    {
        Outcome = TuvimaIdStartOutcomes.Started,
        UserCode = "KQ7M-4TXD",
        VerificationUri = "https://id.example.test/link",
        VerificationUriComplete = Address,
        ExpiresAt = expiresAt ?? DateTimeOffset.UtcNow.AddMinutes(10),
        IntervalSeconds = 5,
    };

    /// <summary>Stands in for the Engine's four Tuvima ID actions and counts how often each was asked.</summary>
    private sealed class Engine
    {
        public TuvimaIdStatusResponse? Status { get; set; } = new() { State = TuvimaIdLinkStates.NotLinked };
        public TuvimaIdStatusResponse? StatusAfterLinked { get; set; }
        public TuvimaIdStartLinkResponse? StartAnswer { get; set; } = Started();
        public TuvimaIdUnlinkResponse? UnlinkAnswer { get; set; } = new() { Outcome = TuvimaIdUnlinkOutcomes.NotLinked };

        /// <summary>The answers to the check, in order; a null entry is the Engine not answering. When none are left the owner has not approved yet.</summary>
        public Queue<TuvimaIdLinkPollResponse?> Polls { get; } = new();

        public int PollCount;
        public int UnlinkCount;
        public int StatusReads;
        private bool _linked;
        private Guid _account = Guid.NewGuid();
        private Guid _profile = Guid.NewGuid();
        private Guid _sessionId = Guid.NewGuid();

        public bool Unlocked { get; set; } = true;

        /// <summary>Runs when the check is asked; its answer replaces the queue's.</summary>
        public Func<TuvimaIdLinkPollResponse?>? OnCheck { get; set; }

        public DashboardSessionAccessor Session { get; } = new();

        public void SetAuthority(bool unlocked, bool newPerson = false)
        {
            Unlocked = unlocked;
            if (newPerson)
            {
                _account = Guid.NewGuid();
                _profile = Guid.NewGuid();
                _sessionId = Guid.NewGuid();
            }

            Session.Set("session", _account, _profile, _sessionId,
                new DashboardAuthorityResponse(_account, _profile, true, true, 1, 1, true, unlocked, null, 1, [], ["settings.administration"], []));
        }

        public TuvimaIdLinkState NewState()
        {
            SetAuthority(Unlocked);
            var api = EngineApiClientStub.Create(stub =>
            {
                stub.SetHandler(nameof(IEngineApiClient.GetTuvimaIdStatusAsync), _ =>
                {
                    Interlocked.Increment(ref StatusReads);
                    return Task.FromResult(_linked ? StatusAfterLinked : Status);
                });
                stub.SetHandler(nameof(IEngineApiClient.StartTuvimaIdLinkAsync), _ => Task.FromResult(StartAnswer));
                stub.SetHandler(nameof(IEngineApiClient.CheckTuvimaIdLinkAsync), _ =>
                {
                    Interlocked.Increment(ref PollCount);
                    if (OnCheck is { } onCheck)
                    {
                        return Task.FromResult(onCheck());
                    }

                    var answer = Polls.Count > 0 ? Polls.Dequeue() : Poll(TuvimaIdPollOutcomes.Pending);
                    _linked |= answer?.Outcome == TuvimaIdPollOutcomes.Linked;
                    return Task.FromResult(answer);
                });
                stub.SetHandler(nameof(IEngineApiClient.UnlinkTuvimaIdAsync), _ =>
                {
                    Interlocked.Increment(ref UnlinkCount);
                    return Task.FromResult(UnlinkAnswer);
                });
            });
            return new TuvimaIdLinkState(api, Session) { PollIntervalOverride = TimeSpan.FromMilliseconds(1) };
        }
    }
}
