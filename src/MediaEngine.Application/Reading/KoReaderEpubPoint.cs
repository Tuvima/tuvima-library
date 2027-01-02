using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using MediaEngine.Domain.Models;

namespace MediaEngine.Application.Reading;

/// <summary>
/// Bidirectional mapping for text points in an unchanged, linear XHTML spine.
/// Follow actual sibling indexes on each side. Never search by matching words or percentage.
/// </summary>
internal sealed partial record KoReaderEpubPoint(string XPointer, string Cfi)
{
    private static readonly Regex Xp = new(
        @"^/body/DocFragment(?:\[(\d+)\])?/body((?:/[a-z][a-z0-9]*(?:\[\d+\])?)+)/text\(\)(?:\[1\])?\.(\d+)\z",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);

    // Readest can send a block start or an indexed direct text run between inline elements.
    private static readonly Regex DevicePoint = new(
        @"^/body(?:\[1\])?/DocFragment(?:\[(\d+)\])?/body(?:\[1\])?((?:/[a-z][a-z0-9]*(?:\[\d+\])?)+)(?:/text\(\)(?:\[(?<run>\d+)\])?\.(\d+))?\z",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);

    internal static KoReaderEpubPoint? Exchange(Stream stream, string input, bool fromReader) =>
        Map(stream, input, fromReader, out _, exchange: true);

    private static readonly Regex CfiPoint = new(
        @"^epubcfi\(/6/(\d+)(?:\[([a-zA-Z0-9_.-]+)\])?!/4((?:/\d+)+)/1:(\d+)\)\z",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);

    internal static KoReaderEpubPoint? Map(Stream stream, string input, bool fromReader) =>
        Map(stream, input, fromReader, out _);

    internal static KoReaderEpubPoint? Map(Stream stream, string input, bool fromReader, out XElement? chapter,
        List<BookParagraph>? reached = null, CancellationToken ct = default, bool exchange = false)
    {
        chapter = null;
        if (input.Length > 2048)
        {
            return null;
        }

        var lookup = reached != null && !fromReader;
        var pattern = fromReader ? (exchange ? DevicePoint : Xp) : (lookup || exchange ? BookPoint : CfiPoint);
        var match = pattern.Match(input);
        var block = exchange && fromReader && !match.Groups[3].Success;
        if (!match.Success || !int.TryParse(block ? "0" : match.Groups[fromReader ? 3 : 4].Value, CultureInfo.InvariantCulture, out var offset))
        {
            return null;
        }

        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        if (ReadSpine(zip) is not { } package)
        {
            return null;
        }
        var (opfPath, items, entries, _) = package;
        var index = 1;
        if (match.Groups[1].Success)
        {
            if (!int.TryParse(match.Groups[1].Value, CultureInfo.InvariantCulture, out index) || (!fromReader && index % 2 != 0))
            {
                return null;
            }
            if (!fromReader)
            {
                index /= 2;
            }
        }
        else if (items.Length != 1)
        {
            return null;
        }

        if (index < 1 || index > items.Length)
        {
            return null;
        }

        var id = (string?)items[index - 1].Attribute("idref");
        if (id is null || (!fromReader && match.Groups[2].Success && match.Groups[2].Value != id))
        {
            return null;
        }

        var href = (string?)entries[id].Attribute("href");
        if (href is null || href.Contains("..", StringComparison.Ordinal) || href.IndexOfAny(['%', '#', ':', '?']) >= 0)
        {
            return null;
        }
        var html = Load(zip, opfPath[..(opfPath.LastIndexOf('/') + 1)] + href);
        XNamespace ns = "http://www.w3.org/1999/xhtml";
        var node = html.Elements(ns + "body").Single();
        if (html.Name != ns + "html" || node.ElementsBeforeSelf().Single().Name != ns + "head")
        {
            return null;
        }

        var path = match.Groups[fromReader ? 2 : 3].Value.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (path.Length > 48)
        {
            return null;
        }
        var xp = items.Length == 1 ? "/body/DocFragment/body" : FormattableString.Invariant($"/body/DocFragment[{index}]/body");
        var cfi = FormattableString.Invariant($"epubcfi(/6/{index * 2}!/4");
        foreach (var step in path)
        {
            var children = node.Elements().ToArray();
            if (fromReader)
            {
                var bracket = step.IndexOf('[');
                var name = bracket == -1 ? step : step[..bracket];
                var ordinal = 1;
                if (bracket != -1 && !int.TryParse(step[(bracket + 1)..^1], CultureInfo.InvariantCulture, out ordinal))
                {
                    return null;
                }
                var same = children.Where(child => child.Name == ns + name).ToArray();
                if (ordinal < 1 || ordinal > same.Length || (bracket == -1 && same.Length != 1))
                {
                    return null;
                }
                node = same[ordinal - 1];
            }
            else
            {
                if (!int.TryParse(step, CultureInfo.InvariantCulture, out var number) || number < 2 ||
                    number % 2 != 0 || number / 2 > children.Length)
                {
                    return null;
                }
                node = children[number / 2 - 1];
            }
            if (node.Name.Namespace != ns || node.Name.LocalName is not
                ("section" or "article" or "div" or "p" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "blockquote") &&
                !((lookup || exchange) && Inline(node)))
            {
                return null;
            }
            var siblings = children.Where(child => child.Name == node.Name).ToArray();
            xp += "/" + node.Name.LocalName;
            if (siblings.Length > 1)
            {
                xp += FormattableString.Invariant($"[{Array.IndexOf(siblings, node) + 1}]");
            }
            cfi += FormattableString.Invariant($"/{(Array.IndexOf(children, node) + 1) * 2}");
        }

        if (lookup)
        {
            // Foliate counts text chunks between elements. Never send these offsets to KOReader.
            if (!int.TryParse(match.Groups["chunk"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var chunk) ||
                chunk % 2 != 1 || TextChunk(node, chunk) is not { } cursor || offset > cursor.Value.Length ||
                offset < cursor.Value.Length && char.IsLowSurrogate(cursor.Value[offset]))
            {
                return null;
            }
            ReadThrough(zip, opfPath, items, entries, index, html, cursor, offset, reached!, ct);
            return new KoReaderEpubPoint("", input);
        }

        if (exchange)
        {
            return ExchangeText(node, match, offset, fromReader, block, input, xp, cfi);
        }

        // Whitespace folding and supplementary characters can change the unit of the offset.
        if (node.Nodes().Take(2).ToArray() is not [XText text] || offset > text.Value.Length ||
            text.Value != text.Value.Trim() || text.Value.Contains("  ", StringComparison.Ordinal) ||
            text.Value.Any(c => char.IsSurrogate(c) || char.IsControl(c) || c == '\u00ad'))
        {
            return null;
        }
        chapter = html;
        return new KoReaderEpubPoint(fromReader ? input : FormattableString.Invariant($"{xp}/text().{offset}"),
            fromReader ? FormattableString.Invariant($"{cfi}/1:{offset})") : input);
    }

    private static (string Path, XElement[] Items, Dictionary<string, XElement> Entries, XElement Package)? ReadSpine(ZipArchive zip)
    {
        if (zip.Entries.Count > 10000)
        {
            return null;
        }
        var container = Load(zip, "META-INF/container.xml");
        var opfPath = (string?)container.Descendants().Single(n => n.Name.LocalName == "rootfile").Attribute("full-path");
        if (opfPath is null || opfPath.Contains("..", StringComparison.Ordinal))
        {
            return null;
        }

        var opf = Load(zip, opfPath);
        var spine = opf.Elements().Single(n => n.Name.LocalName == "spine");
        var items = spine.Elements().ToArray();
        if (spine.ElementsBeforeSelf().Count() != 2 || items.Any(item =>
            item.Name.LocalName != "itemref" || (string?)item.Attribute("linear") == "no"))
        {
            return null;
        }
        var manifest = opf.Elements().Single(n => n.Name.LocalName == "manifest");
        var entries = manifest.Elements().ToDictionary(n => (string)n.Attribute("id")!, StringComparer.Ordinal);
        // A skipped document would shift every following DocFragment index.
        if (items.Any(item => !entries.TryGetValue((string?)item.Attribute("idref") ?? "", out var doc) ||
            (string?)doc.Attribute("media-type") != "application/xhtml+xml"))
        {
            return null;
        }
        return (opfPath, items, entries, opf);
    }

    // Notebook can propose a new spine number only for an unchanged, unique
    // chapter body. Device progress mapping continues to require the exact file.
    internal static int? UniqueChapter(Stream stream, XElement chapter, CancellationToken ct)
    {
        XNamespace ns = "http://www.w3.org/1999/xhtml";
        var body = chapter.Elements(ns + "body").Single();
        int? found = null;
        foreach (var item in Chapters(stream, ct))
        {
            if (XNode.DeepEquals(body, item.Body))
            {
                if (found.HasValue || item.Navigation)
                {
                    return null;
                }
                found = item.Step;
            }
        }
        return found;
    }

    // Incomplete scans cannot prove uniqueness. Fail the whole request if a
    // chapter is unreadable or the shared decompression budget is exceeded.
    private static IEnumerable<(int Step, string Id, XElement Body, bool Navigation, string Language)> Chapters(Stream stream, CancellationToken ct)
    {
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.GetEntry("META-INF/encryption.xml") != null || ReadSpine(zip) is not { } package ||
            package.Items.Length > 256)
        {
            throw new InvalidDataException();
        }

        XNamespace ns = "http://www.w3.org/1999/xhtml";
        var root = package.Path[..(package.Path.LastIndexOf('/') + 1)];
        var languages = package.Package
            .Elements().Where(e => e.Name.LocalName == "metadata")
            .SelectMany(e => e.Elements("{http://purl.org/dc/elements/1.1/}language"))
            .Select(e => MediaEngine.Domain.Services.LensVocabulary.LanguageCode(e.Value)).Distinct().Take(2).ToArray();
        var language = languages switch { [var code] => code, [] => "", _ => "mixed" };
        var budget = 16L * 1024 * 1024;
        for (var i = 0; i < package.Items.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var doc = package.Entries[(string)package.Items[i].Attribute("idref")!];
            if ((string?)doc.Attribute("href") is not { } href || href.Contains("..", StringComparison.Ordinal) ||
                href.IndexOfAny(['%', '#', ':', '?']) >= 0 || zip.GetEntry(root + href) is not { } entry ||
                (budget -= entry.Length) < 0)
            {
                throw new InvalidDataException();
            }
            var html = Load(zip, root + href);
            if (html.Name != ns + "html" || html.Elements(ns + "body").SingleOrDefault() is not { } candidate)
            {
                throw new InvalidDataException();
            }
            using var reader = candidate.CreateReader();
            while (reader.Read())
            {
                if (reader.Depth > 128)
                {
                    throw new InvalidDataException();
                }
            }
            yield return ((i + 1) * 2, (string)doc.Attribute("id")!, candidate,
                ((string?)doc.Attribute("properties"))?.Split(' ').Contains("nav") == true, language);
        }
    }

    private static XElement Load(ZipArchive zip, string path)
    {
        var entry = zip.Entries.Single(entry => entry.FullName == path);
        if (entry.Length > 4 * 1024 * 1024)
        {
            throw new InvalidDataException();
        }
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
            MaxCharactersInDocument = 4 * 1024 * 1024,
        });
        return XElement.Load(reader, LoadOptions.PreserveWhitespace);
    }
}
