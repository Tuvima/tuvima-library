using System.Net;
using System.Net.Sockets;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Configuration;

namespace MediaEngine.Web.Services.Configuration;

/// <summary>Where a Dashboard request physically came from.</summary>
public enum IngressKind
{
    /// <summary>The same computer that runs Tuvima Library (loopback).</summary>
    ThisComputer,

    /// <summary>A device on the home network (private address or an administrator-trusted range).</summary>
    HomeNetwork,

    /// <summary>Anything else, including every request that arrived through the proxy port.</summary>
    Remote,
}

/// <summary>
/// The single answer to "is this request local?". It looks only at the connection's processed remote
/// address and the port the request arrived on, never at headers a browser can send. Forwarded headers
/// are applied (on the proxy port only) before this runs, and anything on the proxy port is Remote anyway.
/// </summary>
public sealed class IngressClassifier
{
    private readonly int? _proxyPort;
    private readonly int? _outsidePort;
    private readonly IReadOnlyList<System.Net.IPNetwork> _trustedNetworks;
    private readonly IReadOnlyList<IPAddress> _proxyAddresses;
    private readonly IReadOnlyList<System.Net.IPNetwork> _proxyNetworks;
    private readonly IReadOnlyList<IPAddress> _containerGateways;

    /// <param name="proxyPort">The dedicated proxy port, or null when none is configured.</param>
    /// <param name="outsidePort">
    /// The built-in secure connection's port, or null when it is off. Everything arriving on it is outside traffic, even from a
    /// home address (a router that loops outside requests back to the home network must not grant no-password sign-in).
    /// </param>
    /// <param name="trustedLocalNetworks"><c>auth.trusted_local_networks</c>: extra ranges that count as the home network.</param>
    /// <param name="trustedProxies">
    /// Configured reverse-proxy addresses/networks. A connection straight from one of them on the main port is a
    /// proxy relaying a visitor whose address is hidden (forwarded headers are not honoured there), so it is Remote.
    /// </param>
    public IngressClassifier(
        int? proxyPort,
        IEnumerable<string>? trustedLocalNetworks,
        IEnumerable<string>? trustedProxies = null,
        IEnumerable<string>? trustedProxyNetworks = null,
        IEnumerable<IPAddress>? containerGateways = null,
        int? outsidePort = null)
    {
        _outsidePort = outsidePort;
        // Behind Docker NAT an internet visitor arrives as the bridge gateway, so on a container install that one
        // address is not the home network unless the owner trusts it explicitly in auth.trusted_local_networks.
        _containerGateways = (containerGateways ?? [])
            .Select(address => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address)
            .ToArray();
        _proxyPort = proxyPort;
        _trustedNetworks = ParseNetworks(trustedLocalNetworks);
        _proxyNetworks = ParseNetworks(trustedProxyNetworks);
        _proxyAddresses = (trustedProxies ?? [])
            .Select(value => IPAddress.TryParse(value, out var address)
                ? (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address)
                : null)
            .OfType<IPAddress>()
            .ToArray();
    }

    private static System.Net.IPNetwork[] ParseNetworks(IEnumerable<string>? values) =>
        (values ?? [])
            .Select(value => System.Net.IPNetwork.TryParse(value, out var network) ? (System.Net.IPNetwork?)network : null)
            .OfType<System.Net.IPNetwork>()
            .ToArray();

    public IngressKind Classify(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Classify(context.Connection.RemoteIpAddress, context.Connection.LocalPort);
    }

    /// <summary>
    /// True when a configured reverse proxy connected to the main port. Forwarded headers are ignored there, so every
    /// visitor it relays shows the proxy's own address; the proxy should use the proxy port instead.
    /// </summary>
    public bool IsProxyOnMainPort(IPAddress? address, int localPort)
    {
        if (address is null || (_proxyPort is int proxyPort && localPort == proxyPort) || IsOutsidePort(localPort))
        {
            return false;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        return IsConfiguredProxy(address);
    }

    /// <summary>
    /// Loopback is this computer; a private address (or an administrator-trusted range) is the home network. Everything
    /// else is Remote: the proxy port, a configured proxy, an unknown address, a public address and, on a container
    /// install, the bridge gateway (an internet visitor behind Docker NAT) unless the owner trusts it explicitly.
    /// The no-password account is only ever offered to ThisComputer and HomeNetwork, so this must fail closed.
    /// </summary>
    public IngressKind Classify(IPAddress? address, int localPort)
    {
        if ((_proxyPort is int proxyPort && localPort == proxyPort) || IsOutsidePort(localPort) || address is null)
        {
            return IngressKind.Remote;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IsConfiguredProxy(address))
        {
            return IngressKind.Remote;
        }

        if (IPAddress.IsLoopback(address))
        {
            return IngressKind.ThisComputer;
        }

        if (IsInAny(_trustedNetworks, address))
        {
            return IngressKind.HomeNetwork;
        }

        if (_containerGateways.Any(gateway => gateway.Equals(address)))
        {
            return IngressKind.Remote;
        }

        return IsPrivate(address) ? IngressKind.HomeNetwork : IngressKind.Remote;
    }

    /// <summary>
    /// Clear evidence that a request came from outside the home, not merely that it is not known to be home: it carried forwarding
    /// headers, arrived on the proxy port or straight from a configured reverse proxy, or its own address is publicly routable.
    /// A container bridge gateway, a private address and a Tailscale address (100.64.0.0/10) are not evidence on their own.
    /// </summary>
    public bool HasOutsideEvidence(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var address = context.Connection.RemoteIpAddress;
        var port = context.Connection.LocalPort;
        return OutsideRequestEvidence.IsClearlyOutside(
            context.WasForwarded(),
            (_proxyPort is int proxyPort && port == proxyPort) || IsOutsidePort(port) || IsProxyOnMainPort(address, port),
            address,
            _containerGateways);
    }

    /// <summary>
    /// The wire value to send the Engine for this request: this computer, the home network, <see cref="ClientIngressValues.Outside"/>
    /// (remote with clear evidence, or any forwarded request) or plain remote (not known to be home).
    /// </summary>
    public string ToWirePlace(HttpContext context)
    {
        var kind = Classify(context);
        return context.WasForwarded() || (kind == IngressKind.Remote && HasOutsideEvidence(context))
            ? ClientIngressValues.Outside
            : kind.ToWireValue();
    }

    private bool IsOutsidePort(int localPort) => _outsidePort is int outsidePort && localPort == outsidePort;

    private bool IsConfiguredProxy(IPAddress address) =>
        _proxyAddresses.Any(proxy => proxy.Equals(address)) || IsInAny(_proxyNetworks, address);

    private static bool IsInAny(IReadOnlyList<System.Net.IPNetwork> networks, IPAddress address)
    {
        foreach (var network in networks)
        {
            if (network.BaseAddress.AddressFamily == address.AddressFamily)
            {
                if (network.Contains(address))
                {
                    return true;
                }
            }
            else if (network.BaseAddress.AddressFamily == AddressFamily.InterNetworkV6
                && address.AddressFamily == AddressFamily.InterNetwork
                && network.Contains(address.MapToIPv6()))
            {
                // An IPv4 address against an IPv4-mapped IPv6 range such as ::ffff:10.0.0.0/104.
                return true;
            }
        }

        return false;
    }

    private static bool IsPrivate(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            // fe80::/10 link-local and fc00::/7 unique-local.
            return address.IsIPv6LinkLocal || (bytes[0] & 0xFE) == 0xFC;
        }

        return address.AddressFamily == AddressFamily.InterNetwork
            && (bytes[0] == 10
                || bytes[0] == 192 && bytes[1] == 168
                || bytes[0] == 172 && bytes[1] is >= 16 and <= 31
                || bytes[0] == 169 && bytes[1] == 254);
    }
}

public static class IngressClassifierExtensions
{
    /// <summary>The wire value (<c>this_computer</c>, <c>home_network</c> or <c>remote</c>) sent to the Engine.</summary>
    public static string ToWireValue(this IngressKind kind) => kind switch
    {
        IngressKind.ThisComputer => ClientIngressValues.ThisComputer,
        IngressKind.HomeNetwork => ClientIngressValues.HomeNetwork,
        _ => ClientIngressValues.Remote,
    };

    /// <summary>Reads a wire value back into a place. Anything unrecognised, including "outside", counts as remote (fail closed).</summary>
    public static IngressKind FromWireValue(string? value) => value switch
    {
        ClientIngressValues.ThisComputer => IngressKind.ThisComputer,
        ClientIngressValues.HomeNetwork => IngressKind.HomeNetwork,
        _ => IngressKind.Remote,
    };

    /// <summary>Where this request came from, as the Engine's wire value.</summary>
    public static string ClientIngress(this HttpContext context) =>
        // A forwarded request came through a tunnel or proxy, so it is never trusted as this computer or the home network;
        // it, and a remote request with a public address or the proxy port, is marked clearly outside for the off switch.
        context.RequestServices.GetRequiredService<IngressClassifier>().ToWirePlace(context);

    /// <summary>
    /// True when the visitor's own request carried forwarding headers. A tunnel or proxy running on this computer looks
    /// like loopback, so the Engine does not offer the no-password sign-in to a visitor it may be relaying.
    /// </summary>
    public static bool WasForwarded(this HttpContext context) =>
        ForwardingHeaders.Any(context.Request.Headers.ContainsKey);

    // UseForwardedHeaders may already have moved X-Forwarded-For to X-Original-For, and common tunnels add their own.
    private static readonly string[] ForwardingHeaders =
    [
        "X-Forwarded-For", "X-Original-For", "Forwarded", "Via", "X-Real-IP", "CF-Connecting-IP", "X-Forwarded-Host",
    ];
}
