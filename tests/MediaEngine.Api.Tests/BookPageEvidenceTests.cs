#if DEBUG
using System.IO.Compression;
using MediaEngine.Api.DevSupport;
using MediaEngine.Application.LocalAssets;
using MediaEngine.Processors.Models;
using MediaEngine.Processors.Processors;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace MediaEngine.Api.Tests;

public sealed class BookPageEvidenceTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("tuvima-edition-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("Titre original", "Traduction", "Édition", "Autres titres")]
    [InlineData("Título original", "Traducción", "Edición", "Otros títulos")]
    [InlineData("Originaltitel", "Übersetzung", "Auflage", "Weitere Titel")]
    [InlineData("Titolo originale", "Traduzione", "Edizione", "Altri titoli")]
    [InlineData("Título original", "Tradução", "Edição", "Outros títulos")]
    public async Task Epub_UsesTranslatedPublicationLabelsAndStopsAtAdvertisements(
        string original, string translator, string edition, string advert)
    {
        var result = await ReadBook($"""
            <p>© 2026</p><p>{original}: Mist Roads</p><p>{translator}: Zoë Bell</p>
            <p>{edition}: 12</p><p>{advert}</p><p>ISBN 9780000000019</p>
            """);
        Assert.Equal("Mist Roads", Assert.Single(result.Claims, c => c.Key == "original_title").Value);
        Assert.Equal("Zoë Bell", Assert.Single(result.Claims, c => c.Key == "translator").Value);
        Assert.Equal("12", Assert.Single(result.Claims, c => c.Key == "edition").Value);
        Assert.DoesNotContain(result.Claims, c => c.Key == "isbn");
    }

    [Fact]
    public async Task Epub_UsesDigitalEditionAndShortLabelledFieldsOnly()
    {
        var result = await ReadBook("""
            <p>Copyright 2024</p><p>Print ISBN 978-0-00-000001-9</p>
            <p><b>eBook ISBN:</b> 978-0-00-000002-6</p>
            <p>First digital edition</p><p>Original title: Lanterns</p>
            <p>Traduit par Sam North</p><p>Imprint: Maple Lamp</p>
            <p>Illustrated by Rae Lake</p><p>Published by Other Press</p>
            <p>This private line should never become a claim.</p>
            """);
        Assert.Equal("9780000000026", Assert.Single(result.Claims, c => c.Key == "isbn").Value);
        Assert.Contains(result.Claims, c => c.Key == "original_title" && c.Value == "Lanterns");
        Assert.Contains(result.Claims, c => c.Key == "edition" && c.Value == "First digital edition");
        Assert.Contains(result.Claims, c => c.Key == "translator" && c.Value == "Sam North");
        Assert.Contains(result.Claims, c => c.Key == "illustrator" && c.Value == "Rae Lake");
        Assert.Contains(result.Claims, c => c.Key == "imprint" && c.Value == "Maple Lamp");
        Assert.Equal("Embedded Press", Assert.Single(result.Claims, c => c.Key == "publisher").Value);
        Assert.DoesNotContain(result.Claims, c => c.Value.Contains("private line", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("<p>ISBN 9780000000019</p>")]
    [InlineData("<p>Copyright</p><h2>Other titles</h2><p>ISBN 9780000000019</p>")]
    [InlineData("<p>Copyright</p><div><h3>Also by Mira Lake</h3><p>ISBN 9780000000019</p></div>")]
    [InlineData("<p>Copyright</p><p>Paperback ISBN 9780000000019</p>")]
    [InlineData("<p>Copyright</p><p>ISBN 9780000000019 (pdf)</p>")]
    [InlineData("<p>Copyright</p><p>Volume 1 ISBN 9780000000019</p><p>Volume 2 ISBN 9780000000026</p>")]
    [InlineData("<p>Copyright</p><p>Other titles</p><p>ISBN 9780000000019</p>")]
    [InlineData("<p>Copyright</p><p>ISBN 9780000000018</p>")]
    [InlineData("<p>Copyright</p><p>ISBN 9780000000019</p><p>ISBN 9780000000026</p>")]
    public async Task Epub_AbstainsOnInvalidOrUnrelatedEvidence(string contents)
    {
        Assert.DoesNotContain((await ReadBook(contents)).Claims, c => c.Key == "isbn");
    }

    [Fact]
    public async Task Epub_EmbeddedIdentifierTakesPrecedenceAndLargePagesAreSkipped()
    {
        const string page = "<p>© 2024</p><p>ISBN 9780000000019</p>";
        var result = await ReadBook(page, "9780000000026");
        Assert.Equal("9780000000026", Assert.Single(result.Claims, c => c.Key == "isbn").Value);
        var oversized = await ReadBook(page + new string('x', 100_000));
        Assert.DoesNotContain(oversized.Claims, c => c.Key == "isbn");
    }

    [Fact]
    public async Task Pdf_ReadsOnlyOpeningAndClosingPagesAndCountsAllPages()
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        for (var i = 1; i <= 8; i++)
        {
            var page = builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
            page.AddText("Copyright", 12, new PdfPoint(25, 700), font);
            if (i is 5 or 8)
            {
                page.AddText(i == 5 ? "ISBN 9780000000019" : "PDF ISBN 9780000000026", 12, new PdfPoint(25, 670), font);
            }
        }

        var path = Path.Combine(_root, "example.pdf");
        var original = builder.Build();
        await File.WriteAllBytesAsync(path, original);
        var result = await new PdfProcessor(new PdfBookPageReader()).ProcessAsync(path);
        Assert.Contains(result.Claims, c => c.Key == "page_count" && c.Value == "8");
        Assert.Equal("9780000000026", Assert.Single(result.Claims, c => c.Key == "isbn").Value);
        Assert.Equal(original, await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task Pdf_FolderSidecarDoesNotIdentifyUnrelatedBooks()
    {
        var path = Path.Combine(_root, "first.pdf");
        await File.WriteAllBytesAsync(path, BaselineSampleGenerator.ScannedPdf());
        const string metadata = "<package><identifier scheme='isbn'>9780000000019</identifier></package>";
        await File.WriteAllTextAsync(Path.Combine(_root, "metadata.opf"), metadata);
        var reader = new PdfProcessor(new PdfBookPageReader());
        Assert.Contains((await reader.ProcessAsync(path)).Claims, c => c.Key == "isbn");
        File.Copy(path, Path.Combine(_root, "second.pdf"));
        Assert.DoesNotContain((await reader.ProcessAsync(path)).Claims, c => c.Key == "isbn");
        await File.WriteAllTextAsync(Path.ChangeExtension(path, ".opf"), metadata);
        Assert.Contains((await reader.ProcessAsync(path)).Claims, c => c.Key == "isbn");
    }

    [Fact]
    public async Task Pdf_ScanAndMalformedBodyKeepTheExistingFilenameFallback()
    {
        var path = Path.Combine(_root, "example.pdf");
        var processor = new PdfProcessor(new PdfBookPageReader());
        foreach (var content in new[] { BaselineSampleGenerator.ScannedPdf(), "%PDF-1.7\n%%EOF"u8.ToArray() })
        {
            await File.WriteAllBytesAsync(path, content);
            var result = await processor.ProcessAsync(path);
            Assert.Contains(result.Claims, c => c.Key == "title" && c.Value == "example");
            Assert.DoesNotContain(result.Claims, c => c.Key == "isbn");
        }
    }

    private async Task<ProcessorResult> ReadBook(string contents, string isbn = "")
    {
        var path = Path.Combine(_root, "example.epub");
        await File.WriteAllBytesAsync(path, EpubBuilder.Create("Example", "Mira Lake", isbn, 2024, "Test", "Embedded Press"));
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            const string chapter = "OEBPS/chapter1.xhtml";
            archive.GetEntry(chapter)!.Delete();
            using var writer = new StreamWriter(archive.CreateEntry(chapter).Open());
            writer.Write($"<html xmlns=\"http://www.w3.org/1999/xhtml\"><head><title>Title</title></head><body>{contents}</body></html>");
        }

        var result = await new EpubProcessor().ProcessAsync(path);
        Assert.False(result.IsCorrupt, result.CorruptReason);
        return result;
    }
}
#endif
