using System.Text.Json.Serialization;

namespace MediaEngine.Contracts.TuvimaId;

/// <summary>
/// The wire contract for linking this server to Tuvima ID (spec tuvima-id-sign-in, ID-WP1). Administrators only. Nothing here ever carries
/// the server's key, its access tokens, or its hidden Tuvima address (spec A12).
/// </summary>
public static class TuvimaIdRoutes
{
    public const string Base = "/settings/tuvima-id";
}

/// <summary>What <see cref="TuvimaIdStatusResponse.State"/> can be.</summary>
public static class TuvimaIdLinkStates
{
    /// <summary>No Tuvima ID address is configured yet. The feature shows "Coming soon" and nothing is ever sent to Tuvima.</summary>
    public const string ComingSoon = "coming_soon";

    /// <summary>Configured, and this server is not linked.</summary>
    public const string NotLinked = "not_linked";

    /// <summary>The administrator started linking and has not finished approving the code yet.</summary>
    public const string Linking = "linking";

    /// <summary>Linked to Tuvima ID.</summary>
    public const string Linked = "linked";

    /// <summary>The link record is here but this computer no longer holds the server's key (for example after a restore without keys): "This server needs to be linked again".</summary>
    public const string NeedsLinkAgain = "needs_link_again";
}

/// <summary>The link as the Settings card needs it. Answering this makes no call to Tuvima.</summary>
public sealed class TuvimaIdStatusResponse
{
    /// <summary>One of <see cref="TuvimaIdLinkStates"/>.</summary>
    [JsonPropertyName("state")]
    public string State { get; set; } = TuvimaIdLinkStates.ComingSoon;

    /// <summary>The name Tuvima ID holds for this server. Only when linked or needing a new link.</summary>
    [JsonPropertyName("server_name")]
    public string? ServerName { get; set; }

    [JsonPropertyName("linked_at")]
    public DateTimeOffset? LinkedAt { get; set; }

    /// <summary>True when this computer holds the server's key. Always false while not linked.</summary>
    [JsonPropertyName("has_key")]
    public bool HasKey { get; set; }

    /// <summary>Plain words for the person, or null when nothing needs saying.</summary>
    [JsonPropertyName("message")]
    public string? Message { get; set; }

    /// <summary>The owner's plan as this server last learned it from Tuvima ID (spec tuvima-id-sign-in, ID-WP5). Only when linked; answering this makes no call to Tuvima.</summary>
    [JsonPropertyName("plan")]
    public TuvimaIdPlanResponse? Plan { get; set; }
}

/// <summary>What <see cref="TuvimaIdPlanResponse.State"/> can be.</summary>
public static class TuvimaIdPlanStates
{
    /// <summary>The plan cannot be checked right now (no proof yet, a proof that failed its checks, or one that ran out). The card says "Can't check your plan right now". Features are off.</summary>
    public const string Unknown = "unknown";

    /// <summary>The plan is paid up.</summary>
    public const string Active = "active";

    /// <summary>The paid period ended and the 7 days of grace are running: "Premium ended on &lt;date&gt;. ID sign-in pauses on &lt;date&gt;."</summary>
    public const string Grace = "grace";

    /// <summary>Grace is over: Tuvima ID sign-in is paused. Nothing local is deleted; renewing resumes it with the same ids.</summary>
    public const string Paused = "paused";

    /// <summary>Tuvima staff suspended this server; <see cref="TuvimaIdPlanResponse.SuspendedReason"/> says why.</summary>
    public const string Suspended = "suspended";
}

/// <summary>What <see cref="TuvimaIdPlanResponse.UnknownReason"/> can be.</summary>
public static class TuvimaIdPlanUnknownReasons
{
    /// <summary>No plan proof has passed its checks yet (just linked, or Tuvima ID has not been reached).</summary>
    public const string NotCheckedYet = "not_checked_yet";

    /// <summary>A plan proof arrived but failed its checks (signature, wrong server, ran out) and was refused.</summary>
    public const string Rejected = "rejected";

    /// <summary>The last good proof ran out and no new one could be fetched.</summary>
    public const string Expired = "expired";
}

/// <summary>The plan facts the Settings card needs. Dates are Tuvima ID's. Carries no key, token, proof or address.</summary>
public sealed class TuvimaIdPlanResponse
{
    /// <summary>One of <see cref="TuvimaIdPlanStates"/>.</summary>
    [JsonPropertyName("state")]
    public string State { get; set; } = TuvimaIdPlanStates.Unknown;

    /// <summary>One of <see cref="TuvimaIdPlanUnknownReasons"/>, only when the state is unknown.</summary>
    [JsonPropertyName("unknown_reason")]
    public string? UnknownReason { get; set; }

    /// <summary>The names of the plan's features that are on right now (<c>sign_in</c>, <c>connect</c>, <c>watch_chat</c>, <c>watch_plus</c>). Empty when paused, suspended or unknown. Chat and Watch Together features are only recorded for now.</summary>
    [JsonPropertyName("features")]
    public List<string> Features { get; set; } = [];

    /// <summary>The end of the paid period, when the plan has one.</summary>
    [JsonPropertyName("paid_through")]
    public DateTimeOffset? PaidThrough { get; set; }

    /// <summary>The end of grace (7 days after <see cref="PaidThrough"/>): the day Tuvima ID sign-in pauses.</summary>
    [JsonPropertyName("grace_until")]
    public DateTimeOffset? GraceUntil { get; set; }

    /// <summary>Plain text from Tuvima for the owner, only when the state is suspended.</summary>
    [JsonPropertyName("suspended_reason")]
    public string? SuspendedReason { get; set; }

    /// <summary>True when Tuvima ID sign-in works on this server's plan right now.</summary>
    [JsonPropertyName("id_sign_in_available")]
    public bool IdSignInAvailable { get; set; }

    /// <summary>True when Tuvima ID sign-in is stopped because the plan lapsed or the server is suspended.</summary>
    [JsonPropertyName("id_sign_in_paused")]
    public bool IdSignInPaused { get; set; }

    /// <summary>How many people can sign in only with Tuvima ID (no local password or passkey), so they need one if the plan stops.</summary>
    [JsonPropertyName("people_needing_local_password")]
    public int PeopleNeedingLocalPassword { get; set; }

    /// <summary>How many households use a Tuvima ID on this server (0 shows "Nobody has joined with Tuvima ID yet"). A Tuvima ID covers a household, so this counts households, never who they are.</summary>
    [JsonPropertyName("households_count")]
    public int HouseholdsCount { get; set; }
}

/// <summary>Starts linking. The server name is what the owner sees on Tuvima ID's "Your servers" page (1 to 60 characters); blank uses the Library's own server name.</summary>
public sealed class TuvimaIdStartLinkRequest
{
    [JsonPropertyName("server_name")]
    public string? ServerName { get; set; }
}

/// <summary>What <see cref="TuvimaIdStartLinkResponse.Outcome"/> can be.</summary>
public static class TuvimaIdStartOutcomes
{
    public const string Started = "started";
    public const string ComingSoon = "coming_soon";
    public const string AlreadyLinked = "already_linked";
    public const string Unreachable = "unreachable";
    public const string BadName = "bad_name";
}

/// <summary>The code to approve on Tuvima ID, or why linking did not start.</summary>
public sealed class TuvimaIdStartLinkResponse
{
    /// <summary>One of <see cref="TuvimaIdStartOutcomes"/>.</summary>
    [JsonPropertyName("outcome")]
    public string Outcome { get; set; } = TuvimaIdStartOutcomes.Started;

    [JsonPropertyName("user_code")]
    public string? UserCode { get; set; }

    [JsonPropertyName("verification_uri")]
    public string? VerificationUri { get; set; }

    /// <summary>The address that opens Tuvima ID with the code filled in (a button, and a QR code for a phone).</summary>
    [JsonPropertyName("verification_uri_complete")]
    public string? VerificationUriComplete { get; set; }

    [JsonPropertyName("expires_at")]
    public DateTimeOffset? ExpiresAt { get; set; }

    /// <summary>How often, in seconds, the Dashboard may ask for the result. Asking sooner is answered without bothering Tuvima ID.</summary>
    [JsonPropertyName("interval_seconds")]
    public int? IntervalSeconds { get; set; }

    [JsonPropertyName("message")]
    public string? Message { get; set; }
}

/// <summary>What <see cref="TuvimaIdLinkPollResponse.Outcome"/> can be.</summary>
public static class TuvimaIdPollOutcomes
{
    /// <summary>Still waiting for the owner to approve the code.</summary>
    public const string Pending = "pending";
    public const string Linked = "linked";
    public const string NotStarted = "not_started";
    public const string Denied = "denied";
    public const string Expired = "expired";

    /// <summary>The owner's account has no plan; <see cref="TuvimaIdLinkPollResponse.SubscribeUrl"/> says where to get one.</summary>
    public const string PlanRequired = "plan_required";

    /// <summary>The owner already has the most servers the plan allows (<see cref="TuvimaIdLinkPollResponse.ServerLimit"/>).</summary>
    public const string ServerLimit = "server_limit";

    /// <summary>Tuvima ID refused the server's key, name or return address.</summary>
    public const string Rejected = "rejected";

    /// <summary>Library is not live on Tuvima Developers yet.</summary>
    public const string AppUnavailable = "app_unavailable";

    /// <summary>The approval ran out or was used already; start again.</summary>
    public const string Unauthorized = "unauthorized";

    /// <summary>Tuvima ID could not be reached; try again.</summary>
    public const string Unreachable = "unreachable";

    public const string ComingSoon = "coming_soon";
}

/// <summary>The result of checking whether the owner approved the code.</summary>
public sealed class TuvimaIdLinkPollResponse
{
    /// <summary>One of <see cref="TuvimaIdPollOutcomes"/>.</summary>
    [JsonPropertyName("outcome")]
    public string Outcome { get; set; } = TuvimaIdPollOutcomes.Pending;

    [JsonPropertyName("subscribe_url")]
    public string? SubscribeUrl { get; set; }

    [JsonPropertyName("server_limit")]
    public int? ServerLimit { get; set; }

    [JsonPropertyName("message")]
    public string? Message { get; set; }
}

/// <summary>What <see cref="TuvimaIdUnlinkResponse.Outcome"/> can be.</summary>
public static class TuvimaIdUnlinkOutcomes
{
    /// <summary>Tuvima ID let go of the server (or had already), and the local link and key are gone.</summary>
    public const string Unlinked = "unlinked";

    /// <summary>There was nothing to unlink.</summary>
    public const string NotLinked = "not_linked";

    /// <summary>Tuvima ID could not be reached, so nothing was changed. Try again.</summary>
    public const string Unreachable = "unreachable";
}

public sealed class TuvimaIdUnlinkResponse
{
    /// <summary>One of <see cref="TuvimaIdUnlinkOutcomes"/>.</summary>
    [JsonPropertyName("outcome")]
    public string Outcome { get; set; } = TuvimaIdUnlinkOutcomes.Unlinked;

    [JsonPropertyName("message")]
    public string? Message { get; set; }
}
