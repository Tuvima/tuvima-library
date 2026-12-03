using MediaEngine.Api.Services.Playback;
using MediaEngine.Domain.Models;

namespace MediaEngine.Api.Tests;

/// <summary>Video player issue 1480: the sound tracks of a file carry what tells them apart (channel layout, bitrate) when the probe recorded it.</summary>
public sealed class PlaybackAudioTrackTests
{
    [Fact]
    public void TheFirstSoundTrackCarriesTheProbedChannelsAndBitrate_TheOthersDoNotBorrowThem()
    {
        var probe = new MediaProbeResult
        {
            AudioStreams = [new(0, "eac3", "eng", true), new(1, "eac3", "eng", false)],
            Channels = 6,
            AudioBitrate = 768,
        };

        var tracks = PlaybackCapabilitiesService.BuildAudioTracks(probe);

        Assert.Equal(2, tracks.Count);
        Assert.Equal(6, tracks[0].Channels);
        Assert.Equal(768, tracks[0].BitrateKbps);
        Assert.Null(tracks[1].Channels);
        Assert.Null(tracks[1].BitrateKbps);
        Assert.Equal("eac3", tracks[1].Codec);
    }

    [Fact]
    public void AFileWhoseProbeRecordedNoChannels_ListsTracksWithoutThem()
    {
        var probe = new MediaProbeResult { AudioStreams = [new(0, "aac", "eng", true)] };

        var track = Assert.Single(PlaybackCapabilitiesService.BuildAudioTracks(probe));

        Assert.Null(track.Channels);
        Assert.Null(track.BitrateKbps);
    }

    [Fact]
    public void AProbeWithoutPerStreamData_StillDescribesTheOneTrackItKnows()
    {
        var probe = new MediaProbeResult { AudioCodec = "ac3", AudioLanguage = "eng", Channels = 6, AudioBitrate = 448 };

        var track = Assert.Single(PlaybackCapabilitiesService.BuildAudioTracks(probe));

        Assert.Equal(6, track.Channels);
        Assert.Equal(448, track.BitrateKbps);
    }
}
