using MediaEngine.Contracts.Startup;
using MediaEngine.Domain.Services.ServerCertificates;
using MediaEngine.Web.Services.Configuration;
using MediaEngine.Web.Services.Integration;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;

namespace MediaEngine.Web.Startup;

/// <summary>What <see cref="DashboardNetworkingExtensions.AddDashboardNetworking"/> works out that the rest of start-up needs.</summary>
public sealed record DashboardNetwork(
    string ConfigDirectory,
    DashboardConfigurationReader Config,
    MediaEngine.Domain.Configuration.NetworkSettings Settings,
    int? ProxyPort);

/// <summary>
/// Where the Dashboard listens and who it answers to: the shared configuration folder, key storage, the proxy port, the home
/// network address, the host allow list, the firewall question and forwarded headers. Called from <c>Program.cs</c>.
/// </summary>
public static class DashboardNetworkingExtensions
{
    // Hosting diagnostics include the raw query string in request start and finish messages.
    public static ILoggingBuilder ProtectRequestQueries(this ILoggingBuilder logging) =>
        logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);

    public static DashboardNetwork AddDashboardNetworking(this WebApplicationBuilder builder)
    {
        builder.Logging.ProtectRequestQueries();
        var collection = builder.Services;
        // Resolve Dashboard config the same way the Engine does so UI palette tokens
        // stay aligned with config/ui/palette.json in local, service, and Docker runs.
        string configDir = Environment.GetEnvironmentVariable("TUVIMA_CONFIG_DIR")
                        ?? builder.Configuration["MediaEngine:ConfigDirectory"]
                        ?? "config";
        string dataProtectionDir = Environment.GetEnvironmentVariable("TUVIMA_DATA_PROTECTION_DIR")
                                ?? Path.Combine(configDir, ".keys");
        Directory.CreateDirectory(dataProtectionDir);
        collection.AddDataProtection()
            .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionDir))
            .SetApplicationName("Tuvima.Library");
        var dashboardConfig = new DashboardConfigurationReader(configDir);
        collection.AddSingleton(dashboardConfig);
        var networkSettings = dashboardConfig.LoadNetwork();

        // Installed/service deployments use the user-facing network port from the shared
        // configuration. Explicit host configuration (launchSettings, ASPNETCORE_URLS,
        // container settings) remains authoritative for development and orchestration.
        var explicitUrls = builder.Configuration["urls"] ?? Environment.GetEnvironmentVariable("ASPNETCORE_URLS");
        var tailscaleUrl = Environment.GetEnvironmentVariable("TUVIMA_TAILSCALE_URL");
        var proxyPort = ProxyPortConfiguration.Resolve(
            networkSettings,
            Environment.GetEnvironmentVariable("TUVIMA_PROXY_PORT"),
            tailscaleUrl);
        var proxyUrl = proxyPort is int proxyPortValue ? ProxyPortConfiguration.BindUrl(networkSettings.Remote, proxyPortValue) : null;
        // The Dashboard listens on the home network by default; Settings > Network "Reach from other devices" off keeps it on
        // this computer (takes effect on restart). The Engine itself always stays local.
        // Built-in HTTPS (router door): only when the owner turned it on. The certificate is read from the protected key folder
        // the Engine writes to, and a replaced certificate is picked up without a restart.
        int? securePort = null;
        string? secureUrl = null;
        if (networkSettings.Remote.BuiltInHttps)
        {
            securePort = networkSettings.Remote.EffectiveHttpsPort;
            if (securePort == networkSettings.Local.Port || securePort == proxyPort)
            {
                throw new InvalidOperationException("remote.https_port must differ from local.port and remote.proxy_port.");
            }

            secureUrl = $"https://{DashboardBinding.AllInterfaces}:{securePort}";
            var certificates = new ServerCertificateProvider(new ServerCertificateStore(Path.Combine(dataProtectionDir, "server-certificate")));
            collection.AddSingleton(certificates);
            builder.WebHost.ConfigureKestrel(kestrel => kestrel.ConfigureHttpsDefaults(https =>
                SecureConnectionConfiguration.Apply(https, certificates)));
        }

        if (DashboardBinding.Resolve(networkSettings, explicitUrls, proxyUrl, proxyPort, ContainerGateway.IsContainer(), secureUrl) is { } dashboardUrls)
        {
            builder.WebHost.UseUrls(dashboardUrls);
        }

        // One answer to "is this request local?" and one list of Host names the Dashboard answers to.
        collection.AddSingleton(new IngressClassifier(
            proxyPort,
            dashboardConfig.LoadCore().Auth.TrustedLocalNetworks,
            networkSettings.Remote.TrustedProxies,
            networkSettings.Remote.TrustedProxyNetworks,
            ContainerGateway.Detect(),
            securePort));
        // Windows only: the one question that opens the Dashboard port to home (Private) networks. A no-op on every other system.
        if (OperatingSystem.IsWindows())
        {
            collection.AddSingleton<IFirewallCommandRunner, WindowsFirewallCommandRunner>();
        }
        else
        {
            collection.AddSingleton<IFirewallCommandRunner, NoFirewallCommandRunner>();
        }
        collection.AddSingleton<IHomeNetworkFirewall, HomeNetworkFirewall>();
        collection.AddSingleton(new HostAllowList(
            networkSettings,
            tailscaleUrl,
            Environment.MachineName));

        collection.Configure<ForwardedHeadersOptions>(options =>
        {
            ForwardedHeaderConfiguration.Configure(
                options,
                networkSettings.Remote,
                tailscaleUrl);
        });

        return new DashboardNetwork(configDir, dashboardConfig, networkSettings, proxyPort);
    }
}
