using MediaEngine.Application.TuvimaId;
using MediaEngine.Api.Services.Networking;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Api.Security;

/// <summary>
/// The server's own home-network origins that are registered with Tuvima ID as return addresses (spec tuvima-id-sign-in A6). There is no single
/// place in the Engine that already lists them, so this reads the same network settings the rest of the Engine uses: the name devices find the
/// server by (<c>preferred_server_name</c> with <c>.local</c>), any extra home names the administrator allowed (<c>.local</c>, <c>.lan</c>,
/// <c>.home.arpa</c> only), this computer, and its private IPv4 addresses, each with the Dashboard's home port. The public address and the
/// away-from-home address are never included: linking never publishes the server's address (spec P1, A8). Reading makes no call to Tuvima.
/// </summary>
public sealed class TuvimaIdReturnAddressSource(IConfigurationLoader configuration, INetworkEnvironmentService environment) : ITuvimaIdReturnAddressSource
{
    public IReadOnlyList<string> GetOrigins()
    {
        var network = configuration.LoadNetwork();
        var port = network.Local.Port;
        var origins = new List<string>();

        if (!string.IsNullOrWhiteSpace(network.Local.PreferredServerName))
        {
            origins.Add(Origin($"{network.Local.PreferredServerName.Trim()}.local", port));
        }

        foreach (var name in network.Local.AllowedHostnames.Where(name => !string.IsNullOrWhiteSpace(name)))
        {
            var host = name.Trim();
            if (host.Contains("://", StringComparison.Ordinal) || host.Contains('/') || host.Contains(':'))
            {
                continue;
            }

            if (TuvimaIdReturnAddressRules.IsHomeNetworkHost(host) && !System.Net.IPAddress.TryParse(host, out _) && !host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            {
                origins.Add(Origin(host, port));
            }
        }

        origins.Add(Origin("localhost", port));

        foreach (var address in environment.GetUsableAddresses(includeIpv6: false))
        {
            if (address.AddressFamily != "ipv4")
            {
                continue;
            }

            if (network.Local.BindMode == NetworkBindModes.SpecificInterface
                && !string.Equals(address.InterfaceId, network.Local.InterfaceId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (TuvimaIdReturnAddressRules.IsHomeNetworkHost(address.Address))
            {
                origins.Add(Origin(address.Address, port));
            }
        }

        return origins;
    }

    private static string Origin(string host, int port) => $"http://{host}:{port}";
}
