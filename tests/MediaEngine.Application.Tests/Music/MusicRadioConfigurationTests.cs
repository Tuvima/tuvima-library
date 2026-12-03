using MediaEngine.Application.Music;

namespace MediaEngine.Application.Tests.Music;

/// <summary><c>config/music-radio.json</c>: tuned without a rebuild, and a missing or broken file never stops similar songs or radio.</summary>
public sealed class MusicRadioConfigurationTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"tuvima-music-config-{Guid.NewGuid():N}");

    public MusicRadioConfigurationTests() => Directory.CreateDirectory(_folder);

    private MusicRadioConfigurationProvider Provider() => new(() => _folder);

    private void Write(string json) => File.WriteAllText(Path.Combine(_folder, "music-radio.json"), json);

    [Fact]
    public void AMissingFile_GivesTheBuiltInValues()
    {
        var current = Provider().Current;

        Assert.Equal(10, current.Radio.BatchSize);
        Assert.Equal(0.40, current.Similarity.Weights.Genre);
        Assert.Equal(25, current.Analysis.BatchSize);
        Assert.Equal("https://de1.api.radio-browser.info", current.InternetRadio.DirectoryUrls[0]);
    }

    [Fact]
    public void AValueInTheFile_IsUsed_AndReadAgainWhenTheFileChanges()
    {
        Write("{\"radio\":{\"batch_size\":4}}");
        var provider = Provider();
        Assert.Equal(4, provider.Current.Radio.BatchSize);

        Write("{\"radio\":{\"batch_size\":7}}");
        File.SetLastWriteTimeUtc(Path.Combine(_folder, "music-radio.json"), DateTime.UtcNow.AddMinutes(1));

        Assert.Equal(7, provider.Current.Radio.BatchSize);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("{\"radio\":{\"batch_size\":0}}")]
    [InlineData("{\"similarity\":{\"minimum_score\":2}}")]
    [InlineData("{\"similarity\":{\"weights\":{\"genre\":0,\"mood\":0,\"artist\":0,\"era\":0,\"album\":0}}}")]
    [InlineData("{\"internet_radio\":{\"directory_urls\":[\"http://insecure.example\"]}}")]
    [InlineData("{\"internet_radio\":{\"directory_urls\":[]}}")]
    public void ABrokenFile_OrAValueOutOfRange_FallsBackToTheBuiltInValues(string json)
    {
        Write(json);

        var current = Provider().Current;

        Assert.Equal(10, current.Radio.BatchSize);
        Assert.Equal(0.08, current.Similarity.MinimumScore);
        Assert.Equal(3, current.InternetRadio.DirectoryUrls.Count);
    }

    [Fact]
    public void TheFileInTheRepository_IsUsable_AndMatchesTheBuiltInValues()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "config", "music-radio.json")))
        {
            root = Path.GetDirectoryName(root);
        }

        Assert.NotNull(root);
        var shipped = new MusicRadioConfigurationProvider(() => Path.Combine(root!, "config")).Current;

        Assert.Equal(0.08, shipped.Similarity.MinimumScore);
        Assert.Equal(25, shipped.Analysis.BatchSize);
        Assert.Equal(10, shipped.Radio.BatchSize);
        Assert.Equal(30, shipped.InternetRadio.SearchLimit);
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); }
        catch (IOException) { }
    }
}
