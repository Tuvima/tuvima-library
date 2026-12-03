using System.Net;
using System.Net.Sockets;

namespace MediaEngine.Api.Services.LiveTv;

/// <summary>
/// Network tuners live on the home network, and finding or asking one makes no call outside it (spec live-tv-and-dvr D2). This turns what a
/// person types into a tuner address and refuses anything that is not on a home network, so a typed address can never send the Engine out.
/// No name lookup happens here.
/// </summary>
internal static class LocalNetworkAddress
{
    private static readonly string[] LocalNameSuffixes = [".local", ".lan", ".home", ".home.arpa", ".internal"];

    /// <summary>Turns "192.168.1.40", "192.168.1.40:80", "http://hdhomerun.local/" and the like into <c>http://host[:port]</c>.</summary>
    public static bool TryNormalizeTunerAddress(string? input, out Uri? address, out string? problem)
    {
        address = null;
        problem = null;
        var text = input?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            problem = "Type the address of the tuner, for example 192.168.1.40.";
            return false;
        }

        if (!text.Contains("://", StringComparison.Ordinal))
        {
            text = "http://" + text;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp || string.IsNullOrEmpty(uri.Host))
        {
            problem = "That is not an address Library can use for a tuner. Use the box's address on your home network, for example 192.168.1.40.";
            return false;
        }

        if (!IsLocalHost(uri.Host))
        {
            problem = "Tuners are found on your home network only. That address is not on it.";
            return false;
        }

        address = new Uri(uri.GetLeftPart(UriPartial.Authority));
        return true;
    }

    public static bool IsLocalHost(string host)
    {
        var trimmed = host.Trim('[', ']');
        if (IPAddress.TryParse(trimmed, out var ip))
        {
            return IsLocal(ip);
        }

        var name = trimmed.TrimEnd('.').ToLowerInvariant();
        return name.Length > 0
            && (!name.Contains('.', StringComparison.Ordinal) || LocalNameSuffixes.Any(suffix => name.EndsWith(suffix, StringComparison.Ordinal)));
    }

    public static bool IsLocal(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        if (IPAddress.IsLoopback(ip))
        {
            return true;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var bytes = ip.GetAddressBytes();
            return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || (bytes[0] & 0xFE) == 0xFC;
        }

        var b = ip.GetAddressBytes();
        return b[0] == 10
            || (b[0] == 172 && b[1] is >= 16 and <= 31)
            || (b[0] == 192 && b[1] == 168)
            || (b[0] == 169 && b[1] == 254);
    }
}
