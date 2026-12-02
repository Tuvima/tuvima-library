using MediaEngine.Application.PlayerConveniences;

namespace MediaEngine.Application.Tests;

/// <summary>Audio files beside a video appear as extra audio tracks (spec player-conveniences D7).</summary>
public sealed class ExternalAudioFinderTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "tuvima-extaudio-" + Guid.NewGuid().ToString("N"));

    public ExternalAudioFinderTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void AnAudioFileWithTheVideosName_IsOfferedWithItsLanguage()
    {
        var video = Touch("Movie.mkv");
        Touch("Movie.en.ac3");

        var found = Assert.Single(ExternalAudioFinder.Find(video));

        Assert.Equal("Movie.en.ac3", found.FileName);
        Assert.Equal("English", found.Language);
        Assert.Equal("ac3", found.Codec);
        Assert.Null(found.Role);
    }

    [Fact]
    public void ACommentaryFile_IsMarkedAsCommentary()
    {
        var video = Touch("Movie.mkv");
        Touch("Movie.commentary.en.flac");

        var found = Assert.Single(ExternalAudioFinder.Find(video));

        Assert.Equal("commentary", found.Role);
        Assert.Equal("English", found.Language);
    }

    [Fact]
    public void FilesOfOtherVideosAndOtherKinds_AreNotOffered()
    {
        var video = Touch("Movie.mkv");
        Touch("Movie 2.en.ac3");
        Touch("Other.en.ac3");
        Touch("Movie.en.srt");
        Touch("Movie.nfo");

        Assert.Empty(ExternalAudioFinder.Find(video));
    }

    [Fact]
    public void NoMoreThanTheLimitIsOffered()
    {
        var video = Touch("Movie.mkv");
        for (var i = 0; i < ExternalAudioFinder.MaxFiles + 3; i++)
        {
            Touch($"Movie.{i:00}.ac3");
        }

        Assert.Equal(ExternalAudioFinder.MaxFiles, ExternalAudioFinder.Find(video).Count);
    }

    [Fact]
    public void AVideoWithNoFolderOrNoPath_HasNoExternalAudio()
    {
        Assert.Empty(ExternalAudioFinder.Find(null));
        Assert.Empty(ExternalAudioFinder.Find(Path.Combine(_folder, "missing", "Movie.mkv")));
    }

    private string Touch(string name)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, "x");
        return path;
    }
}
