using System.Net;
using System.Net.Sockets;
using MediaEngine.Contracts.Settings;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Services.ServerCertificates;

namespace MediaEngine.Application.Networking;

public sealed class LoopbackSecureConnectionProbe : ISecureConnectionProbe
{
    public async Task<bool> AnswersWithAsync(int port, string expectedThumbprint, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token).ConfigureAwait(false);
            string? presented = null;
            await using var ssl = new System.Net.Security.SslStream(client.GetStream(), false, (_, certificate, _, _) =>
            {
                presented = certificate?.GetCertHashString();
                return true;
            });
            await ssl.AuthenticateAsClientAsync(new System.Net.Security.SslClientAuthenticationOptions
            {
                TargetHost = "localhost",
            }, timeout.Token).ConfigureAwait(false);
            return string.Equals(presented, expectedThumbprint, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is SocketException or IOException or System.Security.Authentication.AuthenticationException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            // Nothing (or nothing secure) is listening there yet; that is the answer, not a failure to report.
            return false;
        }
    }
}

public sealed class SocketLocalPortChecker : ILocalPortChecker
{
    public bool IsFree(int port)
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Any, port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch (SocketException)
        {
            // The port is taken: that is the answer.
            return false;
        }
    }
}

/// <summary>
/// The router door (built-in HTTPS and router door spec WP2): turns the secure connection on, asks the router to open the outside
/// port by itself, and tells the owner plainly what happened. It never opens anything unless the owner asks, warns about a shared
/// internet address before changing anything, and offers the next free port when one is taken.
/// </summary>
public sealed class RouterDoorService
{
    private const int RouterRefusalRetries = 3;
    private const string SharedAddressSummary = "Your internet provider shares one address between many homes, so a door in your router cannot work. Try Tailscale or a tunnel instead.";
    private static readonly TimeSpan ExpiringSoon = TimeSpan.FromDays(10);

    private readonly IConfigurationLoader _configuration;
    private readonly RouterPortMappingCoordinator _coordinator;
    private readonly NetworkStatusService _status;
    private readonly NetworkRuntimeState _runtime;
    private readonly INetworkTopologyService _topology;
    private readonly INetworkEnvironmentService _environment;
    private readonly ServerCertificateService _certificates;
    private readonly ServerCertificateStore _store;
    private readonly ICertificateSource _source;
    private readonly ISecureConnectionProbe _probe;
    private readonly ILocalPortChecker _ports;
    private readonly TimeProvider _time;

    public RouterDoorService(
        IConfigurationLoader configuration,
        RouterPortMappingCoordinator coordinator,
        NetworkStatusService status,
        NetworkRuntimeState runtime,
        INetworkTopologyService topology,
        INetworkEnvironmentService environment,
        ServerCertificateService certificates,
        ServerCertificateStore store,
        ICertificateSource source,
        ISecureConnectionProbe probe,
        ILocalPortChecker ports,
        TimeProvider time)
    {
        _configuration = configuration;
        _coordinator = coordinator;
        _status = status;
        _runtime = runtime;
        _topology = topology;
        _environment = environment;
        _certificates = certificates;
        _store = store;
        _source = source;
        _probe = probe;
        _ports = ports;
        _time = time;
    }

    /// <summary>Reads where the door stands without changing anything.</summary>
    public async Task<RouterDoorStatusDto> GetStatusAsync(CancellationToken ct)
    {
        var settings = _configuration.LoadNetwork();
        var runtimeStatus = _status.GetStatus();
        var certificate = _certificates.GetStatus();
        var dto = Base(settings, certificate);
        dto.SharedAddress = runtimeStatus.CgnatSuspected;

        if (!settings.Remote.BuiltInHttps)
        {
            // The door is off, so nothing of ours holds the default port: a taken port is another program's.
            var taken = !runtimeStatus.CgnatSuspected && _source.IsAvailable && !_ports.IsFree(OutsideDoor.DefaultPort);
            dto.NextFreePort = taken ? FindFreePort(settings, OutsideDoor.DefaultPort + 1) : null;
            dto.Situation = runtimeStatus.CgnatSuspected
                ? RouterDoorSituations.SharedAddress
                : taken ? RouterDoorSituations.PortInUse
                : _source.IsAvailable ? RouterDoorSituations.Closed : RouterDoorSituations.SecureUnavailable;
            dto.Summary = dto.Situation switch
            {
                RouterDoorSituations.PortInUse => $"Another program on this computer is already using port {OutsideDoor.DefaultPort}.",
                RouterDoorSituations.SharedAddress => SharedAddressSummary,
                RouterDoorSituations.SecureUnavailable => "The secure connection is not available yet.",
                _ => "The door is closed. Open it to reach Library from anywhere with a secure connection.",
            };
            dto.Steps = Steps(RouterDoorStepStatuses.Waiting, RouterDoorStepStatuses.Waiting, RouterDoorStepStatuses.Waiting, "", "", "");
            return dto;
        }

        var mapping = _runtime.RouterMapping;
        if (mapping is not { State: RouterMappingState.Active } && await RefusalAsync(ct).ConfigureAwait(false) is { } refusal)
        {
            return refusal;
        }

        var opened = mapping is { State: RouterMappingState.Active };
        var port = settings.Remote.EffectiveHttpsPort;
        var thumbprint = TryThumbprint();
        var answering = thumbprint is not null && await _probe.AnswersWithAsync(port, thumbprint, ct).ConfigureAwait(false);

        var routerStep = mapping switch
        {
            null => RouterDoorStepStatuses.Waiting,
            { State: RouterMappingState.Active or RouterMappingState.RouterRefused } => RouterDoorStepStatuses.Done,
            _ => RouterDoorStepStatuses.Failed,
        };
        var portStep = opened ? RouterDoorStepStatuses.Done : mapping is null ? RouterDoorStepStatuses.Waiting : RouterDoorStepStatuses.Failed;
        var secureStep = answering ? RouterDoorStepStatuses.Done : RouterDoorStepStatuses.Waiting;

        dto.Method = opened ? mapping!.Method : null;
        dto.RestartRequired = certificate.State is ServerCertificateState.Ready && !answering;
        dto.Steps = Steps(
            routerStep, portStep, secureStep,
            mapping?.Message ?? string.Empty,
            opened ? $"Library opened port {dto.Port} on your router." : mapping?.Message ?? string.Empty,
            answering ? "The secure connection is ready."
                : dto.RestartRequired ? "Restart Library to start the secure connection."
                : "Waiting for your secure address and certificate.");

        if (!opened)
        {
            dto.Situation = RouterDoorSituations.ManualNeeded;
            dto.Summary = mapping is null
                ? "Library has not asked your router yet."
                : "Your router would not open the door by itself. These steps open it by hand.";
            dto.Manual = ManualSteps(settings, dto.Port);
            return dto;
        }

        if (answering)
        {
            dto.Situation = RouterDoorSituations.SecureReady;
            dto.Summary = $"Library opened port {dto.Port} on your router. The secure connection is ready.";
        }
        else if (certificate.State is ServerCertificateState.Ready)
        {
            dto.Situation = RouterDoorSituations.RouterOpened;
            dto.Summary = $"Library opened port {dto.Port} on your router. Restart Library to start the secure connection.";
        }
        else
        {
            dto.Situation = _source.IsAvailable ? RouterDoorSituations.WaitingForCertificate : RouterDoorSituations.SecureUnavailable;
            dto.Summary = _source.IsAvailable
                ? $"Library opened port {dto.Port} on your router. Waiting for your secure address and certificate."
                : $"Library opened port {dto.Port} on your router. The secure connection is not available yet.";
        }

        return dto;
    }

    /// <summary>
    /// Opens the door because the owner asked: warns first about a shared address, picks a port that is free here, turns the
    /// secure connection on and asks the router to open the port, trying the next outside port if the router refuses.
    /// </summary>
    public async Task<RouterDoorStatusDto> OpenAsync(CancellationToken ct)
    {
        var settings = _configuration.LoadNetwork();
        if (await RefusalAsync(ct).ConfigureAwait(false) is { } refusal)
        {
            return refusal;
        }

        var preferred = settings.Remote.BuiltInHttps ? settings.Remote.EffectiveHttpsPort : OutsideDoor.DefaultPort;
        // Already on: it is our own secure connection holding the port, so keep it. Otherwise take the first port that is free.
        var port = settings.Remote.BuiltInHttps ? preferred : FindFreePort(settings, preferred);
        if (port is null)
        {
            var blocked = Base(settings, _certificates.GetStatus());
            blocked.Situation = RouterDoorSituations.PortInUse;
            blocked.Port = preferred;
            blocked.Summary = $"Another program on this computer is already using port {preferred}, and the next ports are taken too. Choose another port in Advanced.";
            blocked.Steps = Steps(RouterDoorStepStatuses.Waiting, RouterDoorStepStatuses.Waiting, RouterDoorStepStatuses.Waiting, "", "", "");
            return blocked;
        }

        return await TurnOnAsync(port.Value, ct).ConfigureAwait(false);
    }

    /// <summary>Moves the door to another port the owner chose (for example the one offered when the first was taken).</summary>
    public async Task<RouterDoorStatusDto> UsePortAsync(int port, CancellationToken ct)
    {
        if (await RefusalAsync(ct).ConfigureAwait(false) is { } refusal)
        {
            return refusal;
        }

        var settings = _configuration.LoadNetwork();
        if (port is < 1024 or > 65535 || port == settings.Local.Port || port == settings.Remote.ProxyPort || !_ports.IsFree(port))
        {
            return await GetStatusAsync(ct).ConfigureAwait(false);
        }

        return await TurnOnAsync(port, ct).ConfigureAwait(false);
    }

    /// <summary>Asks the router again ("Check again") and reads the result.</summary>
    public async Task<RouterDoorStatusDto> CheckAgainAsync(CancellationToken ct)
    {
        var settings = _configuration.LoadNetwork();
        if (settings.Remote.BuiltInHttps)
        {
            if (await RefusalAsync(ct).ConfigureAwait(false) is { } refusal)
            {
                return refusal;
            }

            await _coordinator.EnsureMappingAsync(ct).ConfigureAwait(false);
            await EnsureCertificateAsync(settings, ct).ConfigureAwait(false);
        }

        return await GetStatusAsync(ct).ConfigureAwait(false);
    }

    // Choosing a different port and rechecking an existing mapping can contact the router just like Open.
    private async Task<RouterDoorStatusDto?> RefusalAsync(CancellationToken ct)
    {
        var reason = await _coordinator.BuiltInHttpsRefusalAsync(ct).ConfigureAwait(false);
        if (reason is null)
        {
            return null;
        }

        var status = Base(_configuration.LoadNetwork(), _certificates.GetStatus());
        status.Situation = reason;
        status.SharedAddress = reason == RouterDoorSituations.SharedAddress;
        status.Summary = reason switch
        {
            RouterDoorSituations.SharedAddress => SharedAddressSummary,
            RouterDoorSituations.SecureUnavailable => UnavailableCertificateSource.Reason,
            _ => "Add a password or passkey to a server administrator’s sign-in before opening the router port.",
        };
        return status;
    }

    private async Task<RouterDoorStatusDto> TurnOnAsync(int port, CancellationToken ct)
    {
        var settings = _configuration.LoadNetwork();
        settings.Remote.BuiltInHttps = true;
        settings.Remote.HttpsPort = port;
        settings.Remote.ExternalPort = port;
        settings.Remote.ConnectionMode = NetworkConnectionModes.DirectOnly;
        settings.Remote.AutomaticRouterConfiguration = true;
        _configuration.SaveNetwork(settings);

        await EnsureCertificateAsync(settings, ct).ConfigureAwait(false);

        var result = await _coordinator.EnsureMappingAsync(ct).ConfigureAwait(false);
        for (var attempt = 0; attempt < RouterRefusalRetries && result.State == RouterMappingState.RouterRefused; attempt++)
        {
            // The router said no to this outside number (often because another device already uses it): try the next one.
            settings.Remote.ExternalPort = (settings.Remote.ExternalPort ?? port) + 1;
            _configuration.SaveNetwork(settings);
            result = await _coordinator.EnsureMappingAsync(ct).ConfigureAwait(false);
        }

        if (result.State != RouterMappingState.Active)
        {
            // Back to the first choice so the by-hand steps show the same number inside and out.
            settings.Remote.ExternalPort = port;
            _configuration.SaveNetwork(settings);
        }

        if (result.ReasonCode == RouterDoorSituations.SharedAddress)
        {
            // The router answered with an address that is not the home's own: take the door down again and say so.
            await TurnOffAsync(ct).ConfigureAwait(false);
            var warned = await GetStatusAsync(ct).ConfigureAwait(false);
            warned.Situation = RouterDoorSituations.SharedAddress;
            warned.SharedAddress = true;
            warned.Summary = SharedAddressSummary;
            return warned;
        }

        return await GetStatusAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Takes the door down: secure connection off, router mapping removed. Home use is not touched.</summary>
    public async Task TurnOffAsync(CancellationToken ct)
    {
        var settings = _configuration.LoadNetwork();
        settings.Remote.BuiltInHttps = false;
        settings.Remote.AutomaticRouterConfiguration = false;
        if (settings.Remote.ConnectionMode == NetworkConnectionModes.DirectOnly)
        {
            settings.Remote.ConnectionMode = NetworkConnectionModes.LocalOnly;
        }

        _configuration.SaveNetwork(settings);
        await _coordinator.EnsureMappingAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Asks for the certificate (or its renewal) now, when the secure connection is on. The renewal service calls this on its schedule;
    /// it changes nothing else and is safe to repeat.
    /// </summary>
    public async Task<ServerCertificateOutcome?> RenewCertificateAsync(CancellationToken ct)
    {
        var settings = _configuration.LoadNetwork();
        if (!settings.Remote.BuiltInHttps || !_source.IsAvailable)
        {
            return null;
        }

        var hostname = await _source.GetAssignedHostnameAsync(ct).ConfigureAwait(false) ?? CertificateHostname(settings) ?? _source.TestHostname;
        return hostname is null ? null : await _certificates.EnsureAsync(hostname, ct).ConfigureAwait(false);
    }

    private async Task EnsureCertificateAsync(NetworkSettings settings, CancellationToken ct)
    {
        var hostname = await _source.GetAssignedHostnameAsync(ct).ConfigureAwait(false) ?? CertificateHostname(settings) ?? _source.TestHostname;
        if (hostname is not null)
        {
            await _certificates.EnsureAsync(hostname, ct).ConfigureAwait(false);
        }
    }

    // Until Tuvima ID gives the server its own address (away connection spec), a development build uses the configured public name.
    private static string? CertificateHostname(NetworkSettings settings)
    {
        var configured = settings.Remote.PublicHostname;
        if (string.IsNullOrWhiteSpace(configured))
        {
            return null;
        }

        return Uri.TryCreate(configured.Contains("://", StringComparison.Ordinal) ? configured : "https://" + configured, UriKind.Absolute, out var uri)
            ? uri.Host
            : null;
    }

    private RouterDoorStatusDto Base(NetworkSettings settings, ServerCertificateStatus certificate)
    {
        var now = _time.GetUtcNow();
        return new RouterDoorStatusDto
        {
            Port = settings.Remote.BuiltInHttps ? settings.Remote.ExternalPort ?? settings.Remote.EffectiveHttpsPort : OutsideDoor.DefaultPort,
            SecureConnectionAvailable = _source.IsAvailable,
            CertificateState = certificate.State switch
            {
                ServerCertificateState.Pending => RouterDoorCertificateStates.Pending,
                ServerCertificateState.Ready => RouterDoorCertificateStates.Ready,
                ServerCertificateState.Expired => RouterDoorCertificateStates.Expired,
                _ => RouterDoorCertificateStates.None,
            },
            CertificateExpiresAt = certificate.NotAfter,
            CertificateExpiresSoon = certificate.State is ServerCertificateState.Ready && certificate.NotAfter is { } until && until - now <= ExpiringSoon,
        };
    }

    private static List<RouterDoorStepDto> Steps(string router, string port, string secure, string routerDetail, string portDetail, string secureDetail) =>
    [
        new() { Key = RouterDoorStepKeys.RouterAnswered, Status = router, Detail = routerDetail },
        new() { Key = RouterDoorStepKeys.PortOpened, Status = port, Detail = portDetail },
        new() { Key = RouterDoorStepKeys.SecureConnection, Status = secure, Detail = secureDetail },
    ];

    private RouterDoorManualStepsDto ManualSteps(NetworkSettings settings, int port)
    {
        var topology = _topology.GetSnapshot();
        var addresses = _environment.GetUsableAddresses(includeIpv6: false);
        var address = addresses.FirstOrDefault(candidate => string.Equals(candidate.InterfaceName, topology.InterfaceName, StringComparison.OrdinalIgnoreCase))?.Address
            ?? addresses.FirstOrDefault()?.Address;
        return new RouterDoorManualStepsDto
        {
            ComputerAddress = address,
            Port = port,
            RouterAddress = topology.GatewayAddress,
        };
    }

    private string? TryThumbprint()
    {
        try
        {
            return _store.LoadCurrent()?.Leaf.Thumbprint;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Security.Cryptography.CryptographicException)
        {
            // A certificate that cannot be read counts as "no certificate answering"; the provider reports the reason when it loads it.
            return null;
        }
    }

    private int? FindFreePort(NetworkSettings settings, int start)
    {
        for (var port = start; port < start + OutsideDoor.NextFreePortAttempts && port <= 65535; port++)
        {
            if (port == settings.Local.Port || port == settings.Remote.ProxyPort)
            {
                continue;
            }

            if (_ports.IsFree(port))
            {
                return port;
            }
        }

        return null;
    }
}
