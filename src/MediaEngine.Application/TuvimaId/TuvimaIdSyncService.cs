using System.Text.Json;
using System.Threading.Channels;
using MediaEngine.Domain.Contracts;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.TuvimaId;

public sealed class TuvimaIdSyncService(
    TuvimaIdConfigurationProvider configuration,
    TuvimaIdLocalLink store,
    ITuvimaIdServerClient client,
    ITuvimaIdSyncRepository sync,
    ITuvimaIdLinkRepository links,
    ITuvimaIdPeopleRepository people,
    TuvimaIdPlanProofKeySource keySource,
    TimeProvider clock,
    ILogger<TuvimaIdSyncService> logger) : ITuvimaIdSync
{
    /// <summary>How often the changes feed is read while nothing else asks (Tuvima's answer, spec A9).</summary>
    public static readonly TimeSpan ChangesInterval = TimeSpan.FromMinutes(15);

    /// <summary>How often the plan proof is fetched while nothing else asks.</summary>
    public static readonly TimeSpan PlanProofInterval = TimeSpan.FromHours(24);

    /// <summary>The least time between two looks at the same Tuvima ID answer, whatever asks for them.</summary>
    public static readonly TimeSpan MinimumGap = TimeSpan.FromMinutes(1);

    /// <summary>The first wait after a failure (contract 10), then 2 minutes, then <see cref="LongestBackoff"/> every time. Never a tight loop: never more than one call a minute.</summary>
    public static readonly TimeSpan FirstBackoff = TimeSpan.FromMinutes(1);

    /// <summary>The longest wait between two tries after failures (contract 10: the ceiling is 5 minutes).</summary>
    public static readonly TimeSpan LongestBackoff = TimeSpan.FromMinutes(5);

    private const int MaxPagesPerRun = 20;
    private const int MaxChangesPerPage = 500;
    private const int MaxCursorLength = 512;
    private const int MaxReasonLength = 300;
    private const int MaxServerNameLength = 60;
    private const int MaxSubjectLength = 128;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    private string? _forClientId;
    private DateTimeOffset? _lastChangesAttempt;
    private DateTimeOffset? _changesBackoffUntil;
    private int _changesFailures;
    private bool _changesMore;
    private DateTimeOffset? _lastPlanAttempt;
    private DateTimeOffset? _planBackoffUntil;
    private int _planFailures;
    private volatile bool _signInRequested;
    private volatile bool _unreachable;
    private long _lastContactTicks;

    public TuvimaIdSyncHealth Health
    {
        get
        {
            var ticks = Interlocked.Read(ref _lastContactTicks);
            return new TuvimaIdSyncHealth(_unreachable, Math.Max(_changesFailures, _planFailures), ticks == 0 ? null : new DateTimeOffset(ticks, TimeSpan.Zero));
        }
    }

    public void RequestChangesCheck()
    {
        _signInRequested = true;
        _wake.Writer.TryWrite(true);
    }

    /// <summary>Waits for the next pass: up to <paramref name="max"/>, or less when <see cref="RequestChangesCheck"/> is called.</summary>
    public async Task WaitForWorkAsync(TimeSpan max, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(max);
        try
        {
            if (await _wake.Reader.WaitToReadAsync(limit.Token).ConfigureAwait(false))
            {
                _wake.Reader.TryRead(out _);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // The wait reached its limit, which is the ordinary way for the next pass to start.
        }
    }

    public async Task<TuvimaIdSyncRun> RunDueWorkAsync(CancellationToken ct = default)
    {
        if (!configuration.Current.IsEnabled)
        {
            return TuvimaIdSyncRun.NotLinked;
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // The first and cheapest question: is this server linked at all? Nothing leaves this computer unless it is.
            string clientId;
            using (var local = await store.ReadAsync(ct).ConfigureAwait(false))
            {
                if (local.Record is not { IsLinked: true } record || local.Key is null)
                {
                    ForgetTimings(null);
                    return TuvimaIdSyncRun.NotLinked;
                }

                clientId = record.ClientId!;
            }

            if (_forClientId != clientId)
            {
                ForgetTimings(clientId);
            }

            var changesPolled = false;
            var planFetched = false;
            var now = clock.GetUtcNow();
            var held = await sync.GetAsync(ct).ConfigureAwait(false);

            if (ChangesDue(now))
            {
                changesPolled = true;
                var outcome = await Guarded(() => PollChangesAsync(held.ChangesCursor, ct), () => ChangesFailed(reachable: true), ct).ConfigureAwait(false);
                if (outcome == StepOutcome.Stopped)
                {
                    return new TuvimaIdSyncRun(true, true, false);
                }

                now = clock.GetUtcNow();
                held = await sync.GetAsync(ct).ConfigureAwait(false);
            }

            if (PlanDue(held, now))
            {
                planFetched = true;
                var outcome = await Guarded(() => RefreshPlanProofAsync(held, ct), () => PlanFailed(reachable: true), ct).ConfigureAwait(false);
                if (outcome == StepOutcome.Stopped)
                {
                    return new TuvimaIdSyncRun(true, changesPolled, true);
                }
            }

            return new TuvimaIdSyncRun(true, changesPolled, planFetched);
        }
        finally
        {
            _gate.Release();
        }
    }

    private enum StepOutcome
    {
        Done,
        Failed,

        /// <summary>The server is no longer linked (or cannot sign): nothing more is asked this pass.</summary>
        Stopped,
    }

    /// <summary>A step that fails on this computer's own storage is logged and counted like a failed call (with its wait), so one bad write never ends the loop or makes it spin.</summary>
    private async Task<StepOutcome> Guarded(Func<Task<StepOutcome>> step, Func<StepOutcome> onError, CancellationToken ct)
    {
        try
        {
            return await step().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("A Tuvima ID step failed on this computer ({Error}); it will be tried again later.", ex.GetType().Name);
            return onError();
        }
    }

    private void ForgetTimings(string? clientId)
    {
        _forClientId = clientId;
        _lastChangesAttempt = null;
        _changesBackoffUntil = null;
        _changesFailures = 0;
        _changesMore = false;
        _lastPlanAttempt = null;
        _planBackoffUntil = null;
        _planFailures = 0;
        _signInRequested = false;
        _unreachable = false;
        Interlocked.Exchange(ref _lastContactTicks, 0);
    }

    // ---- The changes feed (contract 5) ----------------------------------------------------------------------------------------------------------

    private bool ChangesDue(DateTimeOffset now)
    {
        if (_changesBackoffUntil is { } until)
        {
            // After a failure the next look comes when the wait ends (1 minute, then 2, then 5), not at the 15-minute rhythm.
            return BackoffOver(now, until);
        }

        if (_lastChangesAttempt is not { } last)
        {
            return true; // The first look after the server started, or after it was linked.
        }

        var wanted = _changesMore || _signInRequested ? MinimumGap : ChangesInterval;
        return Elapsed(now, last, wanted);
    }

    private async Task<StepOutcome> PollChangesAsync(string? storedCursor, CancellationToken ct)
    {
        _lastChangesAttempt = clock.GetUtcNow();
        _signInRequested = false;
        _changesMore = false;

        // The address of the Tuvima ID this server is linked to: a person is only ever looked up under it.
        if (configuration.Current.IssuerOrNull()?.AbsoluteUri is not { } issuer)
        {
            return StepOutcome.Stopped;
        }

        var after = UsableCursor(storedCursor) ? storedCursor : null;
        var snapshot = false;
        for (var read = 0; read < MaxPagesPerRun; read++)
        {
            var call = await client.GetAsync(after is null ? "me/changes" : "me/changes?after=" + EncodeCursor(after), ct).ConfigureAwait(false);
            if (call.Outcome != TuvimaIdCallOutcome.Completed)
            {
                return Interpret(call.Outcome, isChanges: true);
            }

            if (call.StatusCode == 410 && call.ErrorCode == "cursor_expired")
            {
                if (after is null)
                {
                    return ChangesFailed(reachable: true);
                }

                // The cursor is too old (or unreadable): a call without it gives the full snapshot and a fresh cursor.
                after = null;
                snapshot = true;
                continue;
            }

            if (call.StatusCode == 403 && call.ErrorCode == "suspended")
            {
                await sync.SetSuspendedAsync(CleanReason(TuvimaIdJson.String(call.Body, "reason")) ?? DefaultSuspension, clock.GetUtcNow(), ct).ConfigureAwait(false);
                return ChangesSucceeded();
            }

            if (!call.Succeeded || !TryReadPage(call.Body, out var cursor, out var more, out var page))
            {
                return ChangesFailed(reachable: true);
            }

            using (page)
            {
                var now = clock.GetUtcNow();
                foreach (var change in page.RootElement.GetProperty("changes").EnumerateArray().Take(MaxChangesPerPage))
                {
                    await HandleChangeAsync(change, issuer, now, ct).ConfigureAwait(false);
                }
            }

            // The place is saved only after the page's changes were applied, so a stop in the middle repeats a page (every change is safe to repeat).
            await sync.SaveChangesCursorAsync(cursor, clock.GetUtcNow(), ct).ConfigureAwait(false);
            after = cursor;
            if (!more)
            {
                if (snapshot)
                {
                    await ReconcileServerRecordAsync(ct).ConfigureAwait(false);
                }

                return ChangesSucceeded();
            }
        }

        // More changes are waiting than one pass reads: the rest follows a minute later.
        _changesMore = true;
        return ChangesSucceeded();
    }

    private async Task HandleChangeAsync(JsonElement change, string issuer, DateTimeOffset now, CancellationToken ct)
    {
        if (change.ValueKind != JsonValueKind.Object || Text(change, "type") is not { } type)
        {
            return;
        }

        switch (type)
        {
            case "person_removed":
            case "account_closed":
                if (Subject(change) is { } removed)
                {
                    var ended = await people.EndPersonAsync(removed, issuer, now, ct).ConfigureAwait(false);
                    if (ended.Found)
                    {
                        logger.LogInformation("A person's Tuvima ID sign-in was ended ({Sessions} sessions); their account and data were kept.", ended.SessionsEnded);
                    }
                }

                break;

            case "email_match_changed":
                if (Subject(change) is { } changed)
                {
                    await people.MarkEmailCheckNeededAsync(changed, issuer, now, ct).ConfigureAwait(false);
                }

                break;

            case "plan_changed":
                await sync.RequestPlanRefreshAsync(ct).ConfigureAwait(false);
                break;

            case "server_renamed":
                if (CleanName(Text(change, "name")) is { } name)
                {
                    await sync.SaveServerNameAsync(name, ct).ConfigureAwait(false);
                }

                break;

            case "server_suspended":
                await sync.SetSuspendedAsync(CleanReason(Text(change, "reason")) ?? DefaultSuspension, now, ct).ConfigureAwait(false);
                logger.LogInformation("Tuvima ID reported that this server is suspended.");
                break;

            case "server_restored":
                await sync.SetSuspendedAsync(null, now, ct).ConfigureAwait(false);
                await sync.RequestPlanRefreshAsync(ct).ConfigureAwait(false);
                logger.LogInformation("Tuvima ID reported that this server's suspension ended.");
                break;

            default:
                // A kind of change this version does not know is left alone (later versions of the contract may add some).
                logger.LogDebug("A Tuvima ID change of an unknown kind was ignored.");
                break;
        }
    }

    /// <summary>After a full snapshot (the cursor had expired) things that arrive only as events may have been missed: the name and suspension are read from the server's own record, and a new plan proof is asked for.</summary>
    private async Task ReconcileServerRecordAsync(CancellationToken ct)
    {
        await sync.RequestPlanRefreshAsync(ct).ConfigureAwait(false);
        var call = await client.GetAsync("me", ct).ConfigureAwait(false);
        if (!call.Succeeded)
        {
            return;
        }

        if (CleanName(TuvimaIdJson.String(call.Body, "name")) is { } name)
        {
            await sync.SaveServerNameAsync(name, ct).ConfigureAwait(false);
        }

        var status = TuvimaIdJson.String(call.Body, "status");
        if (status == "suspended")
        {
            await sync.SetSuspendedAsync(CleanReason(TuvimaIdJson.String(call.Body, "suspendedReason")) ?? DefaultSuspension, clock.GetUtcNow(), ct).ConfigureAwait(false);
        }
        else if (status == "linked")
        {
            await sync.SetSuspendedAsync(null, clock.GetUtcNow(), ct).ConfigureAwait(false);
        }
    }

    private const string DefaultSuspension = "Tuvima ID has suspended this server.";

    private static bool TryReadPage(string? body, out string cursor, out bool more, out JsonDocument page)
    {
        cursor = string.Empty;
        more = false;
        page = null!;
        if (string.IsNullOrWhiteSpace(body))
        {
            return false;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return false;
        }

        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Object
            && Text(root, "cursor") is { } text && UsableCursor(text)
            && root.TryGetProperty("changes", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            cursor = text;
            more = root.TryGetProperty("more", out var flag) && flag.ValueKind == JsonValueKind.True;
            page = document;
            return true;
        }

        document.Dispose();
        return false;
    }

    private StepOutcome ChangesSucceeded()
    {
        _changesFailures = 0;
        _changesBackoffUntil = null;
        NoteContact();
        return StepOutcome.Done;
    }

    private StepOutcome ChangesFailed(bool reachable)
    {
        _changesFailures++;
        _changesBackoffUntil = clock.GetUtcNow() + Backoff(_changesFailures);
        if (reachable)
        {
            NoteContact();
        }
        else
        {
            _unreachable = true;
        }

        return StepOutcome.Failed;
    }

    // ---- The plan proof (contract 6) ------------------------------------------------------------------------------------------------------------

    private bool PlanDue(TuvimaIdSyncRecord held, DateTimeOffset now)
    {
        var wanted = held.PlanRefreshRequested
            || held.PlanCheckedAt is not { } checkedAt
            || Elapsed(now, checkedAt, PlanProofInterval);
        if (!wanted)
        {
            return false;
        }

        if (_planBackoffUntil is { } until && !BackoffOver(now, until))
        {
            return false;
        }

        return _lastPlanAttempt is not { } last || Elapsed(now, last, MinimumGap);
    }

    private async Task<StepOutcome> RefreshPlanProofAsync(TuvimaIdSyncRecord held, CancellationToken ct)
    {
        _lastPlanAttempt = clock.GetUtcNow();

        var record = await links.GetAsync(ct).ConfigureAwait(false);
        var issuer = configuration.Current.IssuerOrNull();
        if (record is not { IsLinked: true } || record.ClientId is not { } clientId || record.ServerId is not { } serverId || issuer is null)
        {
            return StepOutcome.Stopped;
        }

        var call = await client.GetAsync("me/plan-proof", ct).ConfigureAwait(false);
        if (call.Outcome != TuvimaIdCallOutcome.Completed)
        {
            return Interpret(call.Outcome, isChanges: false);
        }

        if (call.StatusCode == 403 && call.ErrorCode == "suspended")
        {
            await sync.SetSuspendedAsync(CleanReason(TuvimaIdJson.String(call.Body, "reason")) ?? DefaultSuspension, clock.GetUtcNow(), ct).ConfigureAwait(false);
            await sync.SavePlanCheckedAsync(clock.GetUtcNow(), ct).ConfigureAwait(false);
            return PlanSucceeded();
        }

        var proof = call.Succeeded ? TuvimaIdJson.String(call.Body, "planProof") : null;
        if (string.IsNullOrEmpty(proof))
        {
            return PlanFailed(reachable: true);
        }

        var (keys, check) = await KeysForAsync(proof, issuer, clientId, serverId, ct).ConfigureAwait(false);
        if (keys is null)
        {
            // Without Tuvima ID's key list nothing can be checked, which is not the proof's fault: it is tried again later and nothing is refused.
            return PlanFailed(reachable: false);
        }

        var now = clock.GetUtcNow();
        var failure = check.Proof is { } parsed ? TuvimaIdPlanProofVerifier.CheckFresh(parsed, now) : check.Failure;
        if (failure != TuvimaIdPlanProofFailure.None)
        {
            // A proof that fails a check is refused: the plan reads as unknown until a good one arrives. Only the reason's name is logged.
            logger.LogWarning("A plan proof from Tuvima ID was refused ({Reason}).", failure);
            await sync.MarkPlanProofRejectedAsync(now, ct).ConfigureAwait(false);
            return PlanFailed(reachable: true);
        }

        await links.SavePlanProofAsync(proof, now, ct).ConfigureAwait(false);
        await sync.SavePlanCheckedAsync(now, ct).ConfigureAwait(false);
        if (check.Proof is { } accepted && accepted.IssuedAt > now)
        {
            // The proof's issue time is Tuvima ID's own clock: time is never taken as earlier than it.
            await sync.NoteTimeSeenAsync(accepted.IssuedAt, ct).ConfigureAwait(false);
        }

        if (held.SuspendedReason is not null)
        {
            await sync.SetSuspendedAsync(null, now, ct).ConfigureAwait(false);
        }

        return PlanSucceeded();
    }

    /// <summary>
    /// Checks <paramref name="proof"/> against the kept key list. The list is fetched first when none is kept or it is a day old, and again when the
    /// proof names a key that is not in it (a key rotation) -- never more than once a minute. Returns null keys when no list could be had at all.
    /// </summary>
    private async Task<(TuvimaIdPlanProofKeys? Keys, TuvimaIdPlanProofCheck Check)> KeysForAsync(string proof, Uri issuer, string clientId, string serverId, CancellationToken ct)
    {
        var (keys, fetchedAt) = await keySource.GetKeptAsync(ct).ConfigureAwait(false);
        var fetchedNow = false;
        if (keys is null || fetchedAt is not { } at || Elapsed(clock.GetUtcNow(), at, PlanProofInterval))
        {
            fetchedNow = true;
            keys = (await keySource.FetchAsync(ct).ConfigureAwait(false)).Keys ?? keys;
        }

        if (keys is null)
        {
            return (null, new TuvimaIdPlanProofCheck(null, TuvimaIdPlanProofFailure.UnknownKey));
        }

        var check = TuvimaIdPlanProofVerifier.Check(proof, keys, issuer, clientId, serverId);
        if (check.Failure == TuvimaIdPlanProofFailure.UnknownKey && !fetchedNow)
        {
            // A key id this list does not hold: Tuvima ID may have rotated its keys. One fresh list, and only if a minute has passed since the last.
            if ((await keySource.FetchAsync(ct).ConfigureAwait(false)).Keys is { } fresh)
            {
                keys = fresh;
                check = TuvimaIdPlanProofVerifier.Check(proof, keys, issuer, clientId, serverId);
            }
        }

        return (keys, check);
    }

    private StepOutcome PlanSucceeded()
    {
        _planFailures = 0;
        _planBackoffUntil = null;
        NoteContact();
        return StepOutcome.Done;
    }

    private StepOutcome PlanFailed(bool reachable)
    {
        _planFailures++;
        _planBackoffUntil = clock.GetUtcNow() + Backoff(_planFailures);
        if (reachable)
        {
            NoteContact();
        }
        else
        {
            _unreachable = true;
        }

        return StepOutcome.Failed;
    }

    // ---- Shared ---------------------------------------------------------------------------------------------------------------------------------

    /// <summary>Turns a call that did not complete into what the pass does next.</summary>
    private StepOutcome Interpret(TuvimaIdCallOutcome outcome, bool isChanges) =>
        outcome switch
        {
            // The link is gone, was dropped by Tuvima ID (the link service already marked it), or this computer cannot sign: nothing more now.
            TuvimaIdCallOutcome.NotLinked or TuvimaIdCallOutcome.NeedsLinkAgain or TuvimaIdCallOutcome.ComingSoon or TuvimaIdCallOutcome.UnlinkedByTuvimaId => StepOutcome.Stopped,
            _ => isChanges ? ChangesFailed(reachable: false) : PlanFailed(reachable: false),
        };

    private void NoteContact()
    {
        _unreachable = false;
        Interlocked.Exchange(ref _lastContactTicks, clock.GetUtcNow().UtcTicks);
    }

    /// <summary>1 minute after the first failure, 2 after the second, then 5 (the ceiling) after every further one.</summary>
    private static TimeSpan Backoff(int failures) =>
        failures <= 1 ? FirstBackoff : failures == 2 ? FirstBackoff * 2 : LongestBackoff;

    /// <summary>
    /// True when a failure's wait is over. A wait that reaches further than the longest one ever set (the clock was moved back after it was set) is
    /// over too, so a wrong clock cannot hold the checks off for hours.
    /// </summary>
    private static bool BackoffOver(DateTimeOffset now, DateTimeOffset until) => now >= until || until - now > LongestBackoff;

    /// <summary>True when at least <paramref name="gap"/> has passed since <paramref name="since"/>. A clock that moved backwards counts as passed, so a wrong clock cannot stop the checks.</summary>
    private static bool Elapsed(DateTimeOffset now, DateTimeOffset since, TimeSpan gap) => now < since || now - since >= gap;

    private static bool UsableCursor(string? cursor) =>
        !string.IsNullOrEmpty(cursor) && cursor.Length <= MaxCursorLength && cursor.All(c => c is > ' ' and < '\u007f');

    /// <summary>The cursor as a query value. Dots are escaped too: the client refuses a path that holds two of them in a row.</summary>
    private static string EncodeCursor(string cursor) => Uri.EscapeDataString(cursor).Replace(".", "%2E", StringComparison.Ordinal);

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? Subject(JsonElement change) =>
        Text(change, "sub") is { Length: > 0 and <= MaxSubjectLength } sub && sub.All(c => c is > ' ' and < '\u007f') ? sub : null;

    /// <summary>Removes control characters and invisible format characters (the Unicode Cf category: direction overrides, zero-width marks and the like), which could disguise text shown to the owner.</summary>
    private static string StripInvisible(string text) =>
        new(text.Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).ToArray());

    /// <summary>A server name from Tuvima ID: trimmed, 1 to 60 characters, no control characters (such a name is refused), invisible format characters removed.</summary>
    private static string? CleanName(string? name)
    {
        if (name is null || name.Any(char.IsControl))
        {
            return null;
        }

        var clean = StripInvisible(name).Trim();
        return clean.Length is > 0 and <= MaxServerNameLength ? clean : null;
    }

    /// <summary>Plain text for the owner: trimmed, no control or invisible format characters, not too long. Null when nothing is left.</summary>
    private static string? CleanReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return null;
        }

        var clean = StripInvisible(reason).Trim();
        if (clean.Length == 0)
        {
            return null;
        }

        return clean.Length > MaxReasonLength ? clean[..MaxReasonLength] : clean;
    }
}
