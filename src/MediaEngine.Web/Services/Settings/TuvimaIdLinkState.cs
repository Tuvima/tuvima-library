using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Web.Services.Integration;

namespace MediaEngine.Web.Services.Settings;

/// <summary>Why linking to Tuvima ID did not finish, in the words the card tells it (spec tuvima-id-sign-in, ID-WP3). <see cref="None"/> when nothing went wrong.</summary>
public enum TuvimaIdLinkProblem
{
    None,

    /// <summary>Linking could not start because Tuvima ID could not be reached.</summary>
    Unreachable,

    /// <summary>The server's name could not be used.</summary>
    BadName,

    /// <summary>The owner declined on Tuvima ID.</summary>
    Denied,

    /// <summary>The code ran out, or the Engine no longer knows of it.</summary>
    Expired,

    /// <summary>The approval ran out or was used already (the Engine's own sentence says which).</summary>
    Unauthorized,

    /// <summary>The owner's account has no plan: the explainer and Subscribe button.</summary>
    PlanRequired,

    /// <summary>The owner already has the most servers the plan allows.</summary>
    ServerLimit,

    /// <summary>Tuvima ID did not accept this server's details.</summary>
    Rejected,

    /// <summary>Library is not live on Tuvima ID yet.</summary>
    AppUnavailable,
}

/// <summary>
/// The Tuvima ID card's state for the signed-in session (spec tuvima-id-sign-in, ID-WP3): the link as the Engine reports it, and the
/// linking in progress (the code to approve, and the check that runs while the owner approves it on Tuvima ID). Kept for the session so
/// leaving Settings and coming back does not lose a code that is still waiting. It never holds the server's key, a token or its hidden
/// Tuvima address: the Engine does not send them.
/// </summary>
public sealed class TuvimaIdLinkState : IDisposable
{
    private static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(5);

    private readonly IEngineApiClient _api;
    private CancellationTokenSource? _polling;

    public TuvimaIdLinkState(IEngineApiClient api) => _api = api;

    /// <summary>Raised whenever anything changes, so the card draws again.</summary>
    public event Action? Changed;

    /// <summary>How often the check runs, when a test needs it faster than the Engine's interval. Null uses the Engine's interval.</summary>
    public TimeSpan? PollIntervalOverride { get; set; }

    /// <summary>True until the first read of the link has come back.</summary>
    public bool Loading { get; private set; } = true;

    /// <summary>True when the link could not be read at all (the Engine did not answer).</summary>
    public bool StatusUnreadable { get; private set; }

    /// <summary>The link as the Engine reports it, or null before the first read (or when it could not be read).</summary>
    public TuvimaIdStatusResponse? Status { get; private set; }

    /// <summary>True while Start linking is being sent.</summary>
    public bool Starting { get; private set; }

    /// <summary>True while the code is shown and the card waits for the owner to approve it on Tuvima ID.</summary>
    public bool WaitingForApproval { get; private set; }

    /// <summary>The code to approve on Tuvima ID, while <see cref="WaitingForApproval"/>.</summary>
    public string? UserCode { get; private set; }

    /// <summary>The address that opens Tuvima ID with the code filled in (a button, and a QR code for a phone). Only ever an https address.</summary>
    public string? VerificationAddress { get; private set; }

    /// <summary>When the code runs out.</summary>
    public DateTimeOffset? CodeExpiresAt { get; private set; }

    /// <summary>True while Tuvima ID could not be reached during the check; the check keeps trying while the code lasts.</summary>
    public bool CheckUnreachable { get; private set; }

    public TuvimaIdLinkProblem Problem { get; private set; }

    /// <summary>The Engine's own plain sentence for the problem when it is the only way to tell variants apart (an approval already used or ran out).</summary>
    public string? ProblemMessage { get; private set; }

    /// <summary>Where to get a plan, when <see cref="Problem"/> is <see cref="TuvimaIdLinkProblem.PlanRequired"/>. Only ever an https address; null when the Engine sent none.</summary>
    public string? SubscribeAddress { get; private set; }

    /// <summary>How many servers the plan allows, when <see cref="Problem"/> is <see cref="TuvimaIdLinkProblem.ServerLimit"/> and the Engine said.</summary>
    public int? ServerLimit { get; private set; }

    /// <summary>True while Unlink is being sent.</summary>
    public bool Unlinking { get; private set; }

    /// <summary>True when the last Unlink changed nothing (Tuvima ID could not be reached, or this computer's clock is off).</summary>
    public bool UnlinkFailed { get; private set; }

    /// <summary>The Engine's own plain sentence for why Unlink changed nothing, or null when it sent none.</summary>
    public string? UnlinkMessage { get; private set; }

    /// <summary>The running check, so a test can wait for it to end.</summary>
    public Task PollingTask { get; private set; } = Task.CompletedTask;

    /// <summary>Reads the link. Quiet after the first time: the card keeps what it shows until the answer arrives.</summary>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        TuvimaIdStatusResponse? status;
        try
        {
            status = await _api.GetTuvimaIdStatusAsync(ct);
        }
        catch (OperationCanceledException)
        {
            // The page was left while reading; whoever left it needs nothing drawn.
            return;
        }

        Loading = false;
        StatusUnreadable = status is null;
        if (status is not null)
        {
            Status = status;
        }

        Raise();
    }

    /// <summary>Starts linking: asks the Engine for a code and, when it has one, starts the check that waits for the owner's approval.</summary>
    public async Task StartLinkAsync()
    {
        if (Starting || WaitingForApproval)
        {
            return;
        }

        StopPolling();
        Starting = true;
        ClearProblem();
        UnlinkFailed = false;
        UnlinkMessage = null;
        Raise();

        TuvimaIdStartLinkResponse? answer;
        try
        {
            answer = await _api.StartTuvimaIdLinkAsync(serverName: null);
        }
        finally
        {
            Starting = false;
        }

        switch (answer?.Outcome)
        {
            case TuvimaIdStartOutcomes.Started when !string.IsNullOrWhiteSpace(answer.UserCode) && HttpsAddress(answer.VerificationUriComplete ?? answer.VerificationUri) is { } address:
                UserCode = answer.UserCode;
                VerificationAddress = address;
                CodeExpiresAt = answer.ExpiresAt;
                WaitingForApproval = true;
                CheckUnreachable = false;
                Raise();
                BeginPolling(answer.IntervalSeconds, answer.ExpiresAt);
                return;
            case TuvimaIdStartOutcomes.ComingSoon or TuvimaIdStartOutcomes.AlreadyLinked:
                // The card was out of date: read the link again and show what is true now.
                await LoadAsync();
                return;
            case TuvimaIdStartOutcomes.BadName:
                Problem = TuvimaIdLinkProblem.BadName;
                break;
            default:
                Problem = TuvimaIdLinkProblem.Unreachable;
                break;
        }

        Raise();
    }

    /// <summary>Stops waiting for the owner. The Engine forgets the code (and the unused key) the same way it does when the owner unlinks something never finished.</summary>
    public async Task CancelLinkAsync()
    {
        StopPolling();
        ResetCode();
        Raise();
        await _api.UnlinkTuvimaIdAsync();
        await LoadAsync();
    }

    /// <summary>Unlinks this server. Returns true when the link is gone; otherwise <see cref="UnlinkFailed"/> is set.</summary>
    public async Task<bool> UnlinkAsync()
    {
        if (Unlinking)
        {
            return false;
        }

        Unlinking = true;
        UnlinkFailed = false;
        UnlinkMessage = null;
        Raise();

        TuvimaIdUnlinkResponse? answer;
        try
        {
            answer = await _api.UnlinkTuvimaIdAsync();
        }
        finally
        {
            Unlinking = false;
        }

        if (answer?.Outcome is TuvimaIdUnlinkOutcomes.Unlinked or TuvimaIdUnlinkOutcomes.NotLinked)
        {
            ClearProblem();
            await LoadAsync();
            return true;
        }

        UnlinkFailed = true;
        UnlinkMessage = string.IsNullOrWhiteSpace(answer?.Message) ? null : answer.Message;
        Raise();
        return false;
    }

    /// <summary>Puts the card back to its calm state after a problem (Try again).</summary>
    public void DismissProblem()
    {
        ClearProblem();
        Raise();
    }

    public void Dispose() => StopPolling();

    private void BeginPolling(int? engineIntervalSeconds, DateTimeOffset? expiresAt)
    {
        var interval = PollIntervalOverride
            ?? (engineIntervalSeconds is > 0 ? TimeSpan.FromSeconds(engineIntervalSeconds.Value) : DefaultInterval);
        var cancellation = _polling = new CancellationTokenSource();
        PollingTask = PollAsync(interval, expiresAt, cancellation.Token);
    }

    private async Task PollAsync(TimeSpan interval, DateTimeOffset? expiresAt, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(interval, ct);
            }
            catch (OperationCanceledException)
            {
                // Cancel was pressed, the page was left or the session ended; the state is already as it should be.
                return;
            }

            TuvimaIdLinkPollResponse? answer;
            try
            {
                answer = await _api.CheckTuvimaIdLinkAsync(ct);
            }
            catch (OperationCanceledException)
            {
                // Cancelled while asking; see above.
                return;
            }

            if (ct.IsCancellationRequested)
            {
                return;
            }

            if (answer is null)
            {
                // The Engine did not answer; the code may still be good, so keep trying until it runs out.
                if (expiresAt is { } end && DateTimeOffset.UtcNow >= end)
                {
                    Fail(TuvimaIdLinkProblem.Expired, null);
                    return;
                }

                CheckUnreachable = true;
                Raise();
                continue;
            }

            switch (answer.Outcome)
            {
                case TuvimaIdPollOutcomes.Pending:
                    CheckUnreachable = false;
                    Raise();
                    break;
                case TuvimaIdPollOutcomes.Unreachable:
                    CheckUnreachable = true;
                    Raise();
                    break;
                case TuvimaIdPollOutcomes.Linked:
                case TuvimaIdPollOutcomes.ComingSoon:
                    // Linked: the card now shows the link. Coming soon: the Engine says it is not live, and the status shows that.
                    ResetCode();
                    await LoadAsync(CancellationToken.None);
                    return;
                case TuvimaIdPollOutcomes.PlanRequired:
                    SubscribeAddress = HttpsAddress(answer.SubscribeUrl);
                    Fail(TuvimaIdLinkProblem.PlanRequired, null);
                    return;
                case TuvimaIdPollOutcomes.ServerLimit:
                    ServerLimit = answer.ServerLimit;
                    Fail(TuvimaIdLinkProblem.ServerLimit, null);
                    return;
                case TuvimaIdPollOutcomes.Denied:
                    Fail(TuvimaIdLinkProblem.Denied, null);
                    return;
                case TuvimaIdPollOutcomes.Unauthorized:
                    Fail(TuvimaIdLinkProblem.Unauthorized, answer.Message);
                    return;
                case TuvimaIdPollOutcomes.AppUnavailable:
                    Fail(TuvimaIdLinkProblem.AppUnavailable, null);
                    return;
                case TuvimaIdPollOutcomes.Rejected:
                    Fail(TuvimaIdLinkProblem.Rejected, null);
                    return;
                default:
                    // Expired, not started (the Engine forgot the code), or an answer this Dashboard does not know: start again.
                    Fail(TuvimaIdLinkProblem.Expired, null);
                    return;
            }
        }
    }

    private void Fail(TuvimaIdLinkProblem problem, string? message)
    {
        ResetCode();
        Problem = problem;
        ProblemMessage = string.IsNullOrWhiteSpace(message) ? null : message;
        Raise();
    }

    private void ResetCode()
    {
        WaitingForApproval = false;
        UserCode = null;
        VerificationAddress = null;
        CodeExpiresAt = null;
        CheckUnreachable = false;
    }

    private void ClearProblem()
    {
        Problem = TuvimaIdLinkProblem.None;
        ProblemMessage = null;
        SubscribeAddress = null;
        ServerLimit = null;
    }

    private void StopPolling()
    {
        _polling?.Cancel();
        _polling?.Dispose();
        _polling = null;
    }

    /// <summary>The address only when it is a full https address; anything else is dropped so a wrong answer cannot send the owner to another place.</summary>
    private static string? HttpsAddress(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps ? address.AbsoluteUri : null;

    private void Raise() => Changed?.Invoke();
}
