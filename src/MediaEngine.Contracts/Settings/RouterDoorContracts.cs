using System.Text.Json.Serialization;

namespace MediaEngine.Contracts.Settings;

/// <summary>
/// The router door and secure connection, in plain terms for Settings > Network > Remote access (built-in HTTPS and router door
/// spec, section 4). One answer drives the whole "Open the door" card: the situation, the ticking steps and, when needed, the
/// by-hand steps.
/// </summary>
public sealed class RouterDoorStatusDto
{
    /// <summary>One of <see cref="RouterDoorSituations"/>.</summary>
    [JsonPropertyName("situation")] public string Situation { get; set; } = RouterDoorSituations.Closed;

    /// <summary>The outside port the door is (or would be) opened on.</summary>
    [JsonPropertyName("port")] public int Port { get; set; }

    /// <summary>The ticking steps, in order: router answered, port opened, secure connection ready.</summary>
    [JsonPropertyName("steps")] public List<RouterDoorStepDto> Steps { get; set; } = [];

    /// <summary>A plain sentence for the person, for example "Library opened port 29443 on your router".</summary>
    [JsonPropertyName("summary")] public string Summary { get; set; } = string.Empty;

    /// <summary>The next port that is free on this computer, offered when <see cref="Situation"/> is port-in-use.</summary>
    [JsonPropertyName("next_free_port")] public int? NextFreePort { get; set; }

    /// <summary>What to copy into the router's own settings when it would not open the door itself; null otherwise.</summary>
    [JsonPropertyName("manual")] public RouterDoorManualStepsDto? Manual { get; set; }

    /// <summary>The method that opened the door (UPnP, NAT-PMP, PCP), when it did.</summary>
    [JsonPropertyName("method")] public string? Method { get; set; }

    /// <summary>True when Tuvima's secure address and certificate can be requested at all in this build.</summary>
    [JsonPropertyName("secure_connection_available")] public bool SecureConnectionAvailable { get; set; }

    /// <summary>One of <see cref="RouterDoorCertificateStates"/>.</summary>
    [JsonPropertyName("certificate_state")] public string CertificateState { get; set; } = RouterDoorCertificateStates.None;

    /// <summary>When the certificate runs out, or null without one.</summary>
    [JsonPropertyName("certificate_expires_at")] public DateTimeOffset? CertificateExpiresAt { get; set; }

    /// <summary>True when the certificate is within 10 days of running out (the card turns amber).</summary>
    [JsonPropertyName("certificate_expires_soon")] public bool CertificateExpiresSoon { get; set; }

    /// <summary>True when Library must be restarted before the secure connection starts listening.</summary>
    [JsonPropertyName("restart_required")] public bool RestartRequired { get; set; }

    /// <summary>The shared-address warning: true when the provider shares one address between homes, so a door cannot work.</summary>
    [JsonPropertyName("shared_address")] public bool SharedAddress { get; set; }
}

public sealed class RouterDoorStepDto
{
    /// <summary>One of <see cref="RouterDoorStepKeys"/>.</summary>
    [JsonPropertyName("key")] public string Key { get; set; } = string.Empty;

    /// <summary>One of <see cref="RouterDoorStepStatuses"/>.</summary>
    [JsonPropertyName("status")] public string Status { get; set; } = RouterDoorStepStatuses.Waiting;

    [JsonPropertyName("detail")] public string Detail { get; set; } = string.Empty;
}

/// <summary>The details someone needs to open the door by hand in their router.</summary>
public sealed class RouterDoorManualStepsDto
{
    /// <summary>This computer's home-network address, where the router must send the traffic.</summary>
    [JsonPropertyName("computer_address")] public string? ComputerAddress { get; set; }

    /// <summary>The port to forward (the same number outside and on this computer).</summary>
    [JsonPropertyName("port")] public int Port { get; set; }

    [JsonPropertyName("protocol")] public string Protocol { get; set; } = "TCP";

    /// <summary>The router's own address, where its settings page usually lives; null when not found.</summary>
    [JsonPropertyName("router_address")] public string? RouterAddress { get; set; }
}

public sealed class RouterDoorPortRequest
{
    [JsonPropertyName("port")] public int Port { get; set; }
}

public static class RouterDoorSituations
{
    public const string AdministratorNeedsPassword = "administrator-needs-password";

    /// <summary>The door has not been opened.</summary>
    public const string Closed = "closed";

    /// <summary>The router opened the port by itself.</summary>
    public const string RouterOpened = "router-opened";

    /// <summary>The router would not (or cannot): plain steps to forward by hand.</summary>
    public const string ManualNeeded = "manual-needed";

    /// <summary>The provider shares one address between homes: warned first, nothing is changed.</summary>
    public const string SharedAddress = "shared-address";

    /// <summary>Another program on this computer already uses the port.</summary>
    public const string PortInUse = "port-in-use";

    /// <summary>The door is open and Library is waiting for Tuvima's address and certificate.</summary>
    public const string WaitingForCertificate = "waiting-for-certificate";

    /// <summary>Tuvima's secure address and certificate cannot be requested yet (before the away connection ships).</summary>
    public const string SecureUnavailable = "secure-unavailable";

    /// <summary>Door open, certificate installed and the secure connection answering.</summary>
    public const string SecureReady = "secure-ready";
}

public static class RouterDoorStepKeys
{
    public const string RouterAnswered = "router-answered";
    public const string PortOpened = "port-opened";
    public const string SecureConnection = "secure-connection";
}

public static class RouterDoorStepStatuses
{
    public const string Waiting = "waiting";
    public const string Done = "done";
    public const string Failed = "failed";
}

public static class RouterDoorCertificateStates
{
    public const string None = "none";
    public const string Pending = "pending";
    public const string Ready = "ready";
    public const string Expired = "expired";
}
