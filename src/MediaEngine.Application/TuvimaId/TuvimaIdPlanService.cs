using MediaEngine.Application.Services;
using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.TuvimaId;

/// <summary>
/// Works out the plan from the stored plan proof and its key list, with the clock that was given. Nothing here sends anything.
/// <list type="bullet">
/// <item>A suspension (from the changes feed or a 403 on the proof) wins over everything: sign-in is stopped and features are off.</item>
/// <item>A proof that failed a check when it was fetched makes the plan unknown until a good one arrives. A stored proof that fails its checks again now reads as unknown too.</item>
/// <item>The last good proof is kept until its <c>exp</c>, so Tuvima ID being unreachable never switches a feature off early.</item>
/// <item>The pause never relies on this computer's clock alone: a proof that says paused is paused whatever the clock says, and a clock past <c>graceUntil</c> is paused whatever the proof said. Tuvima ID enforces the same rules at sign-in itself, so a wrong clock here extends nothing there.</item>
/// <item>Time never runs backwards here: the plan is judged at the latest of the clock, the latest time this server has ever seen (kept in the data store, so it survives a restart) and the proof's own issue time. Setting the clock back therefore cannot bring an ended proof back or undo a pause the clock caused.</item>
/// </list>
/// </summary>
public sealed class TuvimaIdPlanService(
    TuvimaIdConfigurationProvider configuration,
    ITuvimaIdLinkRepository links,
    ITuvimaIdSyncRepository sync,
    ITuvimaIdPeopleRepository people,
    TimeProvider clock) : ITuvimaIdPlan
{
    /// <summary>How far the stored latest time seen may fall behind the clock before it is written again (the stored time is for judging a set-back clock, so a minute's slack costs nothing).</summary>
    private static readonly TimeSpan TimeSeenWriteGap = TimeSpan.FromMinutes(1);

    // The last check, kept so a status that is read often does not verify the same signature again. The clock is applied on every read.
    // An immutable record swapped in one write: the service is a singleton and reads come from many requests at once.
    private volatile PlanCheckMemo? _memo;

    // True once the "who was told about the plan ending" marks were cleared for the current active stretch; a lapse starting makes it false again.
    private volatile bool _lapseMarksCleared;

    private sealed record PlanCheckMemo(string Proof, string? Keys, Uri Issuer, string ClientId, string ServerId, TuvimaIdPlanProofCheck Check);

    public async Task<TuvimaIdPlanFacts> GetAsync(CancellationToken ct = default)
    {
        var facts = await ReadAsync(ct).ConfigureAwait(false);
        if (facts.State == TuvimaIdPlanState.Active)
        {
            // The plan is back to active (a renewal): the next lapse is told to people once more.
            if (!_lapseMarksCleared)
            {
                await people.ClearLapseNoticesAsync(ct).ConfigureAwait(false);
                _lapseMarksCleared = true;
            }
        }
        else if (facts.LapseUnderway)
        {
            _lapseMarksCleared = false;
        }

        return facts;
    }

    private async Task<TuvimaIdPlanFacts> ReadAsync(CancellationToken ct)
    {
        var issuer = configuration.Current.IssuerOrNull();
        if (issuer is null || !configuration.Current.IsEnabled)
        {
            return TuvimaIdPlanFacts.NotLinked;
        }

        var record = await links.GetAsync(ct).ConfigureAwait(false);
        if (record is not { IsLinked: true } || record.ClientId is not { } clientId || record.ServerId is not { } serverId)
        {
            return TuvimaIdPlanFacts.NotLinked;
        }

        var held = await sync.GetAsync(ct).ConfigureAwait(false);

        // The plan is judged at the latest time ever seen, so a clock set back changes nothing; the stored mark follows the clock forward.
        var clockNow = clock.GetUtcNow();
        var now = held.LatestTimeSeenAt is { } seen && seen > clockNow ? seen : clockNow;
        if (held.LatestTimeSeenAt is not { } stored || clockNow - stored >= TimeSeenWriteGap)
        {
            await sync.NoteTimeSeenAsync(clockNow, ct).ConfigureAwait(false);
        }

        if (held.SuspendedReason is { } reason)
        {
            return new TuvimaIdPlanFacts(TuvimaIdPlanState.Suspended, null, reason, null, null, [], new Dictionary<string, long>());
        }

        if (held.PlanProofRejectedAt is not null)
        {
            return TuvimaIdPlanFacts.Unknown(TuvimaIdPlanUnknownReason.Rejected);
        }

        if (string.IsNullOrEmpty(record.PlanProof) || TuvimaIdPlanProofKeys.Parse(held.PlanProofKeys) is not { } keys)
        {
            return TuvimaIdPlanFacts.Unknown(TuvimaIdPlanUnknownReason.NotCheckedYet);
        }

        var check = CheckStored(record.PlanProof, held.PlanProofKeys, keys, issuer, clientId, serverId);
        if (check.Proof is not { } proof)
        {
            return TuvimaIdPlanFacts.Unknown(
                check.Failure == TuvimaIdPlanProofFailure.UnknownKey ? TuvimaIdPlanUnknownReason.NotCheckedYet : TuvimaIdPlanUnknownReason.Rejected);
        }

        return Evaluate(proof, proof.IssuedAt > now ? proof.IssuedAt : now);
    }

    /// <summary>The plan a proof describes at <paramref name="now"/>. Public so the rules can be read in one place and tested without a data store.</summary>
    public static TuvimaIdPlanFacts Evaluate(TuvimaIdPlanProof proof, DateTimeOffset now)
    {
        if (proof.Status == TuvimaIdPlanStatus.Paused || (proof.GraceUntil is { } graceUntil && now > graceUntil))
        {
            return new TuvimaIdPlanFacts(TuvimaIdPlanState.Paused, null, null, proof.PaidThrough, proof.GraceUntil, [], proof.Limits);
        }

        if (now >= proof.ExpiresAt)
        {
            return TuvimaIdPlanFacts.Unknown(TuvimaIdPlanUnknownReason.Expired);
        }

        var grace = proof.Status == TuvimaIdPlanStatus.Grace || (proof.PaidThrough is { } paidThrough && now > paidThrough);
        return new TuvimaIdPlanFacts(
            grace ? TuvimaIdPlanState.Grace : TuvimaIdPlanState.Active,
            null,
            null,
            proof.PaidThrough,
            proof.GraceUntil,
            proof.Features,
            proof.Limits);
    }

    public async Task<bool> IsFeatureAvailableAsync(string feature, CancellationToken ct = default) =>
        (await GetAsync(ct).ConfigureAwait(false)).IsFeatureAvailable(feature);

    public async Task<TuvimaIdPlanResponse> GetStatusPlanAsync(CancellationToken ct = default)
    {
        var facts = await GetAsync(ct).ConfigureAwait(false);
        var linkedPeople = await people.GetLinkedPeopleAsync(ct).ConfigureAwait(false);
        return new TuvimaIdPlanResponse
        {
            State = facts.State switch
            {
                TuvimaIdPlanState.Active => TuvimaIdPlanStates.Active,
                TuvimaIdPlanState.Grace => TuvimaIdPlanStates.Grace,
                TuvimaIdPlanState.Paused => TuvimaIdPlanStates.Paused,
                TuvimaIdPlanState.Suspended => TuvimaIdPlanStates.Suspended,
                _ => TuvimaIdPlanStates.Unknown,
            },
            UnknownReason = facts.State == TuvimaIdPlanState.Unknown
                ? facts.UnknownReason switch
                {
                    TuvimaIdPlanUnknownReason.Rejected => TuvimaIdPlanUnknownReasons.Rejected,
                    TuvimaIdPlanUnknownReason.Expired => TuvimaIdPlanUnknownReasons.Expired,
                    _ => TuvimaIdPlanUnknownReasons.NotCheckedYet,
                }
                : null,
            Features = [.. facts.Features],
            PaidThrough = facts.PaidThrough,
            GraceUntil = facts.GraceUntil,
            SuspendedReason = facts.SuspendedReason,
            IdSignInAvailable = facts.IdSignInAvailable,
            IdSignInPaused = facts.IdSignInPaused,
            PeopleNeedingLocalPassword = linkedPeople.Count(person => person.NeedsLocalPassword),
            HouseholdsCount = linkedPeople.Count,
        };
    }

    public async Task<TuvimaIdLapseNotice> GetLapseNoticeAsync(Guid accountId, CancellationToken ct = default)
    {
        var mine = await people.GetForAccountAsync(accountId, ct).ConfigureAwait(false);
        if (mine.Count == 0)
        {
            return new TuvimaIdLapseNotice(false, false, false);
        }

        var facts = await GetAsync(ct).ConfigureAwait(false);
        return new TuvimaIdLapseNotice(
            mine.Any(person => person.NeedsLocalPassword),
            facts.LapseUnderway,
            mine.All(person => person.LapseNoticeShownAt is not null));
    }

    public Task MarkLapseNoticeShownAsync(Guid accountId, CancellationToken ct = default) =>
        people.MarkLapseNoticeShownAsync(accountId, clock.GetUtcNow(), ct);

    private TuvimaIdPlanProofCheck CheckStored(string proof, string? keysJson, TuvimaIdPlanProofKeys keys, Uri issuer, string clientId, string serverId)
    {
        var memo = _memo;
        if (memo is not null
            && memo.Proof == proof
            && memo.Keys == keysJson && memo.Issuer == issuer && memo.ClientId == clientId && memo.ServerId == serverId)
        {
            return memo.Check;
        }

        var check = TuvimaIdPlanProofVerifier.Check(proof, keys, issuer, clientId, serverId);
        _memo = new PlanCheckMemo(proof, keysJson, issuer, clientId, serverId, check);
        return check;
    }
}
