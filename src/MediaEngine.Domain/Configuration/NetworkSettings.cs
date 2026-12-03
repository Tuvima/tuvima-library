using System.Text.Json.Serialization;

namespace MediaEngine.Domain.Configuration;

/// <summary>
/// Administrator-desired network configuration. Runtime observations such as the
/// current public address, active mapping, and latest connectivity result never
/// belong in this file.
/// </summary>
public sealed class NetworkSettings
{
    [JsonPropertyName("schema_version")]
    public string SchemaVersion { get; set; } = "3.0";

    /// <summary>
    /// True when <c>remote.public_hostname</c> is a usable public address (see <see cref="PublicAddress"/>).
    /// Passkeys, linked sign-in and reset links need it.
    /// </summary>
    public bool HasValidPublicAddress() => PublicAddress.IsValid(Remote.PublicHostname);

    [JsonPropertyName("local")]
    public LocalNetworkSettings Local { get; set; } = new();

    [JsonPropertyName("remote")]
    public RemoteNetworkSettings Remote { get; set; } = new();

    [JsonPropertyName("streaming")]
    public NetworkStreamingSettings Streaming { get; set; } = new();

    [JsonPropertyName("native_app_access")]
    public NativeAppAccessSettings NativeAppAccess { get; set; } = new();
}

/// <summary>
/// Phone, TV and tablet apps always reach this Library through the Dashboard's app door; there is no on/off switch.
/// The only setting is the opt-in for packaged TV web apps (Settings > Network > Home network, "Allow Samsung and LG TV apps").
/// </summary>
public sealed class NativeAppAccessSettings
{
    /// <summary>
    /// Off by default: lets packaged TV web apps (origin <c>null</c> or an app scheme)
    /// call the app door cross-origin. Any web page can claim those origins, so leave it off unless a
    /// Tizen or webOS TV web app is in use. Set from Settings; the Dashboard re-reads it when the file changes.
    /// </summary>
    [JsonPropertyName("allow_browser_apps")]
    public bool AllowBrowserApps { get; set; }
}

public sealed class LocalNetworkSettings
{
    [JsonPropertyName("port")]
    public int Port { get; set; } = 5016;

    [JsonPropertyName("bind_mode")]
    public string BindMode { get; set; } = NetworkBindModes.Automatic;

    [JsonPropertyName("interface_id")]
    public string? InterfaceId { get; set; }

    [JsonPropertyName("discovery_enabled")]
    public bool DiscoveryEnabled { get; set; } = true;

    /// <summary>
    /// On by default: the Dashboard listens on the home network so phones, TVs and tablets can open it. Off binds the
    /// Dashboard to this computer only; it takes effect when the Dashboard restarts. The Engine is always local only.
    /// </summary>
    [JsonPropertyName("reach_other_devices")]
    public bool ReachOtherDevices { get; set; } = true;

    /// <summary>True once the first-run Windows firewall question (home networks only) has been answered, either way.</summary>
    [JsonPropertyName("firewall_prompt_answered")]
    public bool FirewallPromptAnswered { get; set; }

    [JsonPropertyName("preferred_server_name")]
    public string PreferredServerName { get; set; } = "tuvima";

    [JsonPropertyName("ipv6_enabled")]
    public bool Ipv6Enabled { get; set; } = true;

    /// <summary>
    /// Extra host names (no scheme, no port) the Dashboard answers to, in addition to IP addresses,
    /// localhost, this machine's name and the configured server/public names.
    /// </summary>
    [JsonPropertyName("allowed_hostnames")]
    public List<string> AllowedHostnames { get; set; } = [];
}

public sealed class RemoteNetworkSettings
{
    [JsonPropertyName("connection_mode")]
    public string ConnectionMode { get; set; } = NetworkConnectionModes.LocalOnly;

    [JsonPropertyName("automatic_router_configuration")]
    public bool AutomaticRouterConfiguration { get; set; }

    [JsonPropertyName("external_port")]
    public int? ExternalPort { get; set; }

    [JsonPropertyName("tls_termination_port")]
    public int? TlsTerminationPort { get; set; }

    /// <summary>
    /// True once the owner has turned on the Dashboard's own secure (HTTPS) connection on <see cref="HttpsPort"/> (built-in HTTPS
    /// and router door spec). Never on by default and never switched on by an install or an update.
    /// </summary>
    [JsonPropertyName("built_in_https")]
    public bool BuiltInHttps { get; set; }

    /// <summary>The port the Dashboard's own secure connection listens on, and that the router door opens. Null means <see cref="OutsideDoor.DefaultPort"/>.</summary>
    [JsonPropertyName("https_port")]
    public int? HttpsPort { get; set; }

    /// <summary>The port the secure connection listens on at home: the configured one, or the fixed default.</summary>
    [JsonIgnore]
    public int EffectiveHttpsPort => HttpsPort ?? OutsideDoor.DefaultPort;

    [JsonPropertyName("public_hostname")]
    public string? PublicHostname { get; set; }

    /// <summary>
    /// Optional extra port for a same-machine reverse proxy (Caddy, Tailscale Serve). Requests on it are always
    /// treated as remote and are the only ones whose forwarded headers are honoured. Null = off.
    /// </summary>
    [JsonPropertyName("proxy_port")]
    public int? ProxyPort { get; set; }

    [JsonPropertyName("trusted_proxies")]
    public List<string> TrustedProxies { get; set; } = [];

    [JsonPropertyName("trusted_proxy_networks")]
    public List<string> TrustedProxyNetworks { get; set; } = [];

    /// <summary>True once a secure outside path (Tailscale, reverse proxy or router mapping) has been chosen.</summary>
    [JsonIgnore]
    public bool HasOutsidePath =>
        !string.Equals(ConnectionMode?.Trim(), NetworkConnectionModes.LocalOnly, StringComparison.OrdinalIgnoreCase);
}

public sealed class NetworkStreamingSettings
{
    [JsonPropertyName("remote_quality")]
    public string RemoteQuality { get; set; } = RemoteStreamingQualities.Automatic;

    [JsonPropertyName("upload_protection_enabled")]
    public bool UploadProtectionEnabled { get; set; } = true;

    [JsonPropertyName("reserved_upload_mbps")]
    public int ReservedUploadMbps { get; set; } = 5;

    [JsonPropertyName("concurrent_remote_streams")]
    public string ConcurrentRemoteStreams { get; set; } = RemoteStreamConcurrencyModes.Automatic;
}

public static class NetworkBindModes
{
    public const string Automatic = "automatic";
    public const string SpecificInterface = "specific-interface";
}

public static class NetworkConnectionModes
{
    public const string LocalOnly = "local-only";
    public const string Tailscale = "tailscale";
    public const string DirectOnly = "direct-only";
    public const string Custom = "custom";
}

public static class RemoteStreamingQualities
{
    public const string Automatic = "automatic";
    public const string Original = "original";
    public const string Hd1080 = "1080p";
    public const string Hd720 = "720p";
    public const string DataSaver = "data-saver";
}

public static class RemoteStreamConcurrencyModes
{
    public const string Automatic = "automatic";
}

/// <summary>Fixed values for the router door (built-in HTTPS and router door spec D1).</summary>
public static class OutsideDoor
{
    /// <summary>
    /// The default outside port. Chosen below the operating systems' ephemeral ranges (32768 and up on Linux, 49152 and up on
    /// Windows and macOS) and the Kubernetes node-port range (30000 to 32767), and not assigned to well-known software.
    /// Shy confirms the number at the build's review (Q183).
    /// </summary>
    public const int DefaultPort = 29443;

    /// <summary>How many following ports are tried when the first choice is taken or refused.</summary>
    public const int NextFreePortAttempts = 10;
}
