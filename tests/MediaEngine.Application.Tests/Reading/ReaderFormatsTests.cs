using MediaEngine.Application.Reading;


namespace MediaEngine.Application.Tests;

/// <summary>Which reader opens a file: pinned before the helper moved out of the connection point (health pass WP19 close-out, D8).</summary>
public sealed class ReaderFormatsTests
{
    [Theory]
    [InlineData("/library/comics/issue-1.cbz", "comic")]
    [InlineData("/library/comics/issue-1.CBR", "comic")]
    [InlineData("/library/comics/issue-1.cb7", "comic")]
    [InlineData("/library/books/novel.epub", "epub")]
    [InlineData("/library/books/Novel.EPUB", "epub")]
    [InlineData("/library/books/manual.pdf", "pdf")]
    [InlineData("/library/music/song.mp3", "unsupported")]
    [InlineData("relative/issue-1.cbz", "unsupported")]
    [InlineData("", "unsupported")]
    [InlineData(null, "unsupported")]
    public void ReaderFormatOf_NamesTheReaderForTheFileExtension(string? path, string expected)
    {
        Assert.Equal(expected, ReaderFormats.ReaderFormatOf(path));
    }
}
