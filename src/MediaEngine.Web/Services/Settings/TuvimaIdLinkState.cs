using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Web.Services.Integration;

namespace MediaEngine.Web.Services.Settings;

/// <summary>Why linking to Tuvima ID did not finish, in the words the card tells it (spec tuvima-id-sign-in, ID-WP3). <see cref="None"/> when nothing went wrong.</summary>
public enum TuvimaIdLinkProblem
{
    None,

    /// <summary>The Engine reported that Tuvima ID could not be reached.</summary>
    Unreachable,

    /// <summary>Library's own Engine did not answer, so nothing is known about Tuvima ID (a different thing from <see cref="Unreachable"/>).</summary>
    EngineFailed,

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
/// Tuvima address: the Engine does not send them. Every Engine route behind it needs the settings PIN unlocked where one is set, so nothing
/// is asked while it is locked, and the check that waits for the owner's approval pauses (and keeps the code) until it is unlocked again.
/// When the signed-in person changes, everything here is reset so the next administrator never sees the previous code.
/// </summary>
public sealed class TuvimaIdLinkState : IDisposable
{
    private static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(5);

    private readonly IEngineApiClient _api;
    private readonly DashboardSessionAccessor _session;
    private CancellationTokenSource? _polling;
    private (Guid? Account, Guid? Profile, Guid? Session, bool Administrator) _identity;
    private int _generation;
    private bool _pauseAnnounced;

    public TuvimaIdLinkState(IEngineApiClient api, DashboardSessionAccessor session)
    {
        _api = api;
        _session = session;
        _identity = IdentityNow();
        _session.OnAuthorityChanged += OnAuthorityChanged;
    }

    /// <summary>Raised whenever anything changes, so the card draws again.</summary>
    public event Action? Changed;

    /// <summary>How often the check runs, when a test needs it faster than the Engine's interval. Null uses the Engine's interval.</summary>
    public TimeSpan? PollIntervalOverride { get; set; }

    /// <summary>True until the first read of the link has come back.</summary>
    public bool Loading { get; private set; } = true;

    /// <summary>True when the last read of the link failed (the Engine did not answer): the card says so rather than showing what it knew before.</summary>
    public bool StatusUnreadable { get; private set; }

    /// <summary>
    /// True when the signed-in person is acting as a server administrator with the settings PIN unlocked where one is set: the condition for
    /// every Tuvima ID route on the Engine. Nothing is asked of the Engine while this is false.
    /// </summary>
    public bool IsUnlocked =>
        _session.Authority is { EffectiveAdministrator: true, AdministratorSurfaceUnlocked: true } authority
        && (authority.AdministratorUnlockExpiresAt is null || authority.AdministratorUnlockExpiresAt > DateTimeOffset.UtcNow);

    /// <summary>True when a read of the link was held back (locked, or the person changed) and should be made as soon as it is unlocked.</summary>
    public bool LoadPending { get; private set; } = true;

    /// <summary>True while a code is waiting for approval but settings are locked: the check is paused and the code kept.</summary>
    public bool Paused => WaitingForApproval && !IsUnlocked;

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

    /// <summary>True while the Engine reported Tuvima ID as unreachable during the check; the check keeps trying while the code lasts.</summary>
    public bool CheckUnreachable { get; private set; }

    /// <summary>True while Library's own Engine did not answer the check; the check keeps trying while the code lasts.</summary>
    public bool CheckEngineFailed { get; private set; }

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

    /// <summary>True when the last Unlink failed because the Engine did not answer at all.</summary>
    public bool UnlinkEngineFailed { get; private set; }

    /// <summary>The running check, so a test can wait for it to end.</summary>
    public Task PollingTask { get; private set; } = Task.CompletedTask;

    /// <summary>Reads the link. Quiet after the first time: the card keeps what it shows until the answer arrives. Does nothing while locked; <see cref="LoadPending"/> says a read is owed.</summary>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        if (!IsUnlocked)
        {
            LoadPending = true;
            Raise();
            return;
        }

        LoadPending = false;
        var generation = _generation;
        var status = await _api.GetTuvimaIdStatusAsync(ct);
        if (generation != _generation)
        {
            // The signed-in person changed while reading; the answer belongs to someone else.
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
        if (Starting || WaitingForApproval || !IsUnlocked)
        {
            return;
        }

        StopPolling();
        Starting = true;
        ClearProblem();
        ClearUnlinkFailure();
        Raise();

        var generation = _generation;
        TuvimaIdStartLinkResponse? answer;
        try
        {
            answer = await _api.StartTuvimaIdLinkAsync(serverName: null);
        }
        finally
        {
            if (generation == _generation)
            {
                Starting = false;
            }
        }

        if (generation != _generation)
        {
            return;
        }

        switch (answer?.Outcome)
        {
            case TuvimaIdStartOutcomes.Started when !string.IsNullOrWhiteSpace(answer.UserCode) && HttpsAddress(answer.VerificationUriComplete ?? answer.VerificationUri) is { } address:
                UserCode = answer.UserCode;
                VerificationAddress = address;
                CodeExpiresAt = answer.ExpiresAt;
                WaitingForApproval = true;
                CheckUnreachable = false;
                CheckEngineFailed = false;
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
                // No answer at all is Library's own Engine failing; an answer that says unreachable (or one this Dashboard cannot use) is Tuvima ID.
                Problem = answer is null ? TuvimaIdLinkProblem.EngineFailed : TuvimaIdLinkProblem.Unreachable;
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

        if (!IsUnlocked)
        {
            return false;
        }

        Unlinking = true;
        ClearUnlinkFailure();
        Raise();

        var generation = _generation;
        TuvimaIdUnlinkResponse? answer;
        try
        {
            answer = await _api.UnlinkTuvimaIdAsync();
        }
        finally
        {
            if (generation == _generation)
            {
                Unlinking = false;
            }
        }

        if (generation != _generation)
        {
            return false;
        }

        if (answer?.Outcome is TuvimaIdUnlinkOutcomes.Unlinked or TuvimaIdUnlinkOutcomes.NotLinked)
        {
            ClearProblem();
            await LoadAsync();
            return true;
        }

        UnlinkFailed = true;
        UnlinkEngineFailed = answer is null;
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

    public void Dispose()
    {
        _session.OnAuthorityChanged -= OnAuthorityChanged;
        StopPolling();
    }

    private (Guid? Account, Guid? Profile, Guid? Session, bool Administrator) IdentityNow() =>
        (_session.AccountId, _session.ActiveProfileId, _session.SessionId, _session.Authority?.EffectiveAdministrator == true);

    // Locking or unlocking settings is also an authority change: it only redraws (and the check pauses or resumes). Only a different
    // signed-in person, or losing administration, wipes what this holds.
    private void OnAuthorityChanged()
    {
        var identity = IdentityNow();
        if (identity == _identity)
        {
            Raise();
            return;
        }

        _identity = identity;
        _generation++;
        StopPolling();
        ResetCode();
        ClearProblem();
        ClearUnlinkFailure();
        Status = null;
        StatusUnreadable = false;
        Loading = true;
        LoadPending = true;
        Starting = false;
        Unlinking = false;
        Raise();
    }

    private void ClearUnlinkFailure()
    {
        UnlinkFailed = false;
        UnlinkEngineFailed = false;
        UnlinkMessage = null;
    }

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

            if (!IsUnlocked)
            {
                // Settings were locked while the owner approves: the Engine finishes the link only inside the check, so wait for the unlock
                // and keep the code. The card says it is paused.
                if (!_pauseAnnounced)
                {
                    _pauseAnnounced = true;
                    Raise();
                }

                continue;
            }

            _pauseAnnounced = false;

            // The client reports a cancelled or failed call as no answer rather than throwing.
            var answer = await _api.CheckTuvimaIdLinkAsync(ct);

            if (ct.IsCancellationRequested)
            {
                return;
            }

            if (answer is null)
            {
                if (!IsUnlocked)
                {
                    // Locked while asking: the refusal is not a failure, and the code is still good.
                    continue;
                }

                // The Engine did not answer; the code may still be good, so keep trying until it runs out.
                if (expiresAt is { } end && DateTimeOffset.UtcNow >= end)
                {
                    Fail(TuvimaIdLinkProblem.Expired, null);
                    return;
                }

                CheckEngineFailed = true;
                Raise();
                continue;
            }

            CheckEngineFailed = false;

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
        CheckEngineFailed = false;
        _pauseAnnounced = false;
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
