using System.IO.Compression;
using System.Xml.Linq;

namespace MediaEngine.Application.Reading;

internal sealed record KoboAnchor(string Chapter, string File, string SpineId, string Id, string Path, string Text)
{
    internal string Point => $"epubcfi({Path}:0)";
    internal bool ValidOffset(int offset) => offset >= 0 && offset <= Text.Length &&
        (offset == Text.Length || !char.IsLowSurrogate(Text[offset]));
}

internal sealed partial record KoReaderEpubPoint
{
    // Build the map against the untouched XML. Inject wrappers only in the delivery copy.
    // One span per text run preserves inline formatting and avoids language-dependent segmentation.
    internal static List<KoboAnchor> KoboSpine(Stream source, Stream? destination, CancellationToken ct)
    {
        source.Position = 0;
        using var zip = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
        var (opf, items, entries, _) = ReadSpine(zip) ?? throw new InvalidDataException();
        if (zip.GetEntry("META-INF/encryption.xml") != null ||
            zip.Entries.Sum(e => e.Length) > 192L * 1024 * 1024 ||
            zip.Entries.Select(e => e.FullName).Distinct(StringComparer.Ordinal).Count() != zip.Entries.Count)
        {
            throw new InvalidDataException();
        }
        var chapters = new Dictionary<string, (string Href, string SpineId, int Index)>(StringComparer.Ordinal);
        for (var i = 0; i < items.Length; i++)
        {
            var id = (string?)items[i].Attribute("idref") ?? throw new InvalidDataException();
            var href = (string?)entries[id].Attribute("href") ?? throw new InvalidDataException();
            if (href.Contains("..", StringComparison.Ordinal) || href.IndexOfAny(['%', '#', ':', '?', '\\']) >= 0 ||
                href.StartsWith('/') || !chapters.TryAdd(opf[..(opf.LastIndexOf('/') + 1)] + href, (href, id, i + 1)))
            {
                throw new InvalidDataException();
            }
        }

        var anchors = new List<KoboAnchor>();
        using var output = destination == null ? null : new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);
        XNamespace ns = "http://www.w3.org/1999/xhtml";
        foreach (var entry in zip.Entries.OrderBy(e => e.FullName != "mimetype"))
        {
            ct.ThrowIfCancellationRequested();
            var name = entry.FullName;
            if (name.StartsWith('/') || name.Contains('\\') || name.Split('/').Contains(".."))
            {
                throw new InvalidDataException();
            }

            var copy = output?.CreateEntry(name, name == "mimetype" ? CompressionLevel.NoCompression : CompressionLevel.Fastest);
            if (copy != null)
            {
                copy.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
            }

            using var target = copy?.Open();
            if (!chapters.Remove(name, out var chapter))
            {
                if (target != null)
                {
                    using var original = entry.Open();
                    original.CopyTo(target);
                }
                continue;
            }

            var html = Load(zip, name);
            var body = html.Elements(ns + "body").Single();
            if (body.ElementsBeforeSelf().Single().Name != ns + "head" ||
                html.Descendants().Any(e => ((string?)e.Attribute("id"))?.StartsWith("kobo.", StringComparison.Ordinal) == true))
            {
                throw new InvalidDataException();
            }

            var number = 0;
            void Add(XElement element, string path, int depth)
            {
                if (depth > 64)
                {
                    throw new InvalidDataException();
                }

                if (element.Name.Namespace != ns || element.Name.LocalName is "script" or "style" or "template" or "noscript" ||
                    element.Attribute("hidden") != null || (string?)element.Attribute("aria-hidden") == "true")
                {
                    return;
                }

                var step = 0;
                var seenText = false;
                foreach (var node in element.Nodes().ToArray())
                {
                    if (node is XElement child)
                    {
                        step += 2;
                        seenText = false;
                        Add(child, $"{path}/{step}", depth + 1);
                    }
                    else if (node is XText text)
                    {
                        if (seenText)
                        {
                            throw new InvalidDataException();
                        }

                        seenText = true;
                        if (string.IsNullOrWhiteSpace(text.Value))
                        {
                            continue;
                        }

                        if (anchors.Count >= 100000)
                        {
                            throw new InvalidDataException();
                        }

                        var span = $"kobo.{++number}.1";
                        anchors.Add(new(chapter.Href, name, chapter.SpineId, span, $"{path}/{step + 1}", text.Value));
                        if (target != null)
                        {
                            text.ReplaceWith(new XElement(ns + "span", new XAttribute("class", "koboSpan"),
                                new XAttribute("id", span), text.Value));
                        }
                    }
                }
            }
            Add(body, $"/6/{chapter.Index * 2}!/4", 0);
            if (target != null)
            {
                html.Save(target, SaveOptions.DisableFormatting);
            }
        }
        if (chapters.Count != 0 || anchors.Count == 0)
        {
            throw new InvalidDataException();
        }

        return anchors;
    }
}
