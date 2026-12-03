using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Api.Services.LiveTv;

/// <summary>What a network tuner said about itself when asked who is there.</summary>
internal sealed record HdHomeRunAnnouncement(string DeviceId, int? TunerCount, string? BaseUrl, IPAddress From);

/// <summary>
/// The HDHomeRun discovery message: a broadcast on the home network that every such box answers (UDP port 65001). A frame is a 16-bit type and
/// a 16-bit payload length (big endian), tagged values, and a CRC-32 of everything before it (little endian). Nothing leaves the home network.
/// </summary>
internal static class HdHomeRunProtocol
{
    public const int DiscoveryPort = 65001;

    private const ushort DiscoverRequest = 0x0002;
    private const ushort DiscoverReply = 0x0003;
    private const byte TagDeviceType = 0x01;
    private const byte TagDeviceId = 0x02;
    private const byte TagTunerCount = 0x10;
    private const byte TagBaseUrl = 0x2A;
    private const uint DeviceTypeTuner = 0x00000001;
    private const uint Wildcard = 0xFFFFFFFF;

    public static byte[] BuildDiscoverRequest()
    {
        var payload = new List<byte>();
        AddTag(payload, TagDeviceType, UInt32Bytes(DeviceTypeTuner));
        AddTag(payload, TagDeviceId, UInt32Bytes(Wildcard));
        return Frame(DiscoverRequest, payload);
    }

    /// <summary>Builds a reply the way a box does. Used by the tests' fake tuner.</summary>
    public static byte[] BuildReply(uint deviceId, int tunerCount, string? baseUrl)
    {
        var payload = new List<byte>();
        AddTag(payload, TagDeviceType, UInt32Bytes(DeviceTypeTuner));
        AddTag(payload, TagDeviceId, UInt32Bytes(deviceId));
        AddTag(payload, TagTunerCount, [(byte)tunerCount]);
        if (baseUrl is not null)
        {
            AddTag(payload, TagBaseUrl, Encoding.ASCII.GetBytes(baseUrl));
        }

        return Frame(DiscoverReply, payload);
    }

    public static bool TryParseReply(ReadOnlySpan<byte> data, IPAddress from, out HdHomeRunAnnouncement? announcement)
    {
        announcement = null;
        if (data.Length < 8)
        {
            return false;
        }

        var type = BinaryPrimitives.ReadUInt16BigEndian(data);
        var length = BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
        if (type != DiscoverReply || data.Length < 4 + length + 4)
        {
            return false;
        }

        var crc = BinaryPrimitives.ReadUInt32LittleEndian(data[(4 + length)..]);
        if (crc != Crc32(data[..(4 + length)]))
        {
            return false;
        }

        uint? deviceType = null;
        uint? deviceId = null;
        int? tuners = null;
        string? baseUrl = null;
        var payload = data.Slice(4, length);
        var position = 0;
        while (position + 2 <= payload.Length)
        {
            var tag = payload[position++];
            int valueLength = payload[position++];
            if ((valueLength & 0x80) != 0)
            {
                if (position >= payload.Length)
                {
                    return false;
                }

                valueLength = (valueLength & 0x7F) | (payload[position++] << 7);
            }

            if (position + valueLength > payload.Length)
            {
                return false;
            }

            var value = payload.Slice(position, valueLength);
            position += valueLength;
            switch (tag)
            {
                case TagDeviceType when value.Length == 4:
                    deviceType = BinaryPrimitives.ReadUInt32BigEndian(value);
                    break;
                case TagDeviceId when value.Length == 4:
                    deviceId = BinaryPrimitives.ReadUInt32BigEndian(value);
                    break;
                case TagTunerCount when value.Length == 1:
                    tuners = value[0];
                    break;
                case TagBaseUrl:
                    baseUrl = Encoding.ASCII.GetString(value);
                    break;
            }
        }

        if (deviceType != DeviceTypeTuner || deviceId is null)
        {
            return false;
        }

        announcement = new HdHomeRunAnnouncement(deviceId.Value.ToString("X8", System.Globalization.CultureInfo.InvariantCulture), tuners, baseUrl, from);
        return true;
    }

    private static byte[] Frame(ushort type, List<byte> payload)
    {
        var frame = new byte[4 + payload.Count + 4];
        BinaryPrimitives.WriteUInt16BigEndian(frame, type);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(2), (ushort)payload.Count);
        payload.CopyTo(frame, 4);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(4 + payload.Count), Crc32(frame.AsSpan(0, 4 + payload.Count)));
        return frame;
    }

    private static void AddTag(List<byte> payload, byte tag, byte[] value)
    {
        payload.Add(tag);
        if (value.Length <= 127)
        {
            payload.Add((byte)value.Length);
        }
        else
        {
            payload.Add((byte)((value.Length & 0x7F) | 0x80));
            payload.Add((byte)(value.Length >> 7));
        }

        payload.AddRange(value);
    }

    private static byte[] UInt32Bytes(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static readonly uint[] CrcTable = BuildCrcTable();

    internal static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return crc ^ 0xFFFFFFFFu;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var value = i;
            for (var bit = 0; bit < 8; bit++)
            {
                value = (value & 1) != 0 ? 0xEDB88320u ^ (value >> 1) : value >> 1;
            }

            table[i] = value;
        }

        return table;
    }
}

/// <summary>Sends the discovery message on the home network and collects the answers. A seam so the tests use a fake tuner.</summary>
internal interface ITunerDiscoveryTransport
{
    Task<IReadOnlyList<(IPAddress From, byte[] Data)>> BroadcastAsync(byte[] request, TimeSpan listenFor, CancellationToken ct);
}

internal sealed class UdpTunerDiscoveryTransport(ILogger<UdpTunerDiscoveryTransport> logger) : ITunerDiscoveryTransport
{
    public async Task<IReadOnlyList<(IPAddress From, byte[] Data)>> BroadcastAsync(byte[] request, TimeSpan listenFor, CancellationToken ct)
    {
        var answers = new List<(IPAddress, byte[])>();
        try
        {
            using var client = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
            foreach (var target in BroadcastTargets())
            {
                try
                {
                    await client.SendAsync(request, request.Length, new IPEndPoint(target, HdHomeRunProtocol.DiscoveryPort)).ConfigureAwait(false);
                }
                catch (SocketException ex)
                {
                    logger.LogDebug("Live TV discovery could not send on one network ({Code}).", ex.SocketErrorCode);
                }
            }

            using var window = CancellationTokenSource.CreateLinkedTokenSource(ct);
            window.CancelAfter(listenFor);
            try
            {
                while (true)
                {
                    var received = await client.ReceiveAsync(window.Token).ConfigureAwait(false);
                    answers.Add((received.RemoteEndPoint.Address, received.Buffer));
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // The listening window ended: whatever answered in time is the answer.
            }
        }
        catch (SocketException ex)
        {
            logger.LogWarning("Live TV discovery could not use the network ({Code}).", ex.SocketErrorCode);
        }

        return answers;
    }

    private static IEnumerable<IPAddress> BroadcastTargets()
    {
        var targets = new HashSet<IPAddress> { IPAddress.Broadcast };
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.SupportsMulticast))
        {
            foreach (var unicast in nic.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && a.IPv4Mask is not null))
            {
                var address = unicast.Address.GetAddressBytes();
                var mask = unicast.IPv4Mask.GetAddressBytes();
                var directed = new byte[4];
                for (var i = 0; i < 4; i++)
                {
                    directed[i] = (byte)(address[i] | ~mask[i]);
                }

                targets.Add(new IPAddress(directed));
            }
        }

        return targets;
    }
}
