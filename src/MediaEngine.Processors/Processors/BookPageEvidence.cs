using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using MediaEngine.Domain;
using MediaEngine.Domain.Services;
using MediaEngine.Processors.Models;
using VersOne.Epub;

namespace MediaEngine.Processors.Processors;

/// <summary>
/// Fill gaps from short, labelled publication lines only. Do not persist or log page text.
/// ISBNs in bibliographies, lists of volumes or adverts do not identify this copy.
/// </summary>
internal static partial class BookPageEvidence
{
    private const int MaxChapterCharacters = 96 * 1024;

    internal static void AddFromEpub(EpubBook book, List<ExtractedClaim> claims, CancellationToken ct)
    {
        if (book.ReadingOrder is not { Count: > 0 } chapters)
        {
            return;
        }

        IEnumerable<string> PublicationPages()
        {
            foreach (var index in Enumerable.Range(0, Math.Min(3, chapters.Count))
                         .Union(Enumerable.Range(Math.Max(0, chapters.Count - 2), Math.Min(2, chapters.Count))))
            {
                ct.ThrowIfCancellationRequested();
                var markup = chapters[index].Content;
                if (string.IsNullOrWhiteSpace(markup) || markup.Length > MaxChapterCharacters)
                {
                    continue;
                }

                XDocument page;
                try
                {
                    var settings = new XmlReaderSettings
                    {
                        DtdProcessing = DtdProcessing.Ignore,
                        XmlResolver = null,
                        MaxCharactersInDocument = MaxChapterCharacters,
                    };
                    using var reader = XmlReader.Create(new StringReader(markup), settings);
                    while (reader.Read())
                    {
                        ct.ThrowIfCancellationRequested();
                        if (reader.Depth > 48)
                        {
                            throw new XmlException("Publication page exceeds the nesting limit.");
                        }
                    }
                    using var bounded = XmlReader.Create(new StringReader(markup), settings);
                    page = XDocument.Load(bounded);
                }
                catch (XmlException)
                {
                    // Optional evidence. A malformed XHTML page must never prevent ingestion.
                    continue;
                }

                var body = page.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "body");
                if (body is null)
                {
                    continue;
                }

                // Section headings delimit lists of other works on copyright pages.
                var lines = body.Descendants().Where(e => e.Name.LocalName is "p" or "li" or "div"
                        or "h1" or "h2" or "h3" or "h4" or "h5" or "h6")
                    .Where(e => !e.AncestorsAndSelf().Any(node => node.Name.LocalName is "aside" or "nav" or "footer"
                        || node.Attribute("hidden") is not null))
                    .Where(e => !e.Descendants().Any(node => node.Name.LocalName is "script" or "style" or "a"))
                    .Where(e => !e.Elements().Any(child => child.Name.LocalName is "p" or "div" or "ul" or "ol"))
                    .Take(100)
                    .Select(e => string.Concat(e.DescendantNodes().Select(n => n switch
                    {
                        XText text => text.Value,
                        XElement br when br.Name.LocalName == "br" => "\n",
                        _ => "",
                    })));
                yield return string.Join('\n', lines);
            }
        }

        Add(PublicationPages(), "epub", claims);
    }

    internal static void Add(IEnumerable<string> pages, string format, List<ExtractedClaim> claims)
    {
        var evidence = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        void Remember(string key, string value)
        {
            if (!evidence.TryGetValue(key, out var options))
            {
                evidence[key] = options = new(StringComparer.OrdinalIgnoreCase);
            }

            options.Add(value);
        }

        foreach (var page in pages)
        {
            if (!page.Contains('©') && !page.Contains("copyright", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var raw in page.Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (raw.Length > 180)
                {
                    continue;
                }

                var line = raw.Trim().Normalize().Replace('\u00a0', ' ').Replace('\u2011', '-');
                if (OtherTitles().IsMatch(line))
                {
                    break;
                }

                var match = IsbnLine().Match(line);
                if (match.Success)
                {
                    var prefix = match.Groups["prefix"].Value;
                    var suffix = match.Groups["suffix"].Value;
                    bool Applicable(string tag) => tag.Length == 0 || tag.Equals(format, StringComparison.OrdinalIgnoreCase)
                        || tag.Equals("ebook", StringComparison.OrdinalIgnoreCase) || tag.Equals("e-book", StringComparison.OrdinalIgnoreCase)
                        || tag.Equals("digital", StringComparison.OrdinalIgnoreCase);
                    if (Applicable(prefix) && Applicable(suffix)
                        && IsbnValidation.EditionNumbers(match.Groups["number"].Value) is { } numbers)
                    {
                        Remember(BridgeIdKeys.Isbn, numbers.Isbn13);
                    }

                    continue;
                }

                var detail = LabelledDetail().Match(line);
                if (detail.Success)
                {
                    var key = detail.Groups["label"].Value.ToLowerInvariant() switch
                    {
                        "original title" or "titre original" or "título original" or "titolo originale" or "originaltitel" => MetadataFieldConstants.OriginalTitle,
                        "translator" or "translated by" or "traduit par" or "traduction" or "traducción" or "übersetzung" or "traduzione" or "tradução" => MetadataFieldConstants.Translator,
                        "illustrator" or "illustrated by" or "illustrations" or "ilustraciones" or "illustrationen" or "illustrazioni" or "ilustrações" => MetadataFieldConstants.Illustrator,
                        "publisher" or "published by" or "éditeur" or "editorial" or "verlag" or "editore" or "editora" => MetadataFieldConstants.PublisherField,
                        "edition" or "édition" or "edición" or "auflage" or "edizione" or "edição" => "edition",
                        "imprint" => "imprint",
                        _ => null,
                    };
                    if (key is not null)
                    {
                        Remember(key, detail.Groups["value"].Value);
                    }
                }
                else if (EditionLine().IsMatch(line))
                {
                    Remember("edition", line);
                }
            }
        }

        foreach (var (key, options) in evidence)
        {
            if (options.Count == 1 && !claims.Any(c => c.Key == key))
            {
                claims.Add(ProcessorClaimFactory.Create(key, options.Single(), 0.80));
            }
        }
    }

    [GeneratedRegex(@"^(?:also (?:available|by)|other (?:titles|books)|bibliography|references|autres titres|du même auteur|bibliographie|otros títulos|bibliografía|weitere titel|literaturverzeichnis|altri titoli|bibliografia|outros títulos|volume \d+|related (?:books|titles))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OtherTitles();

    [GeneratedRegex(@"^(?:(?<prefix>[\w-]+) +)?ISBN(?:[- ](?:10|13))? *:? *(?<number>[0-9][0-9 -]{8,24}[0-9X])(?: *\((?<suffix>[\w-]+)\))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IsbnLine();

    [GeneratedRegex(@"^(?<label>[\p{L} ]{4,32}?)(?: *: *|(?<= by) +|(?<=traduit par) +)(?<value>[\p{L}\d][\p{L}\p{M}\d &.,'’()-]{1,100})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LabelledDetail();

    [GeneratedRegex(@"^(?:first|second|third|revised|expanded|[0-9]{1,2}(?:st|nd|rd|th)) (?:digital |e-?book |epub |pdf )?edition$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EditionLine();
}
