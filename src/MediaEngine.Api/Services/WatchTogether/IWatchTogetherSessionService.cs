using MediaEngine.Contracts.WatchTogether;

namespace MediaEngine.Api.Services.WatchTogether;

public enum WatchTogetherOutcome
{
    Ok,
    NotFound,
    NotMember,
    NotInvited,
    HostOnly,
    Full,
    Invalid,
}

public readonly record struct WatchTogetherResult<T>(WatchTogetherOutcome Outcome, T? Value = default)
{
    public bool IsOk => Outcome == WatchTogetherOutcome.Ok;

    public static WatchTogetherResult<T> Ok(T value) => new(WatchTogetherOutcome.Ok, value);
    public static WatchTogetherResult<T> Fail(WatchTogetherOutcome outcome) => new(outcome);
}

/// <summary>An invitation as the session service holds it (the Engine's memory only).</summary>
public sealed record WatchTogetherPendingInvite(Guid SessionId, Guid AssetId, string HostDisplayName, DateTimeOffset InvitedAtUtc, Guid? WorkId = null);

/// <summary>
/// The in-memory rooms (watch-together spec WP1). It knows rooms and members, never permissions: whether a person may join or be invited is
/// decided before these calls by <see cref="IWatchTogetherAccessService"/>. Nothing here is stored: a room is gone when its last member
/// leaves (D4).
/// </summary>
public interface IWatchTogetherSessionService
{
    /// <summary>Rooms that exist right now.</summary>
    int ActiveSessionCount { get; }

    /// <summary>Starts a room with the caller as host. A person is in one room at a time: any earlier room of theirs is left first.</summary>
    WatchTogetherResult<WatchTogetherSessionDto> Create(WatchTogetherPerson host, Guid assetId, bool hostOnlyControl, Guid? workId = null);

    /// <summary>A member (the host only, in a host-only room) invites another profile. Inviting someone already in the room is a no-op that succeeds.</summary>
    WatchTogetherResult<WatchTogetherPendingInvite> Invite(Guid sessionId, Guid actorProfileId, Guid inviteeProfileId);

    /// <summary>Joins a room the person was invited to (or is already in). Leaves any other room first.</summary>
    WatchTogetherResult<WatchTogetherSessionDto> Join(Guid sessionId, WatchTogetherPerson person);

    /// <summary>Turns down an invitation. Always succeeds, even for an invitation that is gone.</summary>
    void Decline(Guid sessionId, Guid profileId);

    /// <summary>Leaves a room. The room carries on, or ends by the rules in spec section 4.</summary>
    WatchTogetherResult<bool> Leave(Guid sessionId, Guid profileId);

    /// <summary>Play, pause, seek or speed. <see cref="WatchTogetherControlActions.ChangeTitle"/> goes through <see cref="ChangeTitle"/>.</summary>
    WatchTogetherResult<WatchTogetherSessionDto> Control(Guid sessionId, Guid profileId, WatchTogetherControlRequestDto request);

    /// <summary>
    /// Changes the title for everyone. <paramref name="removeProfileIds"/> are members who may not watch the new title: they are taken out
    /// of the room in the same step, never shown it.
    /// </summary>
    WatchTogetherResult<WatchTogetherSessionDto> ChangeTitle(Guid sessionId, Guid actorProfileId, Guid assetId, IReadOnlyCollection<Guid> removeProfileIds, Guid? workId = null);

    /// <summary>A player's position report: updates the room and answers what that player should do to stay in step.</summary>
    WatchTogetherResult<WatchTogetherSyncAdviceDto> Report(Guid sessionId, Guid profileId, WatchTogetherReportDto report);

    /// <summary>The room as a member sees it. Counts as a sign of life for that member.</summary>
    WatchTogetherResult<WatchTogetherSessionDto> Get(Guid sessionId, Guid profileId);

    /// <summary>Who is in a room (so the title can be re-checked against each of them). Empty for a room that does not exist.</summary>
    IReadOnlyList<WatchTogetherPerson> MembersOf(Guid sessionId);

    /// <summary>The room's current file, or null when it does not exist. Only for callers that already checked membership.</summary>
    Guid? AssetOf(Guid sessionId);

    /// <summary>Invitations waiting for a profile.</summary>
    IReadOnlyList<WatchTogetherPendingInvite> InvitesFor(Guid profileId);

    /// <summary>Whether a profile is in the room right now.</summary>
    bool IsMember(Guid sessionId, Guid profileId);

    /// <summary>Ends waits that ran their 10 seconds and drops members not heard from for 30. Called about once a second by the background worker.</summary>
    void Sweep();
}
