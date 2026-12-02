using MediaEngine.Api.Services.Playback;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Models;

namespace MediaEngine.Api.Tests;

/// <summary>An audio file beside a video appears as an extra audio track of that video (spec player-conveniences D7), and only of that video.</summary>
public sealed class ExternalAudioTrackTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "tuvima-extaudio-api-" + Guid.NewGuid().ToString("N"));

    public ExternalAudioTrackTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static readonly IReadOnlyList<PlaybackTrackDto> OwnTrack = [new PlaybackTrackDto { Index = 0, Language = "en", Codec = "aac", Key = "a:0" }];

    [Fact]
    public void AnAudioFileWithTheVideosName_IsAddedAfterTheFilmsOwnSound()
    {
        var video = Touch("Movie.mkv");
        Touch("Movie.ja.ac3");

        var tracks = PlaybackCapabilitiesService.WithExternalAudio(OwnTrack, new MediaProbeResult { VideoCodec = "h264" }, video);

        Assert.Equal(2, tracks.Count);
        Assert.Equal("a:0", tracks[0].Key);
        var added = tracks[1];
        Assert.True(added.IsExternal);
        Assert.Equal("x:Movie.ja.ac3", added.Key);
        Assert.Equal("Japanese", added.Language);
        Assert.Equal("ac3", added.Codec);
        Assert.Equal(1, added.Index);
    }

    [Fact]
    public void TheTrackNeverCarriesTheFilesPath()
    {
        var video = Touch("Movie.mkv");
        Touch("Movie.en.flac");

        var added = PlaybackCapabilitiesService.WithExternalAudio(OwnTrack, new MediaProbeResult { VideoCodec = "h264" }, video)[1];

        Assert.DoesNotContain(_folder, added.DisplayName ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_folder, added.Key ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ANoneAudioFile_LeavesTheTracksAsTheyWere()
    {
        var video = Touch("Movie.mkv");
        Touch("Other.en.ac3");

        Assert.Same(OwnTrack, PlaybackCapabilitiesService.WithExternalAudio(OwnTrack, new MediaProbeResult { VideoCodec = "h264" }, video));
    }

    [Fact]
    public void AFileWithNoPicture_IsNotGivenExtraSound()
    {
        var song = Touch("Song.flac");
        Touch("Song.en.ac3");

        Assert.Same(OwnTrack, PlaybackCapabilitiesService.WithExternalAudio(OwnTrack, new MediaProbeResult(), song));
    }

    private string Touch(string name)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, "x");
        return path;
    }
}
