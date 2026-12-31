using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;
using MediaEngine.Domain.Models;

namespace MediaEngine.Application.Reading;

internal sealed partial record KoReaderEpubPoint
{
    // Read only after Map has validated the exact spine, XHTML path and text offset.
    // Stay inside the same simple text subset as device sync. No percentage guesses.
    internal static IReadOnlyList<BookParagraph> Earlier(byte[] bytes, string hash, string locator, CancellationToken ct)
    {
        if (!Convert.ToHexStringLower(SHA256.HashData(bytes)).Equals(hash, StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var result = new List<BookParagraph>();
            return Map(stream, locator, false, out _, result, ct) is null ? [] : result;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or XmlException or
            InvalidOperationException or ArgumentException or KeyNotFoundException or OverflowException)
        {
            return [];
        }
    }

    private static void ReadThrough(ZipArchive zip, string opf, XElement[] items, Dictionary<string, XElement> entries,
        int current, XElement chapter, XElement cursor, int offset, List<BookParagraph> result, CancellationToken ct)
    {
        XNamespace ns = "http://www.w3.org/1999/xhtml";
        var root = opf[..(opf.LastIndexOf('/') + 1)];
        var budget = 8L * 1024 * 1024;
        var visited = 0;
        if (current > 128 || zip.GetEntry("META-INF/encryption.xml") != null)
        {
            return;
        }
        for (var i = 0; i < current; ++i)
        {
            ct.ThrowIfCancellationRequested();
            var doc = entries[(string)items[i].Attribute("idref")!];
            if ((string?)doc.Attribute("href") is not { } href || href.Contains("..", StringComparison.Ordinal) ||
                href.IndexOfAny(['%', '#', ':', '?']) >= 0 || zip.GetEntry(root + href) is not { } entry ||
                (budget -= entry.Length) < 0)
            {
                result.Clear();
                return;
            }
            if (((string?)doc.Attribute("properties"))?.Split(' ').Contains("nav") == true)
            {
                continue;
            }
            var html = i == current - 1 ? chapter : Load(zip, root + href);
            if (html.Name != ns + "html" || html.Elements().ToArray() is not [var head, var body] ||
                head.Name != ns + "head" || body.Name != ns + "body" || html.Descendants(ns + "script").Any())
            {
                continue;
            }
            var path = FormattableString.Invariant($"epubcfi(/6/{(i + 1) * 2}!/4");
            if (Walk(body, path, 0))
            {
                return;
            }
        }

        bool Walk(XElement parent, string prefix, int depth)
        {
            ct.ThrowIfCancellationRequested();
            if (++visited > 50000 || depth > 48 || result.Count >= 10000)
            {
                throw new InvalidDataException();
            }
            var here = parent == cursor;
            var skip = parent.Attribute("hidden") != null || (string?)parent.Attribute("aria-hidden") == "true" ||
                parent.Attribute("style") != null || parent.Name.Namespace != ns;
            if (!skip && parent.Name.LocalName == "p" && parent.Nodes().Take(2).ToArray() is [XText text])
            {
                var value = text.Value;
                if (value.Length is > 0 and <= 4096 && value == value.Trim() &&
                    !value.Contains("  ", StringComparison.Ordinal) &&
                    !value.Any(c => char.IsSurrogate(c) || char.IsControl(c) || c == '\u00ad'))
                {
                    // A partial word at the boundary cannot prove a name.
                    var length = here ? offset : value.Length;
                    if (length < value.Length)
                    {
                        while (length > 0 && !char.IsWhiteSpace(value[length - 1]))
                        {
                            --length;
                        }
                    }
                    if (length > 0)
                    {
                        result.Add(new(value[..length], prefix + "/1:0)"));
                    }
                }
            }
            if (here || skip || parent.Name.LocalName is not ("body" or "section" or "article" or "div" or "blockquote"))
            {
                return here || cursor.Ancestors().Contains(parent);
            }

            var step = 0;
            foreach (var child in parent.Elements())
            {
                step += 2;
                if (Walk(child, prefix + FormattableString.Invariant($"/{step}"), depth + 1))
                {
                    return true;
                }
            }
            return false;
        }
    }
}
