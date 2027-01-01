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
    internal static async Task<NotebookMatch?> CheckAsync(IMediaAssetRepository assets, NotebookItem source,
        NotebookEdition target, CancellationToken ct)
    {
        if (source.WorkId != target.WorkId)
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
            using var alternate = await OpenAsync(target.AssetId, target.ContentHash);
            if (alternate == null || !await VerifiedAsync(alternate, target.ContentHash, ct))
            {
                return null;
            }

            KoReaderEpubPoint.Highlight? match;
            if (source.Original.Position?.Cfi is { } cfi && source.AssetId != target.AssetId && source.OriginalHash != null)
            {
                using var original = await OpenAsync(source.AssetId, source.OriginalHash);
                if (original == null || !await VerifiedAsync(original, source.OriginalHash, ct))
                {
                    return null;
                }
                match = Locate(original, alternate, cfi, ct);
            }
            else if (source.Original is { Kind: "text", Position: null, Excerpt: { } quote })
            {
                // Imported offsets and hashes stay on the source entry. Only
                // the selected, fully verified EPUB supplies the new location.
                match = KoReaderEpubPoint.FindExcerpt(alternate, quote, ct);
            }
            else
            {
                return null;
            }
            return match == null ? null :
                new(new(target.AssetId, target.ContentHash, new(Cfi: match.Locator)), match.ChangedText);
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

    internal static KoReaderEpubPoint.Highlight? Locate(Stream original, Stream alternate, string cfi, CancellationToken ct) =>
        Equivalent(original, alternate, cfi, ct) is { } location
            ? new(location, null)
            : KoReaderEpubPoint.FindHighlight(original, alternate, cfi, ct);

    internal static bool SamePassage(Stream original, Stream alternate, string cfi) =>
        Equivalent(original, alternate, cfi, default) == cfi;

    internal static string? Equivalent(Stream original, Stream alternate, string cfi, CancellationToken ct)
    {
        if (!cfi.StartsWith("epubcfi(/", StringComparison.Ordinal) || !cfi.EndsWith(')') || cfi.Length > 2048)
        {
            return null;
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
            return null;
        }

        if (KoReaderEpubPoint.Map(original, point, false, out var chapter) == null ||
            chapter == null || !BoundedDepth(chapter))
        {
            return null;
        }
        if (KoReaderEpubPoint.Map(alternate, point, false, out var same) != null &&
            same != null && BoundedDepth(same) && XNode.DeepEquals(chapter, same))
        {
            return cfi;
        }

        // Ignore package identifiers and front matter only when the chapter is
        // unambiguous in both files. Keep the original range endpoints intact.
        if (KoReaderEpubPoint.UniqueChapter(original, chapter, ct) == null ||
            KoReaderEpubPoint.UniqueChapter(alternate, chapter, ct) is not int spine)
        {
            return null;
        }
        string Move(string value) => FormattableString.Invariant($"epubcfi(/6/{spine}") + value[value.IndexOf('!')..];
        return KoReaderEpubPoint.Map(alternate, Move(point), false) != null ? Move(cfi) : null;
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
