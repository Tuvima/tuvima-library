using System.Text.Json;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Domain.Contracts;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>What the devices Library knows about report they can play (the read side of "plays on every device Library knows about").</summary>
public interface IKnownDevicePlayback
{
    /// <summary>The abilities every active device last reported.</summary>
    Task<IReadOnlyList<ClientCapabilitiesDto>> ListAsync(CancellationToken ct);
}

/// <summary>Reads each active paired device's last reported abilities (the same report the Devices page and playback use).</summary>
public sealed class KnownDevicePlayback(IClientAuthorizationRepository devices, ILogger<KnownDevicePlayback> logger) : IKnownDevicePlayback
{
    public async Task<IReadOnlyList<ClientCapabilitiesDto>> ListAsync(CancellationToken ct)
    {
        var result = new List<ClientCapabilitiesDto>();
        foreach (var device in await devices.GetActiveDevicesAsync(null, ct).ConfigureAwait(false))
        {
            try
            {
                if (JsonSerializer.Deserialize<ClientCapabilitiesDto>(device.CapabilitiesJson) is { } capabilities)
                {
                    result.Add(capabilities);
                }
            }
            catch (JsonException ex)
            {
                // A device whose stored report cannot be read is left out, the same as a device that has not reported.
                logger.LogWarning(ex, "The reported abilities of device {DeviceId} could not be read", device.Id);
            }
        }

        return result;
    }
}
