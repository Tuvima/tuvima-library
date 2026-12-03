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
        state.Changed += () => sawUnreachable |= state.CheckUnreachable;

        await state.StartLinkAsync();
        await state.PollingTask.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(sawUnreachable);
        Assert.False(state.CheckUnreachable);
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
    public async Task Start_WhenTheEngineDoesNotAnswer_SaysTuvimaIdCannotBeReached()
    {
        var state = _engine.NewState();
        _engine.StartAnswer = null;

        await state.StartLinkAsync();

        Assert.Equal(TuvimaIdLinkProblem.Unreachable, state.Problem);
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
        private bool _linked;

        public TuvimaIdLinkState NewState()
        {
            var api = EngineApiClientStub.Create(stub =>
            {
                stub.SetHandler(nameof(IEngineApiClient.GetTuvimaIdStatusAsync), _ => Task.FromResult(_linked ? StatusAfterLinked : Status));
                stub.SetHandler(nameof(IEngineApiClient.StartTuvimaIdLinkAsync), _ => Task.FromResult(StartAnswer));
                stub.SetHandler(nameof(IEngineApiClient.CheckTuvimaIdLinkAsync), _ =>
                {
                    Interlocked.Increment(ref PollCount);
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
            return new TuvimaIdLinkState(api) { PollIntervalOverride = TimeSpan.FromMilliseconds(1) };
        }
    }
}
