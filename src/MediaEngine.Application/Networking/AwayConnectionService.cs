using MediaEngine.Contracts.Settings;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Services.ServerCertificates;

namespace MediaEngine.Application.Networking;

/// <summary>
/// The away-from-home connection by Tuvima address (away connection spec, section 4): after the door is open and the secure connection
/// answers, it tells Tuvima ID remote access is on, hands over a check word for Tuvima's outside check, and turns the answer into one plain
/// sentence. It only ever acts because the owner asked, and it never sends anything about what is in the library.
/// </summary>
public sealed class AwayConnectionService
{
    private static readonly TimeSpan ExpiringSoon = TimeSpan.FromDays(10);

    private readonly IConfigurationLoader _configuration;
    private readonly RouterDoorService _door;
    private readonly ITuvimaAddressService _address;
    private readonly ProbeTokenRegister _tokens;
    private readonly ServerCertificateService _certificates;
    private readonly TimeProvider _time;
    private readonly TimeSpan _pollGap;
    private readonly int _polls;

    public AwayConnectionService(
        IConfigurationLoader configuration,
        RouterDoorService door,
        ITuvimaAddressService address,
        ProbeTokenRegister tokens,
        ServerCertificateService certificates,
        TimeProvider time,
        TimeSpan? pollGap = null,
        int polls = 6)
    {
        _configuration = configuration;
        _door = door;
        _address = address;
        _tokens = tokens;
        _certificates = certificates;
        _time = time;
        _pollGap = pollGap ?? TimeSpan.FromSeconds(3);
        _polls = polls;
    }

    /// <summary>Reads where things stand. Asks Tuvima for the address (a read) but starts no check.</summary>
    public async Task<AwayConnectionStatusDto> GetStatusAsync(CancellationToken ct)
    {
        var settings = _configuration.LoadNetwork();
        if (!settings.Remote.BuiltInHttps)
        {
            return new AwayConnectionStatusDto { Situation = AwayConnectionSituations.Off, Summary = "Away access by Tuvima address is off." };
        }

        var read = await _address.GetAsync(ct).ConfigureAwait(false);
        return await ComposeAsync(read, ct).ConfigureAwait(false);
    }

    /// <summary>The owner pressed "Check again" (or the door just became ready): turns remote access on at Tuvima ID and asks for the outside check.</summary>
    public async Task<AwayConnectionStatusDto> CheckAsync(CancellationToken ct)
    {
        var settings = _configuration.LoadNetwork();
        if (!settings.Remote.BuiltInHttps)
        {
            return new AwayConnectionStatusDto { Situation = AwayConnectionSituations.Off, Summary = "Open the door first." };
        }

        var port = settings.Remote.ExternalPort ?? settings.Remote.EffectiveHttpsPort;
        var turnedOn = await _address.SetRemoteAccessAsync(true, port, ct).ConfigureAwait(false);
        if (!turnedOn.Succeeded)
        {
            return Failure(turnedOn);
        }

        var (token, probe) = await _address.RequestProbeTokenAsync(ct).ConfigureAwait(false);
        if (token is null)
        {
            return Failure(probe);
        }

        _tokens.Add(token);
        TuvimaAddressResult latest = probe;
        for (var attempt = 0; attempt < _polls; attempt++)
        {
            latest = await _address.GetAsync(ct).ConfigureAwait(false);
            if (latest.Address is { IsDirect: true } || !latest.Succeeded)
            {
                break;
            }

            if (_pollGap > TimeSpan.Zero)
            {
                await Task.Delay(_pollGap, _time, ct).ConfigureAwait(false);
            }
        }

        return await ComposeAsync(latest, ct).ConfigureAwait(false);
    }

    /// <summary>Tells Tuvima ID remote access is off, so it stops publishing the address. Best effort: home use is not touched.</summary>
    public Task<TuvimaAddressResult> TurnOffAsync(CancellationToken ct) => _address.SetRemoteAccessAsync(false, null, ct);

    private async Task<AwayConnectionStatusDto> ComposeAsync(TuvimaAddressResult read, CancellationToken ct)
    {
        if (!read.Succeeded)
        {
            return Failure(read);
        }

        var address = read.Address!;
        var dto = new AwayConnectionStatusDto { CheckedAt = address.CheckedAt };
        ApplyCertificate(dto, address);

        if (address.IsDirect && !string.IsNullOrWhiteSpace(address.PublicUrl))
        {
            dto.Situation = AwayConnectionSituations.Reachable;
            dto.Summary = "Reachable from anywhere";
            dto.PublicUrl = address.PublicUrl;
            dto.PlainAddressAllowed = true;
            return dto;
        }

        var door = await _door.GetStatusAsync(ct).ConfigureAwait(false);
        dto.Situation = AwayConnectionSituations.NotReachable;
        dto.Summary = "Not reachable from outside yet";
        (dto.Reason, dto.NextStep) = LikeliestReason(door);
        return dto;
    }

    private (string Reason, string NextStep) LikeliestReason(RouterDoorStatusDto door)
    {
        if (door.SharedAddress || door.Situation == RouterDoorSituations.SharedAddress)
        {
            return (AwayConnectionReasons.SharedAddress, "Your internet provider shares one address between homes, so a door cannot work. Try Tailscale or a tunnel instead.");
        }

        if (door.Situation == RouterDoorSituations.ManualNeeded)
        {
            return (AwayConnectionReasons.PortClosed, $"Forward port {door.Port} on your router to this computer, then press Check again.");
        }

        if (door.CertificateState != RouterDoorCertificateStates.Ready || door.RestartRequired)
        {
            return (AwayConnectionReasons.Certificate, door.RestartRequired
                ? "Restart Library so the secure connection can start, then press Check again."
                : "Wait for your secure certificate to finish, then press Check again.");
        }

        return (AwayConnectionReasons.Firewall, $"The router opened port {door.Port} but nothing answered from outside. Check that this computer's firewall allows Library on that port and that no second router sits in front of this one, then press Check again.");
    }

    private void ApplyCertificate(AwayConnectionStatusDto dto, TuvimaAddress address)
    {
        var status = _certificates.GetStatus();
        dto.CertificateExpiresAt = status.NotAfter ?? address.CertificateNotAfter;
        var now = _time.GetUtcNow();
        dto.CertificateState = status.State switch
        {
            ServerCertificateState.Expired => AwayCertificateStates.Expired,
            ServerCertificateState.Ready when status.NotAfter is { } until && until - now <= ExpiringSoon => AwayCertificateStates.ExpiresSoon,
            ServerCertificateState.Ready when status.RenewalDue(now) => AwayCertificateStates.Renews,
            ServerCertificateState.Ready => AwayCertificateStates.Ready,
            _ => AwayCertificateStates.None,
        };
    }

    private static AwayConnectionStatusDto Failure(TuvimaAddressResult result) => result.Outcome switch
    {
        TuvimaAddressOutcome.NotConfigured => new() { Situation = AwayConnectionSituations.ComingSoon, Summary = "Tuvima's address service is not available yet." },
        TuvimaAddressOutcome.NotLinked => new() { Situation = AwayConnectionSituations.NotLinked, Summary = "Link your Tuvima ID first." },
        TuvimaAddressOutcome.PlanRequired => new() { Situation = AwayConnectionSituations.PlanRequired, Summary = "Your Tuvima plan does not include the address. Renewing the plan brings back the same address." },
        _ => new() { Situation = AwayConnectionSituations.TuvimaOffline, Summary = "Tuvima's address service is not answering. Home use is unaffected." },
    };
}
