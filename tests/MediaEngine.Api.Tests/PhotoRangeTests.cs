using System.Buffers.Binary;
using System.Text;
using MediaEngine.Application.LocalAssets;
using MediaEngine.Application.View;
using MediaEngine.Domain.Services;
using MediaEngine.Storage.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;

namespace MediaEngine.Api.Tests;

public sealed class PhotoRangeTests
{
    // Self-generated 32px red samples. All three are BT.2020 10-bit, only transfer characteristics differ.
    // ffmpeg -f lavfi -i color=red:size=32x32 -vf setparams=color_primaries=bt2020:color_trc=TRC:colorspace=bt2020nc,format=yuv420p10le
    //   -frames:v 1 -c:v libaom-av1 -threads 1 -color_primaries bt2020 -color_trc TRC -colorspace bt2020nc TRC.avif
    private const string Pq = "AAAAIGZ0eXBhdmlmAAAAAGF2aWZtaWYxbWlhZk1BMUIAAAD5bWV0YQAAAAAAAAAvaGRscgAAAAAAAAAAcGljdAAAAAAAAAAAAAAAAFBpY3R1cmVIYW5kbGVyAAAAAA5waXRtAAAAAAABAAAAHmlsb2MAAAAARAAAAQABAAAAAQAAASEAAAAlAAAAKGlpbmYAAAAAAAEAAAAaaW5mZQIAAAAAAQAAYXYwMUNvbG9yAAAAAGppcHJwAAAAS2lwY28AAAAUaXNwZQAAAAAAAAAgAAAAIAAAABBwaXhpAAAAAAMKCgoAAAAMYXYxQ4EATAAAAAATY29scm5jbHgACQAQAAkAAAAAF2lwbWEAAAAAAAAAAQABBAECgwQAAAAtbWRhdAoNAAAAAif+f/zoSIBIIDIUEADAAAACgAAAAuXXO98WvcwYXMg=";
    private const string Hlg = "AAAAIGZ0eXBhdmlmAAAAAGF2aWZtaWYxbWlhZk1BMUIAAAD5bWV0YQAAAAAAAAAvaGRscgAAAAAAAAAAcGljdAAAAAAAAAAAAAAAAFBpY3R1cmVIYW5kbGVyAAAAAA5waXRtAAAAAAABAAAAHmlsb2MAAAAARAAAAQABAAAAAQAAASEAAAAlAAAAKGlpbmYAAAAAAAEAAAAaaW5mZQIAAAAAAQAAYXYwMUNvbG9yAAAAAGppcHJwAAAAS2lwY28AAAAUaXNwZQAAAAAAAAAgAAAAIAAAABBwaXhpAAAAAAMKCgoAAAAMYXYxQ4EATAAAAAATY29scm5jbHgACQASAAkAAAAAF2lwbWEAAAAAAAAAAQABBAECgwQAAAAtbWRhdAoNAAAAAif+f/zoSJBIIDIUEADAAAACgAAAAuXXO98WvcwYXMg=";
    private const string Sdr = "AAAAIGZ0eXBhdmlmAAAAAGF2aWZtaWYxbWlhZk1BMUIAAAD5bWV0YQAAAAAAAAAvaGRscgAAAAAAAAAAcGljdAAAAAAAAAAAAAAAAFBpY3R1cmVIYW5kbGVyAAAAAA5waXRtAAAAAAABAAAAHmlsb2MAAAAARAAAAQABAAAAAQAAASEAAAAlAAAAKGlpbmYAAAAAAAEAAAAaaW5mZQIAAAAAAQAAYXYwMUNvbG9yAAAAAGppcHJwAAAAS2lwY28AAAAUaXNwZQAAAAAAAAAgAAAAIAAAABBwaXhpAAAAAAMKCgoAAAAMYXYxQ4EATAAAAAATY29scm5jbHgACQANAAkAAAAAF2lwbWEAAAAAAAAAAQABBAECgwQAAAAtbWRhdAoNAAAAAif+f/zoSGhIIDIUEADAAAACgAAAAuXXO98WvcwYXMg=";

    [Theory]
    [InlineData(Pq, "hdr", "pq")]
    [InlineData(Hlg, "hdr", "hlg")]
    [InlineData(Sdr, "sdr", "cicp-13")]
    public void ReadsThePrimaryImageTransferWithoutInferringFromGamut(string fixture, string range, string encoding)
    {
        var bytes = Convert.FromBase64String(fixture);
        var facts = PhotoRangeDetector.Inspect(new MemoryStream(bytes));
        Assert.Equal(range, facts.DynamicRange);
        Assert.Equal(encoding, facts.Encoding);

        // Leave the colr property in place but disassociate it from the primary image.
        bytes[bytes.AsSpan().IndexOf("ipma"u8) + 18] = 0;
        Assert.Null(PhotoRangeDetector.Inspect(new MemoryStream(bytes)).DynamicRange);
    }

    [Fact]
    public void InvalidOrMissingGainMapIsUnknownAndRawIsNotInferred()
    {
        var bytes = Sample();
        Assert.Equal("hdr", PhotoRangeDetector.Inspect(new MemoryStream(bytes)).DynamicRange);
        bytes[bytes.AsSpan().LastIndexOf("hdrgm:Version"u8)] = (byte)'z';
        Assert.Null(PhotoRangeDetector.Inspect(new MemoryStream(bytes)).DynamicRange);
        Assert.Null(PhotoRangeDetector.Inspect(new MemoryStream(bytes[..^4])).DynamicRange);
        Assert.Null(PhotoRangeDetector.Inspect(new MemoryStream("II*\0unsupported raw"u8.ToArray())).DynamicRange);
        Assert.Equal("sdr", PhotoRangeDetector.Inspect(new MemoryStream(Jpeg(32, 32, SKColors.White))).DynamicRange);
    }

    [Theory]
    [InlineData(1280)]
    [InlineData(2048)]
    public async Task ViewerStripsPrivateMetadataAndKeepsTheGainMapSeparateFromSdr(int edge)
    {
        var root = Path.Combine(Path.GetTempPath(), $"view-range-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "photo.jpg");
            var original = Sample();
            await File.WriteAllBytesAsync(path, original);
            var preview = UltraHdrPreview.Render(path, edge, CancellationToken.None);
            Assert.NotNull(preview);
            Assert.DoesNotContain("personal-comment", Encoding.ASCII.GetString(preview), StringComparison.Ordinal);
            var facts = PhotoRangeDetector.InspectJpeg(new MemoryStream(preview), out var map);
            Assert.Equal("ultra-hdr", facts.GainMapType);
            Assert.NotNull(map);
            Assert.Equal(3f, map.Parameters["GainMapMax"]);
            // Check the MP index independently of the XMP directory used for detection.
            var tiff = preview.AsSpan().IndexOf("MPF\0"u8) + 4;
            var offset = tiff + BinaryPrimitives.ReadInt32BigEndian(preview.AsSpan(tiff + 74));
            Assert.Equal(map.Offset, offset);
            using var gain = SKBitmap.Decode(preview.AsSpan(offset).ToArray());
            using var basis = SKBitmap.Decode(preview);
            Assert.NotNull(gain);
            Assert.NotNull(basis);
            Assert.InRange(basis.Width, 1, edge);
            Assert.InRange(gain.GetPixel(0, 0).Red, (byte)124, (byte)132);
            Assert.True(basis.GetPixel(0, 0).Blue > 240);
            var service = new ViewThumbnailService(new AssetPathService(root), NullLogger<ViewThumbnailService>.Instance);
            var id = Guid.NewGuid();
            var file = new LocalAssetContentLocation(id, Guid.NewGuid(), Guid.NewGuid(), null, null, null,
                path, "image/jpeg", original.Length, "first", "primary", null);
            var sdr = await service.GetOrCreateSizedAsync(id, file, edge);
            Assert.NotNull(sdr);
            Assert.Equal("sdr", PhotoRangeDetector.Inspect(sdr).DynamicRange);
            Assert.NotEqual(sdr, await service.GetOrCreateSizedAsync(id, file with { ContentHash = "second" }, edge));
            Assert.Equal(original, await File.ReadAllBytesAsync(path));
            Assert.Throws<OperationCanceledException>(() => UltraHdrPreview.Render(path, edge, new CancellationToken(true)));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static byte[] Sample()
    {
        var basis = Jpeg(1600, 1200, SKColors.Blue);
        byte[] annotated = [0xff, 0xd8, 0xff, 0xfe, 0, 18, .. "personal-comment"u8, .. basis.AsSpan(2)];
        return UltraHdrPreview.Compose(annotated, Jpeg(400, 300, SKColors.Gray),
            new Dictionary<string, float> { ["GainMapMax"] = 3, ["HDRCapacityMax"] = 2 });
    }

    private static byte[] Jpeg(int width, int height, SKColor color)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(color);
        using var jpeg = bitmap.Encode(SKEncodedImageFormat.Jpeg, 93);
        return jpeg.ToArray();
    }
}
