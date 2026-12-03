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
