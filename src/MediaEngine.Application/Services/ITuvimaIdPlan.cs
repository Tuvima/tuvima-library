using MediaEngine.Contracts.TuvimaId;

namespace MediaEngine.Application.Services;

/// <summary>The plan names Tuvima ID can put in a plan proof (contract 6). <see cref="WatchChat"/> and <see cref="WatchPlus"/> are only recorded: nothing here acts on them yet (spec A5).</summary>
public static class TuvimaIdPlanFeatures
{
    public const string SignIn = "sign_in";
    public const string Connect = "connect";
    public const string WatchChat = "watch_chat";
    public const string WatchPlus = "watch_plus";
}

/// <summary>Where this server's plan stands as far as it can tell, never asking Tuvima ID (spec tuvima-id-sign-in, ID-WP5; contract section 10).</summary>
public enum TuvimaIdPlanState
{
    /// <summary>Not configured or not linked: there is no plan to speak of.</summary>
    NotLinked = 0,

    /// <summary>The plan cannot be checked right now; see <see cref="TuvimaIdPlanFacts.UnknownReason"/>. Features are off.</summary>
    Unknown,

    Active,

    /// <summary>The paid period ended and the grace days are running. Everything still works.</summary>
    Grace,

    /// <summary>Grace is over (or the proof says paused). Tuvima ID sign-in is stopped; nothing local is deleted.</summary>
    Paused,

    /// <summary>Tuvima staff suspended this server.</summary>
    Suspended,
}

public enum TuvimaIdPlanUnknownReason
{
    /// <summary>No proof has passed its checks yet.</summary>
    NotCheckedYet = 0,

    /// <summary>A fetched proof failed a check and was refused.</summary>
    Rejected,

    /// <summary>The last good proof ran out before a new one could be fetched.</summary>
    Expired,
}

/// <summary>
/// The plan as the sign-in button, the Settings card and the lapse rules read it. <see cref="IsFeatureAvailable"/> is true only while the plan is
/// active or in grace and its proof names the feature; every other state switches every feature off.
/// </summary>
public sealed record TuvimaIdPlanFacts(
    TuvimaIdPlanState State,
    TuvimaIdPlanUnknownReason? UnknownReason,
    string? SuspendedReason,
    DateTimeOffset? PaidThrough,
    DateTimeOffset? GraceUntil,
    IReadOnlyList<string> Features,
    IReadOnlyDictionary<string, long> Limits)
{
    private static readonly IReadOnlyList<string> NoFeatures = [];
    private static readonly IReadOnlyDictionary<string, long> NoLimits = new Dictionary<string, long>();

    public static TuvimaIdPlanFacts NotLinked { get; } = new(TuvimaIdPlanState.NotLinked, null, null, null, null, NoFeatures, NoLimits);

    public static TuvimaIdPlanFacts Unknown(TuvimaIdPlanUnknownReason reason) => new(TuvimaIdPlanState.Unknown, reason, null, null, null, NoFeatures, NoLimits);

    public bool IsFeatureAvailable(string feature) =>
        State is TuvimaIdPlanState.Active or TuvimaIdPlanState.Grace && Features.Contains(feature, StringComparer.Ordinal);

    /// <summary>Tuvima ID sign-in works right now. The sign-in button and the card's "linked" line read this.</summary>
    public bool IdSignInAvailable => IsFeatureAvailable(TuvimaIdPlanFeatures.SignIn);

    /// <summary>Tuvima ID sign-in is stopped by the plan (lapsed) or by a suspension. Unknown is not "paused": it is "can't check".</summary>
    public bool IdSignInPaused => State is TuvimaIdPlanState.Paused or TuvimaIdPlanState.Suspended;

    /// <summary>The plan is ending or has ended, so people who only have a Tuvima ID sign-in should be offered a local password.</summary>
    public bool LapseUnderway => State is TuvimaIdPlanState.Grace or TuvimaIdPlanState.Paused or TuvimaIdPlanState.Suspended;
}

/// <summary>What to say to one person about the plan ending (spec section 6: told once, offered a local password while they still can). The words are the Dashboard's.</summary>
public sealed record TuvimaIdLapseNotice(bool NeedsLocalPassword, bool PlanLapsing, bool AlreadyTold)
{
    /// <summary>True when the person has only a Tuvima ID sign-in, the plan is ending or has ended, and they have not been told yet.</summary>
    public bool ShouldTell => NeedsLocalPassword && PlanLapsing && !AlreadyTold;

    /// <summary>
    /// True when a Tuvima ID sign-in should offer this person a password or passkey of their own: they have only the Tuvima ID and the plan is
    /// ending or has ended. Unlike <see cref="ShouldTell"/> it ignores "told already": without an email Library cannot warn people before
    /// Tuvima ID sign-in stops, so the offer is made at every Tuvima ID sign-in until they have one (contract section 10).
    /// </summary>
    public bool ShouldOfferAtSignIn => NeedsLocalPassword && PlanLapsing;
}

/// <summary>
/// The read side of the plan: everything comes from what the server already holds (the last good plan proof, its key list, the suspension), and
/// reading never calls Tuvima ID. The plan is judged at the latest time this server has ever seen (kept in the data store), so a clock set back cannot revive an ended proof or undo a pause; a clock set ahead only brings a pause sooner (see <c>TuvimaIdPlanService</c>).
/// </summary>
public interface ITuvimaIdPlan
{
    Task<TuvimaIdPlanFacts> GetAsync(CancellationToken ct = default);

    Task<bool> IsFeatureAvailableAsync(string feature, CancellationToken ct = default);

    /// <summary>The plan, plus how many people need a local password, as the status answer carries it.</summary>
    Task<TuvimaIdPlanResponse> GetStatusPlanAsync(CancellationToken ct = default);

    /// <summary>What to tell the person who owns <paramref name="accountId"/> about the plan, by their own Tuvima ID sign-in.</summary>
    Task<TuvimaIdLapseNotice> GetLapseNoticeAsync(Guid accountId, CancellationToken ct = default);

    /// <summary>Notes that the person was told, so it is not told again.</summary>
    Task MarkLapseNoticeShownAsync(Guid accountId, CancellationToken ct = default);
}
