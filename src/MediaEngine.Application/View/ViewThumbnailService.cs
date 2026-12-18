using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using MediaEngine.Application.LocalAssets;
using MediaEngine.Application.LocalAssets.Ocr;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Services;
using MediaEngine.Processors;
using MediaEngine.Storage.Contracts;
using SkiaSharp;

namespace MediaEngine.Application.View;

/// <summary>
/// Produces managed timeline derivatives without modifying personal originals.
/// A derivative is refreshed only when its source file is newer.
/// </summary>
public sealed class ViewThumbnailService(
    AssetPathService assetPaths,
    ILogger<ViewThumbnailService> logger,
    IFFmpegService? ffmpeg = null)
{
    private const int MaximumEdge = 640;
    private const int PreviewMaximumEdge = 2048;
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _itemLocks = new();
    private readonly SemaphoreSlim _decodeSlots = new(2, 2);

    public async Task<string?> GetOrCreateAsync(
        Guid itemId,
        LocalAssetContentLocation source,
        CancellationToken ct = default) => await GetOrCreateAsync(itemId, source, MaximumEdge, "thumbnail", ct).ConfigureAwait(false);

    public async Task<string?> GetOrCreatePreviewAsync(
        Guid itemId,
        LocalAssetContentLocation source,
        CancellationToken ct = default) => await GetOrCreateAsync(itemId, source, PreviewMaximumEdge, "preview", ct).ConfigureAwait(false);

    /// <summary>
    /// The longest edges a paired app may ask for. Up to the timeline size they are thumbnails, larger ones are
    /// viewer previews; each size is a separate managed derivative and the original is never touched.
    /// </summary>
    public static IReadOnlyList<int> ThumbnailEdges { get; } = [160, 320, MaximumEdge];

    internal async Task<string?> GetViewerPreviewAsync(Guid itemId, LocalAssetContentLocation source,
        int edge, bool auto, IViewRequestProfileContext identity, CancellationToken ct)
    {
        if (!PreviewEdges.Contains(edge))
        {
            throw new ArgumentOutOfRangeException(nameof(edge));
        }
        if (auto && UltraHdrPreview.Enabled && source.MimeType == "image/jpeg"
            && await identity.AllowsHdrAsync(ct).ConfigureAwait(false))
        {
            var hdr = await GetOrCreateAsync(itemId, source, edge, "preview-hdr", ct).ConfigureAwait(false);
            if (hdr is not null)
            {
                return hdr;
            }
        }
        return await GetOrCreateSizedAsync(itemId, source, edge, ct).ConfigureAwait(false);
    }

    public static IReadOnlyList<int> PreviewEdges { get; } = [1280, PreviewMaximumEdge];

    public async Task<string?> GetOrCreateSizedAsync(
        Guid itemId,
        LocalAssetContentLocation source,
        int maximumEdge,
        CancellationToken ct = default)
    {
        if (!ThumbnailEdges.Contains(maximumEdge) && !PreviewEdges.Contains(maximumEdge))
        {
            throw new ArgumentOutOfRangeException(nameof(maximumEdge), "That derivative size is not offered.");
        }

        return await GetOrCreateAsync(
            itemId, source, maximumEdge, maximumEdge <= MaximumEdge ? "thumbnail" : "preview", ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The same managed derivatives for a Vault image (Videos spec D44), kept in a folder of their own apart from View's. It makes only
    /// the sizes in <see cref="ThumbnailEdges"/> and <see cref="PreviewEdges"/>, never uses FFmpeg (whose messages can name a file), and
    /// logs only the item id and the kind of error, never a file name or path.
    /// </summary>
    public async Task<string?> GetOrCreateVaultSizedAsync(
        Guid itemId,
        LocalAssetContentLocation source,
        int maximumEdge,
        CancellationToken ct = default)
    {
        if (!ThumbnailEdges.Contains(maximumEdge) && !PreviewEdges.Contains(maximumEdge))
        {
            throw new ArgumentOutOfRangeException(nameof(maximumEdge), "That derivative size is not offered.");
        }

        return await GetOrCreateAsync(
            itemId, source, maximumEdge, maximumEdge <= MaximumEdge ? "thumbnail" : "preview", ct, VaultArea).ConfigureAwait(false);
    }

    /// <summary>The folder name Vault derivatives are kept under.</summary>
    public const string VaultArea = "vault-image";

    private const string ViewArea = "local-item";

    private async Task<string?> GetOrCreateAsync(
        Guid itemId,
        LocalAssetContentLocation source,
        int maximumEdge,
        string purpose,
        CancellationToken ct,
        string area = ViewArea)
    {
        var isVault = area == VaultArea;
        if (itemId == Guid.Empty
            || (!source.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
                && !source.MimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase)
                && !IsPdf(source.MimeType))
            || !File.Exists(source.FilePath))
        {
            return null;
        }

        var revision = purpose.StartsWith("preview", StringComparison.Ordinal) && !isVault
            ? "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                $"v2/{source.ContentHash}/{File.GetLastWriteTimeUtc(source.FilePath).Ticks}/{source.ByteSize}")))[..24]
            : string.Empty;
        var target = assetPaths.GetCentralDerivedPath(
            area,
            itemId,
            purpose,
            $"{purpose}-{maximumEdge}{revision}.jpg");
        if (IsCurrent(target, source.FilePath))
        {
            return target;
        }

        var gate = _itemLocks.GetOrAdd(itemId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        var decodeSlot = false;
        try
        {
            if (IsCurrent(target, source.FilePath))
            {
                return target;
            }

            await _decodeSlots.WaitAsync(ct).ConfigureAwait(false);
            decodeSlot = true;
            if (purpose == "preview-hdr")
            {
                var jpeg = await Task.Run(() => UltraHdrPreview.Render(source.FilePath, maximumEdge, ct), ct).ConfigureAwait(false);
                return jpeg is not null && SaveAtomic(target, output => output.Write(jpeg)) ? target : null;
            }
            if (source.MimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
            {
                return await GenerateVideoAsync(source.FilePath, target, maximumEdge, ct).ConfigureAwait(false)
                    ? target
                    : null;
            }

            if (IsPdf(source.MimeType))
            {
                // First page only, drawn small off the request thread; the two decode slots above cap how many run at once.
                return await Task.Run(() => GeneratePdfFirstPage(source.FilePath, target, maximumEdge), ct).ConfigureAwait(false)
                    ? target
                    : null;
            }

            var decoded = false;
            try { decoded = await Task.Run(() => GenerateImage(source.FilePath, target, maximumEdge), ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (isVault)
                {
                    logger.LogDebug("Native decoder could not read Vault image {ItemId} ({Kind})", itemId, ex.GetType().Name);
                }
                else
                {
                    logger.LogDebug(ex, "Native decoder could not read View item {ItemId}; trying FFmpeg", itemId);
                }
            }
            if (decoded)
            {
                return target;
            }

            // FFmpeg's own messages can carry the file's name, so a Vault image never goes through it.
            return !isVault && await GenerateImageWithFfmpegAsync(source.FilePath, target, maximumEdge, ct).ConfigureAwait(false)
                ? target
                : null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (isVault)
            {
                logger.LogWarning("Could not create the managed Vault thumbnail for item {ItemId} ({Kind}).", itemId, exception.GetType().Name);
            }
            else
            {
                logger.LogWarning(exception, "Could not create the managed View thumbnail for item {ItemId}.", itemId);
            }

            return null;
        }
        finally
        {
            if (decodeSlot)
            {
                _decodeSlots.Release();
            }
            gate.Release();
        }
    }

    private static bool IsPdf(string mimeType) =>
        string.Equals(mimeType, "application/pdf", StringComparison.OrdinalIgnoreCase);

    private bool GeneratePdfFirstPage(string source, string target, int maximumEdge)
    {
        try
        {
            using var bitmap = PdfPageRenderer.RenderPage(source, 0, 96, maximumEdge);
            return SaveJpeg(bitmap, target, maximumEdge);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Password-protected, damaged or empty PDFs simply keep the document tile.
            logger.LogDebug(exception, "Could not draw the first page of {Source}", Path.GetFileName(source));
            return false;
        }
    }

    private static bool IsCurrent(string target, string source) =>
        File.Exists(target)
        && File.GetLastWriteTimeUtc(target) >= File.GetLastWriteTimeUtc(source);

    private async Task<bool> GenerateVideoAsync(string source, string target, int maximumEdge, CancellationToken ct)
    {
        if (ffmpeg is not { IsAvailable: true })
        {
            return false;
        }

        var directory = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".{Path.GetFileNameWithoutExtension(target)}.{Guid.NewGuid():N}.tmp.jpg");
        try
        {
            var result = await ffmpeg.RunAsync(
                $"-y -ss 0.5 -i {Quote(source)} -frames:v 1 -vf scale={maximumEdge}:-2:force_original_aspect_ratio=decrease {Quote(temporary)}",
                ct).ConfigureAwait(false);
            if (result.ExitCode != 0 || !File.Exists(temporary))
            {
                return false;
            }

            File.Move(temporary, target, overwrite: true);
            return true;
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private async Task<bool> GenerateImageWithFfmpegAsync(string source, string target, int maximumEdge, CancellationToken ct)
    {
        if (ffmpeg is not { IsAvailable: true })
        {
            return false;
        }

        var directory = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".{Path.GetFileNameWithoutExtension(target)}.{Guid.NewGuid():N}.tmp.jpg");
        try
        {
            // HEIF tile grids cause FFmpeg to build an implicit complex graph.
            // Adding -vf conflicts with that graph; selecting stream 0 would
            // instead decode only one tile. Assemble the full still, then resize
            // the managed intermediate with the ordinary image decoder.
            var result = await ffmpeg.RunAsync(
                ["-y", "-hide_banner", "-loglevel", "error", "-i", source, "-frames:v", "1", temporary],
                ct).ConfigureAwait(false);
            if (result.ExitCode != 0 || !File.Exists(temporary))
            {
                logger.LogWarning("View image decoder failed ({ExitCode}): {Error}", result.ExitCode, result.Error);
                return false;
            }

            return GenerateImage(temporary, target, maximumEdge);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private static bool GenerateImage(string source, string target, int maximumEdge)
    {
        using var input = File.Open(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var codec = SKCodec.Create(input);
        if (codec is null || (long)codec.Info.Width * codec.Info.Height > 100_000_000)
        {
            return false;
        }
        using var bitmap = SKBitmap.Decode(codec);
        if (bitmap is null || bitmap.Width <= 0 || bitmap.Height <= 0)
        {
            return false;
        }

        if (codec.EncodedOrigin == SKEncodedOrigin.TopLeft)
        {
            return SaveJpeg(bitmap, target, maximumEdge);
        }
        using var upright = ImageOrientation.Apply(bitmap, codec.EncodedOrigin);
        return SaveJpeg(upright, target, maximumEdge);
    }

    private static bool SaveJpeg(SKBitmap bitmap, string target, int maximumEdge)
    {
        if (bitmap.Width <= 0 || bitmap.Height <= 0)
        {
            return false;
        }

        var scale = Math.Min(1d, maximumEdge / (double)Math.Max(bitmap.Width, bitmap.Height));
        using var resized = bitmap.Resize(new SKImageInfo(
            Math.Max(1, (int)Math.Round(bitmap.Width * scale)),
            Math.Max(1, (int)Math.Round(bitmap.Height * scale))),
            new SKSamplingOptions(SKFilterMode.Linear));
        using var image = SKImage.FromBitmap(resized ?? bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 82);
        if (data is null)
        {
            return false;
        }

        return SaveAtomic(target, output => data.SaveTo(output));
    }

    private static bool SaveAtomic(string target, Action<Stream> write)
    {
        var directory = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".{Path.GetFileName(target)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var output = File.Open(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(output);
            }
            File.Move(temporary, target, overwrite: true);
            return true;
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private static string Quote(string path) => $"\"{path.Replace("\"", "\\\"")}\"";
}
