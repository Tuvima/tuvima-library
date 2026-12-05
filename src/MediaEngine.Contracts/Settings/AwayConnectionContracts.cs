using System.Text.Json.Serialization;

namespace MediaEngine.Contracts.Settings;

/// <summary>
/// Where the away-from-home connection by Tuvima address stands (away connection spec, section 4): the outside check's answer in plain
/// terms and the address people use. Tuvima only supplies the address, the certificate and the outside check; it never carries video.
/// </summary>
public sealed class AwayConnectionStatusDto
{
    /// <summary>One of <see cref="AwayConnectionSituations"/>.</summary>
    [JsonPropertyName("situation")] public string Situation { get; set; } = AwayConnectionSituations.Off;

    /// <summary>A plain sentence for the person, for example "Reachable from anywhere".</summary>
    [JsonPropertyName("summary")] public string Summary { get; set; } = string.Empty;

    /// <summary>When not reachable: the single likeliest reason (one of <see cref="AwayConnectionReasons"/>), otherwise null.</summary>
    [JsonPropertyName("reason")] public string? Reason { get; set; }

    /// <summary>When not reachable: the one next step in plain words, otherwise null.</summary>
    [JsonPropertyName("next_step")] public string? NextStep { get; set; }

    /// <summary>The address people use away from home (https, with the port when it is not 443); null until the outside check passes.</summary>
    [JsonPropertyName("public_url")] public string? PublicUrl { get; set; }

    /// <summary>When Tuvima last checked from outside, or null.</summary>
    [JsonPropertyName("checked_at")] public DateTimeOffset? CheckedAt { get; set; }

    /// <summary>One of <see cref="AwayCertificateStates"/>: "Secure connection ready", "Renews on" or "Expires soon".</summary>
    [JsonPropertyName("certificate_state")] public string CertificateState { get; set; } = AwayCertificateStates.None;

    /// <summary>When the certificate runs out, or null.</summary>
    [JsonPropertyName("certificate_expires_at")] public DateTimeOffset? CertificateExpiresAt { get; set; }

    /// <summary>True when Roku and similar apps may use the plain address (only when the check says reachable from anywhere).</summary>
    [JsonPropertyName("plain_address_allowed")] public bool PlainAddressAllowed { get; set; }
}

public static class AwayConnectionSituations
{
    /// <summary>Away access by Tuvima address is not switched on.</summary>
    public const string Off = "off";

    /// <summary>Tuvima's address service is not configured in this build yet.</summary>
    public const string ComingSoon = "coming-soon";

    /// <summary>The server is not linked to a Tuvima ID: link first.</summary>
    public const string NotLinked = "not-linked";

    /// <summary>The plan does not include (or no longer includes) the address.</summary>
    public const string PlanRequired = "plan-required";

    /// <summary>The router door or secure connection is not ready, so there is nothing to check from outside yet.</summary>
    public const string DoorNotReady = "door-not-ready";

    /// <summary>Tuvima's outside check is running.</summary>
    public const string Checking = "checking";

    /// <summary>The outside check passed: "Reachable from anywhere".</summary>
    public const string Reachable = "reachable";

    /// <summary>The outside check failed; see the reason and next step.</summary>
    public const string NotReachable = "not-reachable";

    /// <summary>Tuvima's address service is not answering; home use is unaffected.</summary>
    public const string TuvimaOffline = "tuvima-offline";
}

public static class AwayConnectionReasons
{
    public const string PortClosed = "port-closed";
    public const string Firewall = "firewall";
    public const string Certificate = "certificate";
    public const string SharedAddress = "shared-address";
}

public static class AwayCertificateStates
{
    public const string None = "none";
    public const string Ready = "ready";
    public const string Renews = "renews";
    public const string ExpiresSoon = "expires-soon";
    public const string Expired = "expired";
}
