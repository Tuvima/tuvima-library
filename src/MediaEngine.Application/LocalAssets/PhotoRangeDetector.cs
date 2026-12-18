using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using MediaEngine.Contracts.LocalAssets;

namespace MediaEngine.Application.LocalAssets;

/// <summary>Bounded metadata-only inspection. Never infer HDR from extension, gamut, or depth.</summary>
internal static class PhotoRangeDetector
{
    private const int HeaderLimit = 2 * 1024 * 1024;
    private const int MapLimit = 16 * 1024 * 1024;
    internal const string HdrNamespace = "http://ns.adobe.com/hdr-gain-map/1.0/";
    internal const string ItemNamespace = "http://ns.google.com/photos/1.0/container/item/";
    internal const string XmpPrefix = "http://ns.adobe.com/xap/1.0/\0";
    internal sealed record GainMap(long Offset, int Length, IReadOnlyDictionary<string, float> Parameters);

    internal static PhotoRangeFacts Inspect(string path)
    {
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Inspect(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or InvalidDataException)
        {
            return new();
        }
    }

    internal static PhotoRangeFacts Inspect(Stream stream)
    {
        try
        {
            return InspectCore(stream);
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException or EndOfStreamException)
        {
            return new();
        }
    }

    private static PhotoRangeFacts InspectCore(Stream stream)
    {
        Span<byte> start = stackalloc byte[12];
        if (stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) != start.Length)
        {
            return new();
        }
        stream.Position = 0;
        if (start[0] == 0xff && start[1] == 0xd8)
        {
            return InspectJpeg(stream, out _);
        }
        if (start[4..8].SequenceEqual("ftyp"u8) && (start[8..].SequenceEqual("avif"u8)
            || start[8..].SequenceEqual("heic"u8) || start[8..].SequenceEqual("mif1"u8)))
        {
            return InspectContainer(stream);
        }
        return new();
    }

    internal static PhotoRangeFacts InspectJpeg(Stream stream, out GainMap? map)
    {
        map = null;
        if (!ReadHeader(stream, out var packet, out var auxiliary) || stream.Position >= stream.Length - 2)
        {
            return new();
        }
        var scanStart = stream.Position;
        stream.Position = stream.Length - 2;
        if (ReadWord(stream) != 0xffd9)
        {
            return new();
        }
        XNamespace hdr = HdrNamespace;
        XNamespace item = ItemNamespace;
        var attributes = packet?.Descendants().Attributes().ToArray() ?? [];
        var version = attributes.FirstOrDefault(a => a.Name == hdr + "Version");
        var semantic = attributes.FirstOrDefault(a => a.Name == item + "Semantic" && a.Value == "GainMap");
        if (version is null && semantic is null)
        {
            return auxiliary || attributes.Any(a => a.Name.Namespace == hdr) || packet?.Descendants().Any(e => e.Name.Namespace == hdr) == true
                ? new() : new("sdr", "jpeg");
        }

        // Require two distinct JPEG streams with matching XMP, never just a vendor HDR flag.
        if (version?.Value != "1.0" || semantic?.Parent is not { } entry
            || (string?)entry.Attribute(item + "Mime") != "image/jpeg"
            || !int.TryParse((string?)entry.Attribute(item + "Length"), CultureInfo.InvariantCulture, out var length)
            || length is < 32 or > MapLimit || stream.Length - length <= scanStart + 2)
        {
            return new();
        }
        var offset = stream.Length - length;
        stream.Position = offset - 2;
        if (ReadWord(stream) != 0xffd9 || !ReadHeader(stream, out var secondary, out _) || secondary is null
            || stream.Position >= stream.Length - 2)
        {
            return new();
        }

        // Only support scalar, SDR-base Adobe v1 maps. Reconstruct output XMP from numeric fields alone.
        var values = new Dictionary<string, float>(StringComparer.Ordinal);
        var metadata = secondary.Descendants().Attributes().Where(a => a.Name.Namespace == hdr).ToArray();
        if (secondary.Descendants().Any(e => e.Name.Namespace == hdr)
            || !metadata.Any(a => a.Name.LocalName == "Version" && a.Value == "1.0"))
        {
            return new();
        }
        foreach (var attribute in metadata)
        {
            var name = attribute.Name.LocalName;
            if (name == "Version" || (name == "BaseRenditionIsHDR" && attribute.Value == "False"))
            {
                continue;
            }
            if (name is not ("GainMapMin" or "GainMapMax" or "Gamma" or "OffsetSDR" or "OffsetHDR" or "HDRCapacityMin" or "HDRCapacityMax")
                || !float.TryParse(attribute.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                || !float.IsFinite(number) || number is < -32 or > 32 || !values.TryAdd(name, number))
            {
                return new();
            }
        }
        if (values.GetValueOrDefault("GainMapMax") <= values.GetValueOrDefault("GainMapMin")
            || values.GetValueOrDefault("HDRCapacityMax") <= values.GetValueOrDefault("HDRCapacityMin")
            || values.GetValueOrDefault("HDRCapacityMin") < 0 || values.GetValueOrDefault("Gamma", 1) <= 0
            || values.GetValueOrDefault("OffsetSDR") < 0 || values.GetValueOrDefault("OffsetHDR") < 0)
        {
            return new();
        }
        map = new(offset, length, values);
        return new("hdr", "jpeg", "ultra-hdr");
    }

    private static int ReadWord(Stream stream) => (stream.ReadByte() << 8) | stream.ReadByte();

    private static bool ReadHeader(Stream stream, out XDocument? xmp, out bool auxiliary)
    {
        auxiliary = false;
        xmp = null;
        var end = Math.Min(stream.Length, stream.Position + HeaderLimit);
        if (ReadWord(stream) != 0xffd8)
        {
            return false;
        }
        var frame = false;
        var prefix = Encoding.ASCII.GetBytes(XmpPrefix);
        for (var i = 0; i < 512 && stream.Position < end; i++)
        {
            var marker = ReadWord(stream);
            var length = ReadWord(stream) - 2;
            if (marker < 0xff01 || marker == 0xffff || length < 0 || stream.Position + length > end)
            {
                return false;
            }
            if (marker == 0xffda)
            {
                stream.Position += length;
                return frame && length >= 6;
            }
            if (marker is 0xffc0 or 0xffc1 or 0xffc2)
            {
                if (length < 9 || stream.ReadByte() != 8 || ReadWord(stream) <= 0 || ReadWord(stream) <= 0)
                {
                    return false;
                }
                length -= 5;
                frame = true;
            }
            if (marker is not (0xffe1 or 0xffe2))
            {
                stream.Position += length;
                continue;
            }
            var bytes = new byte[length];
            stream.ReadExactly(bytes);
            if (marker == 0xffe2)
            {
                auxiliary |= bytes.AsSpan().StartsWith("MPF\0"u8) || bytes.AsSpan().StartsWith("urn:iso:std:iso:ts:21496"u8);
                continue;
            }
            if (bytes.AsSpan().StartsWith(prefix))
            {
                if (xmp is not null)
                {
                    return false;
                }
                using var input = new MemoryStream(bytes, prefix.Length, length - prefix.Length, writable: false);
                using var xml = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                xmp = XDocument.Load(xml);
            }
        }
        return false;
    }

    // AVIF/HEIF: only trust nclx when ipma associates it with the primary item (pitm).
    private static PhotoRangeFacts InspectContainer(Stream stream)
    {
        Span<byte> header = stackalloc byte[8];
        for (var i = 0; i < 128 && stream.Position + header.Length <= stream.Length; i++)
        {
            stream.ReadExactly(header);
            var size = BinaryPrimitives.ReadUInt32BigEndian(header);
            if (size < 8 || size - 8 > stream.Length - stream.Position)
            {
                break;
            }
            if (header[4..].SequenceEqual("meta"u8) && size is > 12 and <= HeaderLimit)
            {
                var bytes = new byte[size - 8];
                stream.ReadExactly(bytes);
                return InspectProperties(bytes.AsSpan(4));
            }
            stream.Position += size - 8;
        }
        return new();
    }

    private static PhotoRangeFacts InspectProperties(ReadOnlySpan<byte> metadata)
    {
        var pitm = Box(metadata, "pitm"u8);
        var iprp = Box(metadata, "iprp"u8);
        var properties = Box(iprp, "ipco"u8);
        var associations = Box(iprp, "ipma"u8);
        if (pitm.Length < 6 || pitm[0] != 0 || associations.Length < 8 || associations[0] != 0
            || properties.IndexOf("auxC"u8) >= 0 || metadata.IndexOf("tmap"u8) >= 0)
        {
            return new();
        }
        var primary = BinaryPrimitives.ReadUInt16BigEndian(pitm[4..]);
        var wide = (associations[3] & 1) != 0;
        var count = BinaryPrimitives.ReadUInt32BigEndian(associations[4..]);
        associations = associations[8..];
        for (var i = 0; i < count && associations.Length >= 3; i++)
        {
            var id = BinaryPrimitives.ReadUInt16BigEndian(associations);
            var length = associations[2] * (wide ? 2 : 1);
            associations = associations[3..];
            if (length > associations.Length)
            {
                break;
            }
            if (id == primary)
            {
                return ReadTransfer(properties, associations[..length], wide);
            }
            associations = associations[length..];
        }
        return new();
    }

    private static PhotoRangeFacts ReadTransfer(ReadOnlySpan<byte> properties, ReadOnlySpan<byte> indices, bool wide)
    {
        var transfer = 0;
        for (var index = 1; properties.Length >= 8 && index <= 32767; index++)
        {
            var size = BinaryPrimitives.ReadInt32BigEndian(properties);
            if (size < 8 || size > properties.Length)
            {
                return new();
            }
            if (size >= 19 && properties[4..12].SequenceEqual("colrnclx"u8))
            {
                for (var i = 0; i < indices.Length; i += wide ? 2 : 1)
                {
                    var associated = wide ? BinaryPrimitives.ReadUInt16BigEndian(indices[i..]) & 0x7fff : indices[i] & 0x7f;
                    if (index == associated)
                    {
                        if (transfer != 0)
                        {
                            return new();
                        }
                        transfer = BinaryPrimitives.ReadUInt16BigEndian(properties[14..]);
                    }
                }
            }
            properties = properties[size..];
        }
        return transfer switch
        {
            16 => new("hdr", "pq"),
            18 => new("hdr", "hlg"),
            1 or 6 or 13 or 14 or 15 => new("sdr", $"cicp-{transfer}"),
            _ => new(),
        };
    }

    private static ReadOnlySpan<byte> Box(ReadOnlySpan<byte> data, ReadOnlySpan<byte> kind)
    {
        while (data.Length >= 8)
        {
            var size = BinaryPrimitives.ReadInt32BigEndian(data);
            if (size < 8 || size > data.Length)
            {
                break;
            }
            if (data[4..8].SequenceEqual(kind))
            {
                return data[8..size];
            }
            data = data[size..];
        }
        return default;
    }
}
