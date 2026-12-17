using MediaEngine.Api.DevSupport;
using MediaEngine.Application.LocalAssets.Ocr;

namespace MediaEngine.Api.Tests;

public sealed class BaselineSampleGeneratorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima_baseline_samples_{Guid.NewGuid():N}");

    public BaselineSampleGeneratorTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A scanner may still hold a temp file; the next test run's unique folder name keeps runs apart.
        }
    }

    [Fact]
    public async Task ExpandedLibrary_ContainsRecurringPeopleAndCorrespondentsAcrossYears()
    {
        var samples = ViewDensityFixtures.Timeline().ToArray();
        Assert.Equal(920, samples.Length);
        Assert.Equal(11, samples.Select(x => x.Sample.CapturedAt.Year).Distinct().Count());
        foreach (var id in Enumerable.Range(0, 16))
        {
            var visits = samples.Where(x => x.People.Contains(id)).Select(x => x.Sample).ToArray();
            Assert.True(visits.Select(x => x.City).Distinct().Count() >= 3);
            Assert.True(visits.Select(x => x.CapturedAt.Year).Distinct().Count() >= 5);
        }
        var files = await BaselineSampleGenerator.GenerateAsync(_root, expanded: true);
        Assert.Equal(1000, files.Count(f => f.Path.StartsWith("personal_photos/", StringComparison.Ordinal)));
        Assert.Equal(100, files.Count(f => f.Path.StartsWith("personal_videos/", StringComparison.Ordinal)));
        Assert.Equal(200, files.Count(f => f.Path.StartsWith("documents/", StringComparison.Ordinal)));
        var manifest = await File.ReadAllTextAsync(Path.Combine(_root, "view-answers.json"));
        Assert.Contains("PixelOnly", manifest);
        Assert.Contains("Juniper Bank", manifest);
        var jpg = await File.ReadAllBytesAsync(Path.Combine(_root, "personal_photos/Timeline/capture-0001.jpg"));
        Assert.Contains("Exif", System.Text.Encoding.ASCII.GetString(jpg, 0, 200));
        using var photo = SkiaSharp.SKBitmap.Decode(jpg);
        Assert.Equal(800, photo.Width);
    }

    [Fact]
    public async Task GenerateAsync_WritesIdenticalBytesAndFileTimesOnEveryRun()
    {
        var first = await BaselineSampleGenerator.GenerateAsync(Path.Combine(_root, "first"));
        var second = await BaselineSampleGenerator.GenerateAsync(Path.Combine(_root, "second"));

        Assert.Equal(first, second);
        foreach (var file in second.Where(file => !file.Path.StartsWith("personal_photos/", StringComparison.Ordinal)))
        {
            Assert.Equal(BaselineSampleGenerator.FileTimeUtc, File.GetLastWriteTimeUtc(Path.Combine(_root, "second", file.Path)));
        }
    }

    [Fact]
    public async Task GeneratedSeries_SurvivesTheProductionEpubReader()
    {
        var samples = Path.Combine(_root, "series");
        await BaselineSampleGenerator.GenerateAsync(samples);
        var processor = new MediaEngine.Processors.Processors.EpubProcessor();
        var result = await processor.ProcessAsync(Path.Combine(samples, "books", "The Sea of Monsters.epub"));
        Assert.Contains(result.Claims, c => c.Key == "series" && c.Value == "Percy Jackson and the Olympians");
        Assert.Contains(result.Claims, c => c.Key == "series_position" && c.Value == "2");
    }

    [Fact]
    public async Task AudiobookFixturesContainPlayableAudioBeyondTheId3Header()
    {
        var path = Path.Combine(_root, "audio.mp3");
        await File.WriteAllBytesAsync(path, Mp3Builder.Create("Test", "Writer", narrator: "Reader"));
        using var file = TagLib.File.Create(path);
        Assert.True(file.Properties.Duration >= TimeSpan.FromSeconds(2));
        Assert.Equal("Test", file.Tag.Title);
    }

    [Fact]
    public async Task GenerateAsync_CoversEveryMediaFolderIncludingBothPdfs()
    {
        var files = await BaselineSampleGenerator.GenerateAsync(Path.Combine(_root, "samples"));

        foreach (var folder in BaselineSampleGenerator.Folders)
        {
            Assert.Contains(files, file => file.Path.StartsWith(folder + "/", StringComparison.Ordinal));
        }

        Assert.Contains(files, file => file.Path == "books/" + BaselineSampleGenerator.TextPdfName);
        Assert.Contains(files, file => file.Path == "books/" + BaselineSampleGenerator.ScannedPdfName);
        Assert.Contains(files, file => file.Path.EndsWith(".epub", StringComparison.Ordinal));
        Assert.Contains(files, file => file.Path.EndsWith(".cbz", StringComparison.Ordinal));
        Assert.Contains(files, file => file.Path == "books/The Sea of Monsters.epub");
        Assert.Contains(files, file => file.Path == "books/Wrath of the Triple Goddess.epub");
        Assert.Equal(6, files.Count(file => file.Path.StartsWith("music/Eminem - 0", StringComparison.Ordinal) && file.Path.EndsWith(".flac", StringComparison.Ordinal)));
        Assert.Equal(3, files.Count(file => file.Path.StartsWith("tv/Cowboy Bebop (", StringComparison.Ordinal)));
        Assert.Contains(files, file => file.Path == "movies/8 Mile (2002).en.srt");
        Assert.Contains(files, file => file.Path == "comics/Daredevil (1964) 16.cbz");
        Assert.Contains(files, file => file.Path.EndsWith(".flac", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GenerateAsync_RefusesAFolderThatAlreadyHoldsFiles()
    {
        var existing = Path.Combine(_root, "real-media");
        Directory.CreateDirectory(existing);
        await File.WriteAllTextAsync(Path.Combine(existing, "keep.epub"), "original");

        await Assert.ThrowsAsync<InvalidOperationException>(() => BaselineSampleGenerator.GenerateAsync(existing));

        Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(existing, "keep.epub")));
        Assert.Single(Directory.EnumerateFileSystemEntries(existing));
    }

    [Fact]
    public void Pdfs_AreByteIdenticalBetweenBuilds()
    {
        Assert.Equal(BaselineSampleGenerator.TextLayerPdf(), BaselineSampleGenerator.TextLayerPdf());
        Assert.Equal(BaselineSampleGenerator.ScannedPdf(), BaselineSampleGenerator.ScannedPdf());
    }

    [Fact]
    public void ScannedPdf_HasNoTextLayerAndTheTextPdfDoes()
    {
        var scanned = Path.Combine(_root, "scanned.pdf");
        var text = Path.Combine(_root, "text.pdf");
        File.WriteAllBytes(scanned, BaselineSampleGenerator.ScannedPdf());
        File.WriteAllBytes(text, BaselineSampleGenerator.TextLayerPdf());

        var scannedLayers = PdfPageSelection.ReadTextLayers(scanned, 10, CancellationToken.None);
        var textLayers = PdfPageSelection.ReadTextLayers(text, 10, CancellationToken.None);

        Assert.Equal(1, scannedLayers.PageCount);
        Assert.Equal(0, scannedLayers.Pages.Sum(page => page.NonWhitespaceCharacters));
        Assert.Equal([1], PdfPageSelection.PagesNeedingOcr(scannedLayers.Pages, minimumCharacters: 20));
        Assert.Equal(1, textLayers.PageCount);
        Assert.True(textLayers.Pages.Sum(page => page.NonWhitespaceCharacters) > 100);
        Assert.Empty(PdfPageSelection.PagesNeedingOcr(textLayers.Pages, minimumCharacters: 20));
    }

    [Fact]
    public void EpubAndCbz_AreByteIdenticalBetweenBuilds()
    {
        Assert.Equal(
            EpubBuilder.Create("Dune", "Frank Herbert", "9780441013593", 1965, "Spice."),
            EpubBuilder.Create("Dune", "Frank Herbert", "9780441013593", 1965, "Spice."));
        Assert.Equal(
            CbzBuilder.Create("Saga Chapter One", "Brian K. Vaughan", "Saga", 1, 2012),
            CbzBuilder.Create("Saga Chapter One", "Brian K. Vaughan", "Saga", 1, 2012));
    }
}
