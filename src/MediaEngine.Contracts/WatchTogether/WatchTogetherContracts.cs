using System.Text.Json.Serialization;

namespace MediaEngine.Contracts.WatchTogether;

/// <summary>
/// The wire contract for Watch Together (watch-together spec v1 WP1 and WP2). Commands are plain HTTP calls under
/// <see cref="WatchTogetherRoutes.Base"/> (so every app, including TV apps, can use them); the Engine pushes room changes over
/// the existing <c>/intercom</c> live channel to the connections that subscribed to the room (<see cref="WatchTogetherClientMethods"/>).
/// Video is never relayed: every member streams from this Engine with the usual playback calls.
/// </summary>
public static class WatchTogetherRoutes
{
    public const string Base = "/api/v1/watch-together";
}

/// <summary>Live channel names. Hub methods a client invokes on <c>/intercom</c>, and the client methods the Engine calls back.</summary>
public static class WatchTogetherClientMethods
{
    /// <summary>Hub method: <c>WatchTogetherSubscribe(Guid sessionId)</c>. Only a member of the room may subscribe; anyone else gets a hub error.</summary>
    public const string Subscribe = "WatchTogetherSubscribe";

    /// <summary>Hub method: <c>WatchTogetherUnsubscribe(Guid sessionId)</c>.</summary>
    public const string Unsubscribe = "WatchTogetherUnsubscribe";

    /// <summary>Client method: the room changed (someone joined, left, paused, sought, changed speed or title, a wait began or ended). Payload <see cref="WatchTogetherSessionDto"/>.</summary>
    public const string SessionChanged = "WatchTogetherSessionChanged";

    /// <summary>Client method: the room is over (everyone left, or the host left a host-only room). Payload <see cref="WatchTogetherEndedDto"/>.</summary>
    public const string SessionEnded = "WatchTogetherSessionEnded";

    /// <summary>Client method: the signed-in person was invited. Sent only to that person's own connections. Payload <see cref="WatchTogetherInviteDto"/>.</summary>
    public const string Invited = "WatchTogetherInvited";
}

/// <summary>The three things a room can be doing.</summary>
public static class WatchTogetherPlayStates
{
    public const string Playing = "playing";
    public const string Paused = "paused";

    /// <summary>The room is held for at most 10 seconds for one member whose picture is still loading (spec D9).</summary>
    public const string Waiting = "waiting";
}

/// <summary>What a member asks the room to do. Every member may, unless the room is host-only (spec D5).</summary>
public static class WatchTogetherControlActions
{
    public const string Play = "play";
    public const string Pause = "pause";
    public const string Seek = "seek";
    public const string Speed = "speed";

    /// <summary>The chosen episode (or the next title) changed for everyone.</summary>
    public const string ChangeTitle = "changeTitle";
}

/// <summary>What a player is told to do to stay in step with the room.</summary>
public static class WatchTogetherAdviceKinds
{
    /// <summary>Within tolerance: do nothing.</summary>
    public const string None = "none";

    /// <summary>Slightly out: play at <see cref="WatchTogetherSyncAdviceDto.SpeedFactor"/> until told otherwise.</summary>
    public const string Nudge = "nudge";

    /// <summary>Too far out: jump to <see cref="WatchTogetherSyncAdviceDto.TargetPositionSeconds"/> and play at the room's speed.</summary>
    public const string Seek = "seek";

    /// <summary>The room is held (paused, or waiting for a slow member): hold at the target position.</summary>
    public const string Hold = "hold";
}

/// <summary>Why a join, invite or command was refused. Plain words for the person are the <c>message</c> of the problem response.</summary>
public static class WatchTogetherRefusals
{
    public const string NotSignedIn = "not-signed-in";
    public const string NoAccessToTitle = "no-access-to-title";
    public const string KidNotAllowed = "kid-not-allowed";
    public const string InvitesOff = "invites-off";
    public const string NotInvited = "not-invited";
    public const string NotMember = "not-member";
    public const string NotFound = "not-found";
    public const string HostOnly = "host-only";
    public const string Full = "full";
    public const string NotSetUpForAway = "not-set-up-for-away";
    public const string Unavailable = "unavailable";
}

public sealed record WatchTogetherMemberDto
{
    [JsonPropertyName("profileId")] public Guid ProfileId { get; init; }
    [JsonPropertyName("displayName")] public string DisplayName { get; init; } = string.Empty;
    [JsonPropertyName("avatarColor")] public string? AvatarColor { get; init; }
    [JsonPropertyName("isHost")] public bool IsHost { get; init; }

    /// <summary>The member's picture is still loading (the room may be waiting for them, up to 10 seconds).</summary>
    [JsonPropertyName("isBuffering")] public bool IsBuffering { get; init; }

    /// <summary>The room stopped waiting for this member; they should lower their quality and catch up. Never holds the others back.</summary>
    [JsonPropertyName("isBehind")] public bool IsBehind { get; init; }
}

/// <summary>Who did the last thing and what, so every screen can show "Alex paused" for 3 seconds.</summary>
public sealed record WatchTogetherLastActionDto
{
    [JsonPropertyName("profileId")] public Guid ProfileId { get; init; }
    [JsonPropertyName("displayName")] public string DisplayName { get; init; } = string.Empty;

    /// <summary>One of <see cref="WatchTogetherControlActions"/>.</summary>
    [JsonPropertyName("action")] public string Action { get; init; } = string.Empty;
    [JsonPropertyName("atUtc")] public DateTimeOffset AtUtc { get; init; }
}

/// <summary>
/// The room as every member sees it. The Engine is the clock: the room's position now is <see cref="PositionSeconds"/> plus the time
/// since <see cref="ServerTimeUtc"/> times <see cref="Rate"/> while <see cref="State"/> is playing. Nothing else about the room is kept.
/// </summary>
public sealed record WatchTogetherSessionDto
{
    [JsonPropertyName("sessionId")] public Guid SessionId { get; init; }

    /// <summary>The file everyone is playing (the chosen episode for a show). Each member streams it from this Engine.</summary>
    [JsonPropertyName("assetId")] public Guid AssetId { get; init; }
    /// <summary>The title's page id, as the person who chose it knew it; a joiner opens the player with it. Null when the chooser sent none (a client that only knows files).</summary>
    [JsonPropertyName("workId")] public Guid? WorkId { get; init; }

    /// <summary>One of <see cref="WatchTogetherPlayStates"/>.</summary>
    [JsonPropertyName("state")] public string State { get; init; } = WatchTogetherPlayStates.Paused;
    [JsonPropertyName("positionSeconds")] public double PositionSeconds { get; init; }

    /// <summary>The room's speed (1 is normal).</summary>
    [JsonPropertyName("rate")] public double Rate { get; init; } = 1d;

    /// <summary>When <see cref="PositionSeconds"/> was true, by the Engine's clock.</summary>
    [JsonPropertyName("serverTimeUtc")] public DateTimeOffset ServerTimeUtc { get; init; }

    /// <summary>Goes up on every change; a client ignores a push older than what it already holds.</summary>
    [JsonPropertyName("version")] public long Version { get; init; }

    /// <summary>True when only the host may pause, seek or change speed or title.</summary>
    [JsonPropertyName("hostOnlyControl")] public bool HostOnlyControl { get; init; }

    /// <summary>While the room is waiting, who it is waiting for.</summary>
    [JsonPropertyName("waitingForProfileId")] public Guid? WaitingForProfileId { get; init; }
    [JsonPropertyName("members")] public IReadOnlyList<WatchTogetherMemberDto> Members { get; init; } = [];
    [JsonPropertyName("lastAction")] public WatchTogetherLastActionDto? LastAction { get; init; }
}

public sealed record WatchTogetherEndedDto
{
    [JsonPropertyName("sessionId")] public Guid SessionId { get; init; }

    /// <summary><c>everyone-left</c>, <c>host-left</c> or <c>idle</c>.</summary>
    [JsonPropertyName("reason")] public string Reason { get; init; } = string.Empty;

    /// <summary>A plain sentence the app may show as it is.</summary>
    [JsonPropertyName("message")] public string Message { get; init; } = string.Empty;
}

public sealed record WatchTogetherStartRequestDto
{
    [JsonPropertyName("assetId")] public Guid AssetId { get; init; }
    /// <summary>The title's page id, as the person who chose it knew it; a joiner opens the player with it. Null when the chooser sent none (a client that only knows files).</summary>
    [JsonPropertyName("workId")] public Guid? WorkId { get; init; }
    [JsonPropertyName("hostOnlyControl")] public bool HostOnlyControl { get; init; }

    /// <summary>People to invite when the session starts (more can be invited later).</summary>
    [JsonPropertyName("inviteProfileIds")] public IReadOnlyList<Guid> InviteProfileIds { get; init; } = [];
}

public sealed record WatchTogetherInviteRequestDto
{
    [JsonPropertyName("profileIds")] public IReadOnlyList<Guid> ProfileIds { get; init; } = [];
}

/// <summary>One person who was not invited, and why, in plain words.</summary>
public sealed record WatchTogetherRefusedInviteDto
{
    [JsonPropertyName("profileId")] public Guid ProfileId { get; init; }

    /// <summary>One of <see cref="WatchTogetherRefusals"/>.</summary>
    [JsonPropertyName("reason")] public string Reason { get; init; } = string.Empty;
    [JsonPropertyName("message")] public string Message { get; init; } = string.Empty;
}

public sealed record WatchTogetherStartResultDto
{
    [JsonPropertyName("session")] public WatchTogetherSessionDto Session { get; init; } = new();
    [JsonPropertyName("invited")] public IReadOnlyList<Guid> Invited { get; init; } = [];
    [JsonPropertyName("notInvited")] public IReadOnlyList<WatchTogetherRefusedInviteDto> NotInvited { get; init; } = [];
}

public sealed record WatchTogetherInviteResultDto
{
    [JsonPropertyName("invited")] public IReadOnlyList<Guid> Invited { get; init; } = [];
    [JsonPropertyName("notInvited")] public IReadOnlyList<WatchTogetherRefusedInviteDto> NotInvited { get; init; } = [];
}

/// <summary>An invitation waiting for the signed-in person. Joining opens the title already in the session.</summary>
public sealed record WatchTogetherInviteDto
{
    [JsonPropertyName("sessionId")] public Guid SessionId { get; init; }
    [JsonPropertyName("assetId")] public Guid AssetId { get; init; }
    /// <summary>The title's page id, as the person who chose it knew it; a joiner opens the player with it. Null when the chooser sent none (a client that only knows files).</summary>
    [JsonPropertyName("workId")] public Guid? WorkId { get; init; }
    [JsonPropertyName("hostDisplayName")] public string HostDisplayName { get; init; } = string.Empty;
    [JsonPropertyName("invitedAtUtc")] public DateTimeOffset InvitedAtUtc { get; init; }
}

public sealed record WatchTogetherInviteListDto
{
    [JsonPropertyName("invites")] public IReadOnlyList<WatchTogetherInviteDto> Invites { get; init; } = [];
}

public sealed record WatchTogetherControlRequestDto
{
    /// <summary>One of <see cref="WatchTogetherControlActions"/>.</summary>
    [JsonPropertyName("action")] public string Action { get; init; } = string.Empty;

    /// <summary>For <c>seek</c>: where to go, in seconds.</summary>
    [JsonPropertyName("positionSeconds")] public double? PositionSeconds { get; init; }

    /// <summary>For <c>speed</c>: the new speed for everyone (0.5 to 3).</summary>
    [JsonPropertyName("rate")] public double? Rate { get; init; }

    /// <summary>For <c>changeTitle</c>: the new file. Anyone in the room who may not watch it is taken out of the room, never shown it.</summary>
    [JsonPropertyName("assetId")] public Guid? AssetId { get; init; }
    /// <summary>With <see cref="AssetId"/> on a title change: the new title's page id, as the chooser knew it.</summary>
    [JsonPropertyName("workId")] public Guid? WorkId { get; init; }
}

/// <summary>What a member's player tells the Engine every couple of seconds (and the moment it starts or stops buffering).</summary>
public sealed record WatchTogetherReportDto
{
    [JsonPropertyName("positionSeconds")] public double PositionSeconds { get; init; }

    /// <summary>The picture is stalled or still loading.</summary>
    [JsonPropertyName("isBuffering")] public bool IsBuffering { get; init; }
}

/// <summary>The Engine's answer to a report: what the player should do to stay within about 1.5 seconds of the room.</summary>
public sealed record WatchTogetherSyncAdviceDto
{
    /// <summary>One of <see cref="WatchTogetherAdviceKinds"/>.</summary>
    [JsonPropertyName("action")] public string Action { get; init; } = WatchTogetherAdviceKinds.None;

    /// <summary>Where the room is now, by the Engine's clock.</summary>
    [JsonPropertyName("targetPositionSeconds")] public double TargetPositionSeconds { get; init; }

    /// <summary>The speed to play at: the room's speed, nudged up or down while catching up.</summary>
    [JsonPropertyName("speedFactor")] public double SpeedFactor { get; init; } = 1d;

    /// <summary>Positive when this player is ahead of the room, negative when behind.</summary>
    [JsonPropertyName("driftSeconds")] public double DriftSeconds { get; init; }

    /// <summary>True only when the player is more than 3 seconds out, so the app may show "Catching up".</summary>
    [JsonPropertyName("showCatchingUp")] public bool ShowCatchingUp { get; init; }

    /// <summary>The room stopped waiting for this player: show the plain note and use a lower-quality stream.</summary>
    [JsonPropertyName("suggestLowerQuality")] public bool SuggestLowerQuality { get; init; }

    /// <summary>The room's state and version at the time, so a poller learns of changes without a second call.</summary>
    [JsonPropertyName("state")] public string State { get; init; } = WatchTogetherPlayStates.Paused;
    [JsonPropertyName("rate")] public double Rate { get; init; } = 1d;
    [JsonPropertyName("version")] public long Version { get; init; }
}

public sealed record WatchTogetherInviteeDto
{
    [JsonPropertyName("profileId")] public Guid ProfileId { get; init; }
    [JsonPropertyName("displayName")] public string DisplayName { get; init; } = string.Empty;
    [JsonPropertyName("avatarColor")] public string? AvatarColor { get; init; }

    /// <summary>This person has the Library open or an app connected right now.</summary>
    [JsonPropertyName("isOnline")] public bool IsOnline { get; init; }

    /// <summary>True when the person could join from away (they have a password, a passkey or a Tuvima ID and the Library allows away access).</summary>
    [JsonPropertyName("awayReady")] public bool AwayReady { get; init; }
}

public sealed record WatchTogetherInviteeListDto
{
    /// <summary>Everyone with access to the title who allows invites and may join (a Kid's profile only when a parent allowed it).</summary>
    [JsonPropertyName("invitees")] public IReadOnlyList<WatchTogetherInviteeDto> Invitees { get; init; } = [];

    /// <summary>Whether the Library allows away-from-home access at all. When false the window says "Not set up for away".</summary>
    [JsonPropertyName("awayAccessOn")] public bool AwayAccessOn { get; init; }
}

/// <summary>A person's own Watch Together settings. Only the person may change <c>allowInvites</c>; only a parent may change <c>kidsMayJoin</c>.</summary>
public sealed record WatchTogetherSettingsDto
{
    [JsonPropertyName("profileId")] public Guid ProfileId { get; init; }
    [JsonPropertyName("allowInvites")] public bool AllowInvites { get; init; } = true;

    /// <summary>For a Kid's profile: a parent allows it to join sessions. Ignored for every other profile.</summary>
    [JsonPropertyName("kidsMayJoin")] public bool KidsMayJoin { get; init; }
    [JsonPropertyName("isKidsProfile")] public bool IsKidsProfile { get; init; }

    /// <summary>For a Kid's profile: whether sessions it takes part in may be announced to Notifications and webhooks (spec v2 D18). On unless a parent turns it off. Ignored for every other profile.</summary>
    [JsonPropertyName("announceSessions")] public bool AnnounceSessions { get; init; } = true;
}

public sealed record WatchTogetherSettingsUpdateDto
{
    [JsonPropertyName("allowInvites")] public bool? AllowInvites { get; init; }
    [JsonPropertyName("kidsMayJoin")] public bool? KidsMayJoin { get; init; }

    /// <summary>A parent's choice for a Kid's profile: announce its sessions or not.</summary>
    [JsonPropertyName("announceSessions")] public bool? AnnounceSessions { get; init; }
}

/// <summary>"About 4 Mbps per person at 1080p": the plain estimate shown to the host before inviting remote friends (spec D10).</summary>
public sealed record WatchTogetherBandwidthEstimateDto
{
    [JsonPropertyName("people")] public int People { get; init; }
    [JsonPropertyName("height")] public int Height { get; init; }
    [JsonPropertyName("perPersonMbps")] public double PerPersonMbps { get; init; }
    [JsonPropertyName("totalMbps")] public double TotalMbps { get; init; }

    /// <summary>For example "About 4 Mbps per person at 1080p".</summary>
    [JsonPropertyName("perPersonText")] public string PerPersonText { get; init; } = string.Empty;

    /// <summary>For example "About 12 Mbps of your upload for 3 people".</summary>
    [JsonPropertyName("totalText")] public string TotalText { get; init; } = string.Empty;
}
