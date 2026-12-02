using MediaEngine.Application.Reading;

namespace MediaEngine.Application.Tests;

/// <summary>Pins how the page reader's limits are read from <c>config/reader.json</c> (pinned before the Reading area moved, health pass WP26).</summary>
public sealed class ReaderConfigurationProviderTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "tuvima-reader-config-" + Guid.NewGuid().ToString("N"));

    public ReaderConfigurationProviderTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void NoConfigFolderOrNoFile_GivesTheBuiltInValues()
    {
        Assert.Equal(160, new ReaderConfigurationProvider(() => null).Current.Comic.ThumbnailWidth);
        Assert.Equal(6000, new ReaderConfigurationProvider(() => _directory).Current.Comic.MaxEntries);
    }

    [Fact]
    public void AFileWithComments_OverridesTheBuiltInValues()
    {
        File.WriteAllText(Path.Combine(_directory, "reader.json"), """
            {
              // fewer pages
              "comic": { "widths": [200, 400], "thumbnail_width": 100, "max_entries": 10, "max_page_megabytes": 5, "max_page_megapixels": 20, "max_unpacked_megabytes": 50, "cache_size_mb": 8 },
            }
            """);

        var comic = new ReaderConfigurationProvider(() => _directory).Current.Comic;

        Assert.Equal([200, 400], comic.Widths);
        Assert.Equal(100, comic.ThumbnailWidth);
        Assert.Equal(10, comic.MaxEntries);
    }

    [Fact]
    public void ABrokenFileOrAZeroLimit_FallsBackToTheBuiltInValues()
    {
        var path = Path.Combine(_directory, "reader.json");
        File.WriteAllText(path, "{ not json");
        Assert.Equal(6000, new ReaderConfigurationProvider(() => _directory).Current.Comic.MaxEntries);

        File.WriteAllText(path, """{ "comic": { "max_entries": 0 } }""");
        Assert.Equal(6000, new ReaderConfigurationProvider(() => _directory).Current.Comic.MaxEntries);
    }

    [Fact]
    public void AChangedFile_IsReadAgain()
    {
        var path = Path.Combine(_directory, "reader.json");
        File.WriteAllText(path, """{ "comic": { "max_entries": 11 } }""");
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var provider = new ReaderConfigurationProvider(() => _directory);
        Assert.Equal(11, provider.Current.Comic.MaxEntries);

        File.WriteAllText(path, """{ "comic": { "max_entries": 12 } }""");
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));

        Assert.Equal(12, provider.Current.Comic.MaxEntries);
    }
}
