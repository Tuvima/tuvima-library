using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using MediaEngine.Domain.Models;

namespace MediaEngine.Application.Reading;

internal sealed partial record KoReaderEpubPoint
{
    private static readonly Regex BookPoint = new(
        @"^epubcfi\(/6/(\d+)(?:\[([a-zA-Z0-9_.-]+)\])?!/4((?:/\d+)+)/(?<chunk>\d+):(\d+)\)\z",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);

    private static bool Inline(XElement element) => element.Name.LocalName is
        "span" or "em" or "i" or "b" or "strong" or "small" or "u" or "mark";

    private static XText? TextChunk(XElement node, int wanted)
    {
        var chunk = 1;
        XText? found = null;
        foreach (var part in node.Nodes())
        {
            if (part is XElement)
            {
                chunk += 2;
            }
            else if (chunk == wanted && part is XText text)
            {
                if (found != null)
                {
                    return null;
                }
                found = text;
            }
        }
        return found;
    }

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
        int current, XElement chapter, XText cursor, int offset, List<BookParagraph> result, CancellationToken ct)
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
            if (Excluded(parent) || parent.Name.LocalName is not ("body" or "section" or "article" or "div" or "blockquote" or "p"))
            {
                return cursor.Ancestors().Contains(parent);
            }
            if (parent.Name.LocalName == "p")
            {
                var words = new StringBuilder();
                string? first = null;
                var stopped = false;
                if (Append(parent, prefix, depth) && first != null && words.Length > 0)
                {
                    result.Add(new(words.ToString(), first));
                }
                return stopped || cursor.Ancestors().Contains(parent);

                bool Append(XElement element, string path, int level)
                {
                    if (level > 48)
                    {
                        return false;
                    }
                    var step = 1;
                    var previousText = false;
                    foreach (var part in element.Nodes())
                    {
                        if (++visited > 50000)
                        {
                            throw new InvalidDataException();
                        }
                        if (part is XElement child)
                        {
                            if (!Inline(child) || Excluded(child) ||
                                !Append(child, path + FormattableString.Invariant($"/{step + 1}"), level + 1))
                            {
                                return false;
                            }
                            if (stopped)
                            {
                                return true;
                            }
                            step += 2;
                            previousText = false;
                            continue;
                        }
                        if (part is not XText text || previousText)
                        {
                            return false;
                        }
                        previousText = true;
                        stopped = text == cursor;
                        var length = stopped ? offset : text.Value.Length;
                        if (length > 4096 - words.Length)
                        {
                            return false;
                        }
                        if (length > 0 && first == null && !string.IsNullOrWhiteSpace(text.Value))
                        {
                            first = path + FormattableString.Invariant($"/{step}:0)");
                        }
                        words.Append(text.Value, 0, length);
                        if (stopped)
                        {
                            // A partial word can span more than one formatting element.
                            if (offset < text.Value.Length || text.NextNode != null ||
                                text.Ancestors().TakeWhile(x => x != parent).Any(x => x.NextNode != null))
                            {
                                while (words.Length > 0 && !char.IsWhiteSpace(words[^1]))
                                {
                                    --words.Length;
                                }
                            }
                            return true;
                        }
                    }
                    return true;
                }
            }
            if (parent == cursor.Parent)
            {
                return true;
            }

            bool Excluded(XElement element) => element.Name.Namespace != ns || element.Attribute("hidden") != null ||
                string.Equals((string?)element.Attribute("aria-hidden"), "true", StringComparison.OrdinalIgnoreCase) ||
                element.Attribute("style") != null;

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
