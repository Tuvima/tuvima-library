using System.Text.Json.Serialization;

namespace MediaEngine.Contracts.WatchTogether;

/// <summary>
/// The Watch Together events the Library announces to the outside (watch-together spec v2 D14, WP7). They travel the two open ways:
/// Notifications (a plain line to Discord, ntfy, Slack and the other destinations) and signed application webhooks. They say what happened
/// in a session and who did it by display name. They never carry chat or reactions (those do not exist in this version, and only Tuvima Social
/// will ever supply them), and never a title unless the administrator allowed titles after the approval.
/// </summary>
public static class WatchTogetherAnnouncementEvents
{
    /// <summary>A person started a session.</summary>
    public const string Started = "watch_together.started";

    /// <summary>A person joined a session.</summary>
    public const string Joined = "watch_together.joined";

    /// <summary>A person left a session that carries on, or was disconnected from it.</summary>
    public const string Left = "watch_together.left";

    /// <summary>A member played, paused, sought, changed the speed or changed the title.</summary>
    public const string PlaybackChanged = "watch_together.playback_changed";

    /// <summary>The session is over.</summary>
    public const string Ended = "watch_together.ended";

    /// <summary>Every announcement event, in the order they are listed in Settings.</summary>
    public static readonly IReadOnlyList<string> All = [Started, Joined, Left, PlaybackChanged, Ended];

    /// <summary>The prefix every Watch Together announcement event shares.</summary>
    public const string Prefix = "watch_together.";

    /// <summary>The subject type the events carry. The subject id is the session id.</summary>
    public const string SubjectType = "watch-together-session";
}

/// <summary>
/// The body of every Watch Together announcement event (the <c>payload</c> of the webhook event). Only display names; <see cref="Title"/> is
/// null unless the administrator allowed titles. There is no field for chat or reactions.
/// </summary>
public sealed record WatchTogetherAnnouncementPayload
{
    [JsonPropertyName("session_id")] public Guid SessionId { get; init; }

    /// <summary>Who did it: the person's display name. Empty for an event with no person (a session that ended because nobody was connected).</summary>
    [JsonPropertyName("actor")] public string Actor { get; init; } = string.Empty;

    /// <summary>What the person did, for <c>watch_together.playback_changed</c>: <c>play</c>, <c>pause</c>, <c>seek</c>, <c>speed</c> or <c>change_title</c>. Null for the other events.</summary>
    [JsonPropertyName("action")] public string? Action { get; init; }

    /// <summary>Why a session ended: <c>everyone-left</c>, <c>host-left</c> or <c>idle</c>. Null for the other events.</summary>
    [JsonPropertyName("reason")] public string? Reason { get; init; }

    /// <summary>The display names of the people in the session after the change.</summary>
    [JsonPropertyName("members")] public IReadOnlyList<string> Members { get; init; } = [];

    [JsonPropertyName("member_count")] public int MemberCount { get; init; }

    /// <summary>The name of the film or episode. Only present when the administrator allowed titles; otherwise the field is absent.</summary>
    [JsonPropertyName("title")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Title { get; init; }
}

/// <summary>One announcement event as the Settings card lists it.</summary>
public sealed record WatchTogetherAnnouncementEventDto
{
    [JsonPropertyName("id")] public string Id { get; init; } = string.Empty;
    [JsonPropertyName("title")] public string Title { get; init; } = string.Empty;
    [JsonPropertyName("description")] public string Description { get; init; } = string.Empty;
}

/// <summary>
/// The administrator's Watch Together announcement choices (<c>GET /api/v1/watch-together/announcements</c>). Where each event goes is the
/// ordinary Notifications routing and the ordinary webhook list, not stored here.
/// </summary>
public sealed record WatchTogetherAnnouncementSettingsDto
{
    /// <summary>The one switch (spec D20): when on, nothing about Watch Together leaves this computer: no notification, no webhook, and later no chat.</summary>
    [JsonPropertyName("allOff")] public bool AllOff { get; init; }

    /// <summary>Whether announcements may name the film or episode. Off until the administrator approves it.</summary>
    [JsonPropertyName("allowTitles")] public bool AllowTitles { get; init; }

    /// <summary>The announcement events, so a screen lists them without hard-coding the names.</summary>
    [JsonPropertyName("events")] public IReadOnlyList<WatchTogetherAnnouncementEventDto> Events { get; init; } = [];

    /// <summary>How many switched-on webhooks receive at least one of these events.</summary>
    [JsonPropertyName("webhookCount")] public int WebhookCount { get; init; }
}

public sealed record WatchTogetherAnnouncementSettingsUpdateDto
{
    [JsonPropertyName("allOff")] public bool? AllOff { get; init; }

    /// <summary>Turning titles on needs the person to approve the plain-words statement first; send its hash here.</summary>
    [JsonPropertyName("allowTitles")] public bool? AllowTitles { get; init; }

    /// <summary>The statement hash the person confirmed (from the approval-required answer).</summary>
    [JsonPropertyName("approvalHash")] public string? ApprovalHash { get; init; }
}
