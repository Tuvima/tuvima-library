using System.Globalization;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;
using MediaEngine.Application.Reading;
using MediaEngine.Contracts.Reading;
using MediaEngine.Domain.Contracts;
using MediaEngine.Ingestion;

namespace MediaEngine.Api.Endpoints;

/// <summary>Verify one chosen EPUB pair on demand. Metadata-only edits can preserve a passage even when file identity changes.</summary>
internal static class NotebookEquivalent
{
    internal static async Task<NotebookPlacement?> CheckAsync(IMediaAssetRepository assets, NotebookItem source,
        NotebookEdition target, CancellationToken ct)
    {
        if (source.WorkId != target.WorkId || source.AssetId == target.AssetId ||
            source.Original.Position?.Cfi is not { } cfi || source.OriginalHash is null)
        {
            return null;
        }

        async Task<FileStream?> OpenAsync(Guid id, string expected)
        {
            var asset = await assets.FindByIdAsync(id, ct);
            if (asset is null || asset.ContentHash != expected || !Path.IsPathFullyQualified(asset.FilePathRoot) ||
                !Path.GetExtension(asset.FilePathRoot).Equals(".epub", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            return File.OpenRead(asset.FilePathRoot);
        }

        try
        {
            using var original = await OpenAsync(source.AssetId, source.OriginalHash);
            using var alternate = await OpenAsync(target.AssetId, target.ContentHash);
            if (original is null || alternate is null ||
                !await VerifiedAsync(original, source.OriginalHash, ct) || !await VerifiedAsync(alternate, target.ContentHash, ct) ||
                !SamePassage(original, alternate, cfi))
            {
                return null;
            }
            return new(target.AssetId, target.ContentHash, new(Cfi: cfi));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or XmlException or ArgumentException
            or InvalidOperationException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    // Large-file ingestion fingerprints are sampled. They cannot establish byte identity here.
    private static async Task<bool> VerifiedAsync(FileStream file, string hash, CancellationToken ct) =>
        file.Length <= AssetHasher.FullReadLimitBytes &&
        Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct)).Equals(hash, StringComparison.OrdinalIgnoreCase);

    internal static bool SamePassage(Stream original, Stream alternate, string cfi)
    {
        if (!cfi.StartsWith("epubcfi(/", StringComparison.Ordinal) || !cfi.EndsWith(')') || cfi.Length > 2048)
        {
            return false;
        }
        var parts = cfi[..^1].Split(',');
        static int Offset(string part) => part.StartsWith("/1:", StringComparison.Ordinal) &&
            int.TryParse(part.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out var offset) ? offset : -1;
        string point;
        if (parts.Length == 1)
        {
            point = cfi;
        }
        else if (parts.Length == 3 && Offset(parts[1]) >= 0 && Offset(parts[1]) < Offset(parts[2]))
        {
            // A single text node. The end bounds the start, so validating the end verifies both offsets.
            point = parts[0] + parts[2] + ")";
        }
        else
        {
            return false;
        }

        return KoReaderEpubPoint.Map(original, point, false, out var a) is not null &&
            KoReaderEpubPoint.Map(alternate, point, false, out var b) is not null &&
            a is not null && b is not null && BoundedDepth(a) && BoundedDepth(b) && XNode.DeepEquals(a, b);
    }

    private static bool BoundedDepth(XElement root)
    {
        using var reader = root.CreateReader();
        while (reader.Read())
        {
            if (reader.Depth > 128)
            {
                return false;
            }
        }
        return true;
    }
}
