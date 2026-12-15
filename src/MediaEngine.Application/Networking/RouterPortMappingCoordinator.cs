using MediaEngine.Contracts.Settings;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.Networking;

public sealed class RouterPortMappingCoordinator : BackgroundService
{
    private readonly IConfigurationLoader _configuration;
    private readonly INetworkEnvironmentService _environment;
    private readonly INetworkTopologyService _topology;
    private readonly IReadOnlyList<IRouterPortMapper> _mappers;
    private readonly NetworkRuntimeState _runtime;
    private readonly ILogger<RouterPortMappingCoordinator> _logger;
    private readonly IOutsideAccessGate _outsideAccess;
    private readonly ICertificateSource _certificates;
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private RouterMappingRequest? _lastRequest;
    private string? _activeMethod;

    public RouterPortMappingCoordinator(
        IConfigurationLoader configuration,
        INetworkEnvironmentService environment,
        INetworkTopologyService topology,
        IEnumerable<IRouterPortMapper> mappers,
        NetworkRuntimeState runtime,
        ILogger<RouterPortMappingCoordinator> logger,
        IOutsideAccessGate outsideAccess,
        ICertificateSource certificates)
    {
        _configuration = configuration;
        _environment = environment;
        _topology = topology;
        _mappers = mappers.OrderBy(mapper => mapper.Priority).ToList();
        _runtime = runtime;
        _logger = logger;
        _outsideAccess = outsideAccess;
        _certificates = certificates;
    }

    // The guide checks before saving. Startup and periodic renewals must also check for changed conditions.
    internal async Task<string?> BuiltInHttpsRefusalAsync(CancellationToken ct)
    {
        if (NetworkStatusService.IsPrivateOrCarrierGradeAddress(_runtime.RouterMapping?.PublicAddress))
        {
            return RouterDoorSituations.SharedAddress;
        }
        if (!_certificates.IsAvailable)
        {
            return RouterDoorSituations.SecureUnavailable;
        }
        if (!await _outsideAccess.HasSecuredAdministratorAsync(ct).ConfigureAwait(false))
        {
            return RouterDoorSituations.AdministratorNeedsPassword;
        }

        return null;
    }

    public async Task<RouterMappingResult> EnsureMappingAsync(CancellationToken ct)
    {
        await _operationGate.WaitAsync(ct);
        try
        {
            var settings = _configuration.LoadNetwork();
            if (!settings.Remote.AutomaticRouterConfiguration
                || settings.Remote.ConnectionMode != MediaEngine.Domain.Configuration.NetworkConnectionModes.DirectOnly)
            {
                await RemoveActiveMappingAsync(ct);
                var inactive = new RouterMappingResult(RouterMappingState.NotAttempted, "None", "Automatic router configuration was not attempted because it is turned off.", ReasonCode: "disabled");
                _runtime.RecordRouterMapping(inactive);
                return inactive;
            }

            if (settings.Remote.BuiltInHttps && await BuiltInHttpsRefusalAsync(ct).ConfigureAwait(false) is { } reason)
            {
                await RemoveActiveMappingAsync(ct);
                var blocked = new RouterMappingResult(RouterMappingState.NotAttempted, "None",
                    "Check the requirements for built-in HTTPS in Remote access.",
                    PublicAddress: _runtime.RouterMapping?.PublicAddress, ReasonCode: reason);
                _runtime.RecordRouterMapping(blocked);
                return blocked;
            }

            var topology = _topology.GetSnapshot();
            if (!topology.SupportsRouterDiscovery)
            {
                await RemoveActiveMappingAsync(ct);
                var unsupported = new RouterMappingResult(
                    RouterMappingState.UnsupportedTopology,
                    "None",
                    topology.Detail,
                    ReasonCode: "docker-bridge");
                _runtime.RecordRouterMapping(unsupported);
                return unsupported;
            }

            var usableAddresses = _environment.GetUsableAddresses(includeIpv6: false);
            var internalAddress = usableAddresses
                .FirstOrDefault(address => string.Equals(address.InterfaceName, topology.InterfaceName, StringComparison.OrdinalIgnoreCase))
                ?.Address
                ?? usableAddresses.FirstOrDefault()?.Address;
            if (string.IsNullOrWhiteSpace(internalAddress))
            {
                var unavailable = new RouterMappingResult(RouterMappingState.UnsupportedTopology, "None", "Library could not find a usable local IPv4 address.", ReasonCode: "no-local-ipv4");
                _runtime.RecordRouterMapping(unavailable);
                return unavailable;
            }

            var request = new RouterMappingRequest(
                "Library Remote Access",
                internalAddress,
                // The built-in secure connection is what the door leads to: same number inside and out unless the owner chose otherwise.
                settings.Remote.BuiltInHttps ? settings.Remote.EffectiveHttpsPort : settings.Remote.TlsTerminationPort ?? settings.Local.Port,
                settings.Remote.ExternalPort ?? (settings.Remote.BuiltInHttps ? settings.Remote.EffectiveHttpsPort : 443),
                TimeSpan.FromHours(1));
            // Moving the door is a new mapping. Keep the original request until its lease has been released.
            if (settings.Remote.BuiltInHttps && _lastRequest is { } previous
                && previous.InternalAddress == request.InternalAddress
                && (previous.InternalPort != request.InternalPort || previous.ExternalPort != request.ExternalPort))
            {
                await RemoveActiveMappingAsync(ct);
            }

            RouterMappingResult? lastFailure = null;
            foreach (var mapper in _mappers)
            {
                var result = string.Equals(_activeMethod, mapper.Method, StringComparison.OrdinalIgnoreCase)
                    ? await mapper.TryRenewAsync(request, ct)
                    : await mapper.TryCreateAsync(request, ct);
                if (result.State == RouterMappingState.Active)
                {
                    _lastRequest = request;
                    _activeMethod = mapper.Method;
                    // Some routers only report their address after opening a mapping. Undo it even on startup.
                    if (settings.Remote.BuiltInHttps && NetworkStatusService.IsPrivateOrCarrierGradeAddress(result.PublicAddress))
                    {
                        await RemoveActiveMappingAsync(ct);
                        result = new RouterMappingResult(RouterMappingState.NotAttempted, mapper.Method,
                            "The router reported a shared internet address.",
                            PublicAddress: result.PublicAddress, ReasonCode: RouterDoorSituations.SharedAddress);
                    }
                    _runtime.RecordRouterMapping(result);
                    return result;
                }

                if (result.State is RouterMappingState.RouterRefused or RouterMappingState.Failed)
                {
                    lastFailure = result;
                }
            }

            var final = lastFailure ?? new RouterMappingResult(
                RouterMappingState.ProtocolUnavailable,
                "None",
                "Library could not configure your router automatically.");
            _runtime.RecordRouterMapping(final);
            return final;
        }
        finally
        {
            _operationGate.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await EnsureMappingAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Automatic router mapping reconciliation failed");
            }

            await Task.Delay(TimeSpan.FromMinutes(15), stoppingToken);
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await _operationGate.WaitAsync(cancellationToken);
        try
        {
            await RemoveActiveMappingAsync(cancellationToken);
        }
        finally
        {
            _operationGate.Release();
        }
        await base.StopAsync(cancellationToken);
    }

    private async Task RemoveActiveMappingAsync(CancellationToken ct)
    {
        if (_lastRequest is null || string.IsNullOrWhiteSpace(_activeMethod))
        {
            return;
        }

        var mapper = _mappers.FirstOrDefault(candidate => string.Equals(candidate.Method, _activeMethod, StringComparison.OrdinalIgnoreCase));
        if (mapper is not null)
        {
            await mapper.RemoveOwnedAsync(_lastRequest, ct);
        }

        _activeMethod = null;
        _lastRequest = null;
    }
}
