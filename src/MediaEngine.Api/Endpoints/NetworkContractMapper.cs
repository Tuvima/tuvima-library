using MediaEngine.Contracts.Settings;
using MediaEngine.Domain.Configuration;

namespace MediaEngine.Api.Endpoints;

internal static class NetworkContractMapper
{
    public static NetworkSettingsDto ToContract(NetworkSettings settings) => new()
    {
        SchemaVersion = settings.SchemaVersion,
        Local = new LocalNetworkSettingsDto
        {
            Port = settings.Local.Port,
            BindMode = settings.Local.BindMode,
            InterfaceId = settings.Local.InterfaceId,
            DiscoveryEnabled = settings.Local.DiscoveryEnabled,
            ReachOtherDevices = settings.Local.ReachOtherDevices,
            FirewallPromptAnswered = settings.Local.FirewallPromptAnswered,
            PreferredServerName = settings.Local.PreferredServerName,
            Ipv6Enabled = settings.Local.Ipv6Enabled,
            AllowedHostnames = [.. settings.Local.AllowedHostnames],
        },
        Remote = new RemoteNetworkSettingsDto
        {
            ConnectionMode = settings.Remote.ConnectionMode,
            AutomaticRouterConfiguration = settings.Remote.AutomaticRouterConfiguration,
            ExternalPort = settings.Remote.ExternalPort,
            TlsTerminationPort = settings.Remote.TlsTerminationPort,
            BuiltInHttps = settings.Remote.BuiltInHttps,
            HttpsPort = settings.Remote.HttpsPort,
            PublicHostname = settings.Remote.PublicHostname,
            ProxyPort = settings.Remote.ProxyPort,
            TrustedProxies = [.. settings.Remote.TrustedProxies],
            TrustedProxyNetworks = [.. settings.Remote.TrustedProxyNetworks],
        },
        Streaming = new NetworkStreamingSettingsDto
        {
            RemoteQuality = settings.Streaming.RemoteQuality,
            UploadProtectionEnabled = settings.Streaming.UploadProtectionEnabled,
            ReservedUploadMbps = settings.Streaming.ReservedUploadMbps,
            ConcurrentRemoteStreams = settings.Streaming.ConcurrentRemoteStreams,
        },
        NativeAppAccess = new NativeAppAccessSettingsDto
        {
            AllowBrowserApps = settings.NativeAppAccess.AllowBrowserApps,
        },
    };

    public static NetworkSettings ToStorage(NetworkSettingsDto dto) => new()
    {
        SchemaVersion = dto.SchemaVersion,
        Local = new LocalNetworkSettings
        {
            Port = dto.Local.Port,
            BindMode = Normalize(dto.Local.BindMode),
            InterfaceId = NormalizeOptional(dto.Local.InterfaceId),
            DiscoveryEnabled = dto.Local.DiscoveryEnabled,
            ReachOtherDevices = dto.Local.ReachOtherDevices,
            FirewallPromptAnswered = dto.Local.FirewallPromptAnswered,
            PreferredServerName = Normalize(dto.Local.PreferredServerName),
            Ipv6Enabled = dto.Local.Ipv6Enabled,
            AllowedHostnames = (dto.Local.AllowedHostnames ?? [])
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim().ToLowerInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
        },
        Remote = new RemoteNetworkSettings
        {
            ConnectionMode = Normalize(dto.Remote.ConnectionMode),
            AutomaticRouterConfiguration = dto.Remote.AutomaticRouterConfiguration,
            ExternalPort = dto.Remote.ExternalPort,
            TlsTerminationPort = dto.Remote.TlsTerminationPort,
            BuiltInHttps = dto.Remote.BuiltInHttps,
            HttpsPort = dto.Remote.HttpsPort,
            PublicHostname = NormalizeOptional(dto.Remote.PublicHostname),
            ProxyPort = dto.Remote.ProxyPort,
            TrustedProxies = dto.Remote.TrustedProxies
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            TrustedProxyNetworks = dto.Remote.TrustedProxyNetworks
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
        },
        Streaming = new NetworkStreamingSettings
        {
            RemoteQuality = Normalize(dto.Streaming.RemoteQuality),
            UploadProtectionEnabled = dto.Streaming.UploadProtectionEnabled,
            ReservedUploadMbps = dto.Streaming.ReservedUploadMbps,
            ConcurrentRemoteStreams = Normalize(dto.Streaming.ConcurrentRemoteStreams),
        },
        NativeAppAccess = new NativeAppAccessSettings
        {
            AllowBrowserApps = dto.NativeAppAccess?.AllowBrowserApps == true,
        },
    };

    private static string Normalize(string? value) => value?.Trim().ToLowerInvariant() ?? string.Empty;
    private static string? NormalizeOptional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
