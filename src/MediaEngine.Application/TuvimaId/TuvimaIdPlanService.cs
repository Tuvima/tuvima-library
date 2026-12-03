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
/// </list>
/// </summary>
public sealed class TuvimaIdPlanService(
    TuvimaIdConfigurationProvider configuration,
    ITuvimaIdLinkRepository links,
    ITuvimaIdSyncRepository sync,
    ITuvimaIdPeopleRepository people,
    TimeProvider clock) : ITuvimaIdPlan
{
    // The last check, kept so a status that is read often does not verify the same signature again. The clock is applied on every read.
    private (string Proof, string? Keys, Uri Issuer, string ClientId, string ServerId, TuvimaIdPlanProofCheck Check)? _memo;

    public async Task<TuvimaIdPlanFacts> GetAsync(CancellationToken ct = default)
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

        return Evaluate(proof, clock.GetUtcNow());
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
        if (_memo is { } memo
            && memo.Proof == proof
            && memo.Keys == keysJson && memo.Issuer == issuer && memo.ClientId == clientId && memo.ServerId == serverId)
        {
            return memo.Check;
        }

        var check = TuvimaIdPlanProofVerifier.Check(proof, keys, issuer, clientId, serverId);
        _memo = (proof, keysJson, issuer, clientId, serverId, check);
        return check;
    }
}
