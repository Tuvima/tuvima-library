using MediaEngine.Processors;
using SkiaSharp;

namespace MediaEngine.Application.Faces;

/// <summary>
/// Reads a photo upright, the way a person sees it. Face boxes are saved as fractions of this upright picture, so the finder, the face
/// pictures and the box drawn in the viewer all agree even when the camera stored the photo turned.
/// </summary>
public static class OrientedImage
{
    /// <summary>The largest side kept in memory; a face scan does not need more.</summary>
    public const int MaxSide = 1600;

    /// <summary>Loads the file upright and scaled so its longest side is at most <paramref name="maxSide"/>. Null when it cannot be read.</summary>
    public static SKBitmap? Load(string path, int maxSide = MaxSide)
    {
        using var codec = SKCodec.Create(path);
        if (codec is null)
        {
            return null;
        }

        using var decoded = SKBitmap.Decode(codec);
        if (decoded is null)
        {
            return null;
        }

        using var upright = ImageOrientation.Apply(decoded, codec.EncodedOrigin);
        var longest = Math.Max(upright.Width, upright.Height);
        if (longest <= maxSide)
        {
            return upright.Copy();
        }

        var scale = (double)maxSide / longest;
        var info = new SKImageInfo(Math.Max(1, (int)Math.Round(upright.Width * scale)), Math.Max(1, (int)Math.Round(upright.Height * scale)), SKColorType.Rgba8888, SKAlphaType.Premul);
        return upright.Resize(info, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
    }

    /// <summary>Cuts a square around a face box (with a little room around it) and scales it to <paramref name="size"/> pixels, as a JPEG.</summary>
    public static byte[]? CropFace(SKBitmap picture, double x, double y, double width, double height, int size)
    {
        var centreX = (x + width / 2) * picture.Width;
        var centreY = (y + height / 2) * picture.Height;
        var side = Math.Max(width * picture.Width, height * picture.Height) * 1.5;
        var left = (int)Math.Round(Math.Clamp(centreX - side / 2, 0, Math.Max(0, picture.Width - 1)));
        var top = (int)Math.Round(Math.Clamp(centreY - side / 2, 0, Math.Max(0, picture.Height - 1)));
        var cropWidth = (int)Math.Min(side, picture.Width - left);
        var cropHeight = (int)Math.Min(side, picture.Height - top);
        if (cropWidth < 1 || cropHeight < 1)
        {
            return null;
        }

        using var surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Black);
        // Keep the face's own proportions: fit the cut inside the square instead of stretching it.
        var scale = Math.Min((double)size / cropWidth, (double)size / cropHeight);
        var drawWidth = (float)(cropWidth * scale);
        var drawHeight = (float)(cropHeight * scale);
        var destination = new SKRect((size - drawWidth) / 2, (size - drawHeight) / 2, (size + drawWidth) / 2, (size + drawHeight) / 2);
        using var image = SKImage.FromBitmap(picture);
        canvas.DrawImage(image, new SKRect(left, top, left + cropWidth, top + cropHeight), destination, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        using var snapshot = surface.Snapshot();
        using var data = snapshot.Encode(SKEncodedImageFormat.Jpeg, 85);
        return data?.ToArray();
    }
}
