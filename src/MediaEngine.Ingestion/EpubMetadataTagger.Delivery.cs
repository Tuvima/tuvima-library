using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using MediaEngine.Processors;
using SkiaSharp;

namespace MediaEngine.Ingestion;

public sealed partial class EpubMetadataTagger
{
    public const long DeliveryLimit = 96L * 1024 * 1024;
    private static readonly DateTimeOffset DeliveryDate = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Build a separate deterministic EPUB, never invoking the in-place writer. The only
    /// changed entry is the package document. Preserve even the old cover resource since
    /// a chapter can reference it. A false result means serve the untouched source.
    /// </summary>
    public static async Task<bool> TryWriteDeliveryCopyAsync(Stream source, Stream destination,
        IReadOnlyDictionary<string, string> tags, string? coverPath, CancellationToken ct)
    {
        if (!source.CanSeek || source.Length > DeliveryLimit || ReferenceEquals(source, destination)
            || destination.Length != 0 || tags.Keys.Any(key => key is not ("title" or "author" or "publisher")))
        {
            return false;
        }

        try
        {
            source.Position = 0;
            using var archive = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
            if (archive.Entries.Count is < 3 or > 10000 || archive.Entries[0].FullName != "mimetype")
            {
                return false;
            }

            if (archive.Entries[0].Length != "application/epub+zip"u8.Length)
            {
                return false;
            }
            await using (var mime = archive.Entries[0].Open())
            {
                var value = new byte["application/epub+zip"u8.Length];
                await mime.ReadExactlyAsync(value, ct);
                if (!value.AsSpan().SequenceEqual("application/epub+zip"u8))
                {
                    return false;
                }
            }

            long remaining = DeliveryLimit;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in archive.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (entry.Length > remaining || !names.Add(entry.FullName) || entry.FullName.StartsWith('/') ||
                    entry.FullName.Contains('\\') || entry.FullName.Split('/').Contains(".."))
                {
                    return false;
                }
                remaining -= entry.Length;
            }
            if (names.Contains("META-INF/encryption.xml") || names.Contains("META-INF/signatures.xml") ||
                names.Contains("META-INF/rights.xml"))
            {
                return false;
            }

            var packagePath = ReadPackageXml(archive.GetEntry("META-INF/container.xml")).Descendants()
                .Single(element => element.Name.LocalName == "rootfile").Attribute("full-path")?.Value;
            if (packagePath is null || !packagePath.EndsWith(".opf", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            var package = ReadPackageXml(archive.GetEntry(packagePath));
            var root = package.Root;
            if (root is null || root.Name != OpfNs + "package" || root.Element(OpfNs + "spine") is null ||
                root.Element(OpfNs + "metadata") is not { } metadata ||
                root.Element(OpfNs + "manifest") is not { } manifest)
            {
                return false;
            }

            // A display credit cannot safely replace the first of several individual names.
            var fields = tags.Where(pair => !string.IsNullOrWhiteSpace(pair.Value) &&
                (pair.Key != "author" || metadata.Elements(DcNs + "creator").Count() <= 1) &&
                (pair.Key != "title" || metadata.Elements(DcNs + "title").Count() <= 1))
                .ToDictionary(pair => pair.Key, pair => pair.Value.Trim(), StringComparer.Ordinal);
            ApplyTagsToOpf(package, fields);
            var image = ReadDeliveryCover(coverPath);
            if (image is null && fields.Count == 0)
            {
                return false;
            }

            string? imagePath = null;
            if (image is not null)
            {
                // Content-address the new resource. A cover update changes the visible
                // archive identifier even if the image itself falls outside a reader's sample.
                var filename = $"tuvima-cover-{Convert.ToHexStringLower(SHA256.HashData(image))}.jpg";
                imagePath = packagePath[..(packagePath.LastIndexOf('/') + 1)] + filename;
                if (names.Contains(imagePath) || manifest.Elements().Any(item => (string?)item.Attribute("id") == "tuvima-cover"))
                {
                    return false;
                }
                AddDeliveryCover(metadata, manifest, filename, (string?)root.Attribute("version") != "2.0");
            }

            using var copy = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);
            await WriteEntryAsync(copy, "mimetype", "application/epub+zip"u8.ToArray(), ct);
            // Keep an explicit package version near the front of the archive. Readers
            // sampling only early bytes can then distinguish two sets of approved tags.
            var version = Convert.ToHexStringLower(SHA256.HashData(
                Encoding.UTF8.GetBytes(package.ToString(SaveOptions.DisableFormatting))));
            package.AddFirst(new XComment($"Library package version {version}"));
            await WriteEntryAsync(copy, packagePath, Encoding.UTF8.GetBytes(package.ToString(SaveOptions.DisableFormatting)), ct);
            if (imagePath is not null && image is not null)
            {
                await WriteEntryAsync(copy, imagePath, image, ct);
            }

            var buffer = new byte[81920];
            foreach (var entry in archive.Entries)
            {
                if (entry.FullName == packagePath || entry.FullName == "mimetype")
                {
                    continue;
                }
                var copied = copy.CreateEntry(entry.FullName, CompressionLevel.Fastest);
                copied.LastWriteTime = DeliveryDate;
                await using var input = entry.Open();
                await using var output = copied.Open();
                long length = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, ct)) > 0)
                {
                    length += read;
                    if (length > entry.Length)
                    {
                        return false;
                    }
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                }
                if (length != entry.Length)
                {
                    return false;
                }
            }
            return true;
        }
        catch (Exception error) when (error is IOException or XmlException or InvalidDataException or
            InvalidOperationException or ArgumentException or NotSupportedException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            source.Position = 0;
        }
    }

    private static async Task WriteEntryAsync(ZipArchive archive, string name, byte[] bytes, CancellationToken ct)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.NoCompression);
        entry.LastWriteTime = DeliveryDate;
        await using var output = entry.Open();
        await output.WriteAsync(bytes, ct);
    }

    private static XDocument ReadPackageXml(ZipArchiveEntry? entry)
    {
        if (entry is null || entry.Length > 2 * 1024 * 1024)
        {
            throw new InvalidDataException();
        }
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 2 * 1024 * 1024,
        });
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    private static byte[]? ReadDeliveryCover(string? path)
    {
        if (path is null || !File.Exists(path) || new FileInfo(path).Length > 10 * 1024 * 1024)
        {
            return null;
        }
        using var codec = SKCodec.Create(path);
        if (codec is null || (long)codec.Info.Width * codec.Info.Height > 12_000_000)
        {
            return null;
        }
        using var bitmap = SKBitmap.Decode(codec);
        if (bitmap is null)
        {
            return null;
        }
        using var oriented = ImageOrientation.Apply(bitmap, codec.EncodedOrigin);
        using var image = SKImage.FromBitmap(oriented);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 92);
        return data?.ToArray();
    }

    private static void AddDeliveryCover(XElement metadata, XElement manifest, string filename, bool epub3)
    {
        foreach (var properties in manifest.Elements().Attributes("properties").ToArray())
        {
            var tokens = properties.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Contains("cover-image"))
            {
                var rest = tokens.Where(token => token != "cover-image").ToArray();
                if (rest.Length == 0)
                {
                    properties.Remove();
                }
                else
                {
                    properties.Value = string.Join(' ', rest);
                }
            }
        }
        metadata.Elements(OpfNs + "meta").Where(element => (string?)element.Attribute("name") == "cover").Remove();
        metadata.Add(new XElement(OpfNs + "meta", new XAttribute("name", "cover"), new XAttribute("content", "tuvima-cover")));
        manifest.Add(new XElement(OpfNs + "item", new XAttribute("id", "tuvima-cover"),
            new XAttribute("href", filename), new XAttribute("media-type", "image/jpeg"),
            epub3 ? new XAttribute("properties", "cover-image") : null));
    }
}
