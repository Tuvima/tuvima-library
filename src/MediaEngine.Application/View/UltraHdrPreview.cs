using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using MediaEngine.Application.Faces;
using MediaEngine.Application.LocalAssets;
using SkiaSharp;

namespace MediaEngine.Application.View;

/// <summary>
/// Experimental Adobe v1 Ultra HDR writer for sRGB bases. Both JPEGs are regenerated,
/// even when small. Only numeric gain parameters cross the privacy boundary.
/// </summary>
internal static class UltraHdrPreview
{
    internal static bool Enabled => Environment.GetEnvironmentVariable("TUVIMA_VIEW_HDR_PREVIEWS") == "1";

    internal static byte[]? Render(string path, int edge, CancellationToken ct)
    {
        using var input = File.OpenRead(path);
        if (input.Length > 128 * 1024 * 1024)
        {
            return null;
        }
        PhotoRangeDetector.InspectJpeg(input, out var map);
        if (map is null)
        {
            return null;
        }
        input.Position = map.Offset;
        var bytes = new byte[map.Length];
        input.ReadExactly(bytes);
        using var primary = SKCodec.Create(path);
        using var secondary = SKCodec.Create(new MemoryStream(bytes, writable: false));
        if (primary is null || secondary is null || primary.Info.ColorSpace is { IsSrgb: false }
            || secondary.EncodedOrigin != SKEncodedOrigin.TopLeft
            || secondary.Info.Width > primary.Info.Width || secondary.Info.Height > primary.Info.Height
            || Math.Abs((double)primary.Info.Width * secondary.Info.Height - (double)secondary.Info.Width * primary.Info.Height)
                > Math.Max(primary.Info.Width, primary.Info.Height))
        {
            return null;
        }
        ct.ThrowIfCancellationRequested();
        var basis = Resize(primary, primary.EncodedOrigin, edge);
        ct.ThrowIfCancellationRequested();
        var gain = Resize(secondary, primary.EncodedOrigin, edge);
        ct.ThrowIfCancellationRequested();
        return basis is null || gain is null ? null : Compose(basis, gain, map.Parameters);
    }

    private static byte[]? Resize(SKCodec codec, SKEncodedOrigin origin, int edge)
    {
        var longest = Math.Max(codec.Info.Width, codec.Info.Height);
        if (longest is <= 0 or > 32768 || (long)codec.Info.Width * codec.Info.Height > 100_000_000)
        {
            return null;
        }
        var size = codec.GetScaledDimensions(Math.Min(1f, (float)edge / longest));
        if (size.Width <= 0 || size.Height <= 0 || (long)size.Width * size.Height > 12_000_000)
        {
            return null;
        }
        var info = new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using var bitmap = new SKBitmap(info);
        if (codec.GetPixels(info, bitmap.GetPixels()) != SKCodecResult.Success)
        {
            return null;
        }
        using var upright = OrientedImage.Orient(bitmap, origin);
        var scale = Math.Min(1d, (double)edge / Math.Max(upright.Width, upright.Height));
        using var resized = upright.Resize(new SKImageInfo(
            Math.Max(1, (int)Math.Round(upright.Width * scale)),
            Math.Max(1, (int)Math.Round(upright.Height * scale))), new SKSamplingOptions(SKFilterMode.Linear));
        if (resized is null)
        {
            return null;
        }
        using var image = SKImage.FromBitmap(resized);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 92);
        return data?.ToArray();
    }

    internal static byte[] Compose(byte[] basis, byte[] gain, IReadOnlyDictionary<string, float> parameters)
    {
        const string container = "http://ns.google.com/photos/1.0/container/";
        var numeric = string.Join(' ', parameters.Select(pair => $"hdrgm:{pair.Key}=\"{pair.Value.ToString("R", CultureInfo.InvariantCulture)}\""));
        var secondary = Xmp($"<rdf:Description rdf:about=\"\" hdrgm:Version=\"1.0\" hdrgm:BaseRenditionIsHDR=\"False\" {numeric}/>");
        var gainLength = gain.Length + secondary.Length;
        var primary = Xmp($"""
            <rdf:Description rdf:about="" hdrgm:Version="1.0" xmlns:Container="{container}" xmlns:Item="{PhotoRangeDetector.ItemNamespace}">
              <Container:Directory><rdf:Seq>
                <rdf:li rdf:parseType="Resource"><Container:Item Item:Semantic="Primary" Item:Mime="image/jpeg"/></rdf:li>
                <rdf:li rdf:parseType="Resource"><Container:Item Item:Semantic="GainMap" Item:Mime="image/jpeg" Item:Length="{gainLength}"/></rdf:li>
              </rdf:Seq></Container:Directory>
            </rdf:Description>
            """);
        // Big-endian MP Index IFD. Pointers are relative to the TIFF endian field, after APP2 + MPF.
        byte[] mpf = Convert.FromHexString(
            "FFE200584D5046004D4D002A000000080003" +
            "B00000070000000430313030" +
            "B00100040000000100000002" +
            "B00200070000002000000032" +
            "00000000" +
            "00030000000000000000000000000000" +
            "00000000000000000000000000000000");
        var primaryLength = basis.Length + primary.Length + mpf.Length;
        BinaryPrimitives.WriteInt32BigEndian(mpf.AsSpan(62), primaryLength);
        BinaryPrimitives.WriteInt32BigEndian(mpf.AsSpan(78), gainLength);
        BinaryPrimitives.WriteInt32BigEndian(mpf.AsSpan(82), primaryLength - (2 + primary.Length + 8));

        using var output = new MemoryStream(primaryLength + gainLength);
        output.Write(basis.AsSpan(0, 2));
        output.Write(primary);
        output.Write(mpf);
        output.Write(basis.AsSpan(2));
        output.Write(gain.AsSpan(0, 2));
        output.Write(secondary);
        output.Write(gain.AsSpan(2));
        return output.ToArray();
    }

    private static byte[] Xmp(string description)
    {
        var xml = $"""
            {PhotoRangeDetector.XmpPrefix}<x:xmpmeta xmlns:x="adobe:ns:meta/">
              <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#" xmlns:hdrgm="{PhotoRangeDetector.HdrNamespace}">
                {description}
              </rdf:RDF>
            </x:xmpmeta>
            """;
        var result = new byte[4 + Encoding.UTF8.GetByteCount(xml)];
        result[0] = 0xff;
        result[1] = 0xe1;
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(2), checked((ushort)(result.Length - 2)));
        Encoding.UTF8.GetBytes(xml, result.AsSpan(4));
        return result;
    }
}
