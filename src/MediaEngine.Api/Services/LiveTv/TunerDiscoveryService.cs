using System.Net;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.LiveTv;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Api.Services.LiveTv;

/// <summary>A tuner found on the home network and not yet confirmed by a person.</summary>
internal sealed record DiscoveredTuner(TunerDeviceInfo Device, bool AlreadyAdded);

internal sealed record TunerDiscoveryResult(IReadOnlyList<DiscoveredTuner> Tuners, string? Note);

/// <summary>
/// Finds network tuners on the home network and asks each who it is (spec live-tv-and-dvr D2: discovery is automatic, the person confirms,
/// and nothing goes outside the home network). Nothing is saved until <see cref="LiveTvSourceService"/> adds a confirmed tuner.
/// </summary>
internal sealed class TunerDiscoveryService(
    ITunerDiscoveryTransport transport,
    HdHomeRunClient client,
    LiveTvSourceRepository sources,
    IConfigurationLoader configuration,
    ILogger<TunerDiscoveryService> logger)
{
    private const int MaxTuners = 16;

    /// <summary>Scans the home network, or asks one typed address when <paramref name="address"/> is given.</summary>
    public async Task<TunerDiscoveryResult> DiscoverAsync(string? address, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(address))
        {
            if (!LocalNetworkAddress.TryNormalizeTunerAddress(address, out var uri, out var problem))
            {
                return new TunerDiscoveryResult([], problem);
            }

            try
            {
                var device = await client.GetDeviceAsync(uri!, ct).ConfigureAwait(false);
                return new TunerDiscoveryResult([await MarkAsync(device, ct).ConfigureAwait(false)], null);
            }
            catch (LiveTvSourceException ex)
            {
                return new TunerDiscoveryResult([], ex.Message);
            }
        }

        var timeout = TimeSpan.FromMilliseconds(Math.Clamp(configuration.LoadLiveTv().DiscoveryTimeoutMs, 250, 15_000));
        var answers = await transport.BroadcastAsync(HdHomeRunProtocol.BuildDiscoverRequest(), timeout, ct).ConfigureAwait(false);
        var found = new Dictionary<string, HdHomeRunAnnouncement>(StringComparer.OrdinalIgnoreCase);
        foreach (var (from, data) in answers)
        {
            // Only a box on the home network is believed, whatever the message claims.
            if (LocalNetworkAddress.IsLocal(from) && HdHomeRunProtocol.TryParseReply(data, from, out var announcement) && announcement is not null)
            {
                found.TryAdd(announcement.DeviceId, announcement);
            }
        }

        var tuners = new List<DiscoveredTuner>();
        foreach (var announcement in found.Values.Take(MaxTuners))
        {
            var baseAddress = AddressOf(announcement);
            if (baseAddress is null)
            {
                continue;
            }

            try
            {
                tuners.Add(await MarkAsync(await client.GetDeviceAsync(baseAddress, ct).ConfigureAwait(false), ct).ConfigureAwait(false));
            }
            catch (LiveTvSourceException ex)
            {
                // A box that answered the scan but not its web page is left out; the scan goes on.
                logger.LogInformation("A network tuner (id {DeviceId}) answered the scan but could not be read: {Reason}", announcement.DeviceId, ex.Message);
            }
        }

        return new TunerDiscoveryResult(
            tuners,
            tuners.Count == 0 ? "No network tuner was found. Check that the box is switched on and on the same network, or type its address." : null);
    }

    private static Uri? AddressOf(HdHomeRunAnnouncement announcement)
    {
        if (announcement.BaseUrl is not null
            && LocalNetworkAddress.TryNormalizeTunerAddress(announcement.BaseUrl, out var advertised, out _)
            && IPAddress.TryParse(advertised!.Host, out var host)
            && host.Equals(announcement.From))
        {
            return advertised;
        }

        // The box's own advertised address is only used when it is the box that sent the answer; otherwise the sender's address is.
        return new Uri($"http://{(announcement.From.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? $"[{announcement.From}]" : announcement.From.ToString())}");
    }

    private async Task<DiscoveredTuner> MarkAsync(TunerDeviceInfo device, CancellationToken ct) =>
        new(device, await sources.FindByDeviceIdAsync(device.DeviceId, ct).ConfigureAwait(false) is not null);
}
