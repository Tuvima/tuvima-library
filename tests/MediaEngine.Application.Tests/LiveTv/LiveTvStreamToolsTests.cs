using MediaEngine.Application.LiveTv;
using MediaEngine.Contracts.Playback;
using MediaEngine.Storage.LiveTv;

namespace MediaEngine.Application.Tests.LiveTv;

/// <summary>What the Engine tells FFmpeg to do for a live stream, how it reads what a stream holds, and how a recording's file is named.</summary>
public sealed class LiveTvStreamToolsTests
{
    private static LiveStreamPlan Plan(bool copyVideo, bool copyAudio, int? maxHeight = null, string audio = "aac", int channels = 2) =>
        new(copyVideo ? PlaybackRungs.Repackage : PlaybackRungs.EncodePicture, "code", copyVideo, copyAudio, audio, channels, maxHeight, new PlaybackPathDto());

    private static LiveStreamRun Run(LiveStreamPlan plan, string address = "http://192.168.1.40:5004/auto/v7.1") =>
        new(address, plan, Path.Combine("live", "abc"), 4, 1800);

    [Fact]
    public void ACopiedStream_IsCutIntoPieces_KeepingTheNewestWindow_WithoutEncodingAnything()
    {
        var arguments = FfmpegLiveStreamPackager.BuildArguments(Run(Plan(copyVideo: true, copyAudio: true)));

        Assert.Equal("copy", arguments[arguments.ToList().IndexOf("-c:v") + 1]);
        Assert.Equal("copy", arguments[arguments.ToList().IndexOf("-c:a") + 1]);
        Assert.Equal("4", arguments[arguments.ToList().IndexOf("-hls_time") + 1]);
        Assert.Equal("1800", arguments[arguments.ToList().IndexOf("-hls_list_size") + 1]);
        Assert.Contains("delete_segments", arguments[arguments.ToList().IndexOf("-hls_flags") + 1], StringComparison.Ordinal);
        Assert.DoesNotContain("libx264", arguments);
        Assert.EndsWith("index.m3u8", arguments[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void AnEncodedStream_IsDeinterlaced_CappedInHeightNeverStretched_AndKeyframedForTheSegments()
    {
        var arguments = FfmpegLiveStreamPackager.BuildArguments(Run(Plan(copyVideo: false, copyAudio: false, maxHeight: 720, audio: "ac3", channels: 6)));

        var list = arguments.ToList();
        Assert.Equal("libx264", list[list.IndexOf("-c:v") + 1]);
        Assert.Contains("min(ih,720)", list[list.IndexOf("-vf") + 1], StringComparison.Ordinal);
        Assert.Contains("yadif", list[list.IndexOf("-vf") + 1], StringComparison.Ordinal);
        Assert.Contains("n_forced*4", list[list.IndexOf("-force_key_frames") + 1], StringComparison.Ordinal);
        Assert.Equal("ac3", list[list.IndexOf("-c:a") + 1]);
        Assert.Equal("640k", list[list.IndexOf("-b:a") + 1]);
        Assert.Equal("6", list[list.IndexOf("-ac") + 1]);
    }

    [Fact]
    public void AnHttpStream_IsReconnected_AndAFileOrUdpStreamIsNot()
    {
        var http = FfmpegLiveStreamPackager.BuildArguments(Run(Plan(true, true)));
        var udp = FfmpegLiveStreamPackager.BuildArguments(Run(Plan(true, true), "udp://239.0.0.1:1234"));

        Assert.Contains("-reconnect", http);
        Assert.DoesNotContain("-reconnect", udp);
    }

    [Fact]
    public void AnErrorFromTheTool_NeverCarriesTheStreamsAddressOrItsLogin()
    {
        const string address = "http://provider.example:8080/live/shy/hunter2secret/101.ts?token=abc";

        var cleaned = FfmpegLiveStreamPackager.Redact($"Connection to {address} failed; retrying http://provider.example:8080/live/shy/hunter2secret/101.ts?token=abc", address);

        Assert.DoesNotContain("hunter2secret", cleaned, StringComparison.Ordinal);
        Assert.DoesNotContain("token=abc", cleaned, StringComparison.Ordinal);
        Assert.Contains("[address]", cleaned, StringComparison.Ordinal);
    }

    [Fact]
    public void WhatFfprobeSays_BecomesThePictureAndSoundTheLadderNeeds()
    {
        const string json = """
            {"streams":[
              {"codec_type":"audio","codec_name":"ac3","channels":6},
              {"codec_type":"video","codec_name":"mpeg2video","width":1920,"height":1080,"pix_fmt":"yuv420p"},
              {"codec_type":"audio","codec_name":"aac","channels":2}]}
            """;

        var probe = FfprobeLiveStreamProbe.Parse(json)!;

        Assert.Equal("mpeg2video", probe.VideoCodec);
        Assert.Equal(1080, probe.Height);
        Assert.Equal("ac3", probe.AudioCodec);
        Assert.Equal(6, probe.Channels);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"streams\":[{\"codec_type\":\"audio\",\"codec_name\":\"aac\"}]}")]
    [InlineData("{\"streams\":{}}")]
    public void AStreamWithNoPicture_OrAnAnswerThatIsNotJson_IsReadAsNothing(string json) =>
        Assert.Null(FfprobeLiveStreamProbe.Parse(json));

    private static LiveTvRecording Recording(string title, int? season = null, int? episode = null, string? subtitle = null) => new()
    {
        Title = title,
        Subtitle = subtitle,
        SeasonNumber = season,
        EpisodeNumber = episode,
        ProgramStartsAt = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero),
    };

    [Fact]
    public void AnEpisode_IsNamedForTheShowSeasonAndEpisode_SoTheLibraryRecognisesItAsTv_AndCarriesTheInProgressEnding()
    {
        var path = RecordingFileNamer.PathFor(Path.Combine("tv", "recordings"), Recording("Evening News", 2, 4, "Top stories"), _ => false);

        Assert.Equal(Path.Combine("tv", "recordings", "Evening News", "Evening News - S02E04 - Top stories.ts.recording"), path);
    }

    [Fact]
    public void AShowWithNoEpisodeNumbers_IsNamedForTheDayItAired()
    {
        var recording = Recording("Late Show");

        var path = RecordingFileNamer.PathFor("recordings", recording, _ => false);

        var day = recording.ProgramStartsAt.ToLocalTime().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        Assert.EndsWith($"Late Show - {day}.ts.recording", path, StringComparison.Ordinal);
    }

    [Fact]
    public void ATitleWithCharactersAFileCannotHold_IsCleaned_AndAFileThatExistsGetsANumber()
    {
        var recording = Recording("Who? / What: Now", 1, 1);

        var first = RecordingFileNamer.PathFor("recordings", recording, _ => false);
        var taken = RecordingFileNamer.PathFor("recordings", recording, path => path.EndsWith("S01E01.ts.recording", StringComparison.Ordinal));

        // The show and the file are each one level, whatever the title held: a slash in a title never makes a folder.
        Assert.Equal(2, Path.GetRelativePath("recordings", first).Split(Path.DirectorySeparatorChar).Length);
        Assert.DoesNotContain(Path.GetInvalidFileNameChars(), invalid => Path.GetFileName(first).Contains(invalid));
        Assert.EndsWith("(2).ts.recording", taken, StringComparison.Ordinal);
    }

    [Fact]
    public void AFinishedFile_LosesTheInProgressEnding_AndNeverReplacesOneThatIsThere()
    {
        var inProgress = Path.Combine("recordings", "Show", "Show - S01E01.ts.recording");

        var finished = RecordingFileNamer.FinishedPath(inProgress, _ => false);
        var taken = RecordingFileNamer.FinishedPath(inProgress, path => path.EndsWith("S01E01.ts", StringComparison.Ordinal));

        Assert.Equal(Path.Combine("recordings", "Show", "Show - S01E01.ts"), finished);
        Assert.Equal(Path.Combine("recordings", "Show", "Show - S01E01 (2).ts"), taken);
    }

    [Fact]
    public void ADifferentEpisodeOfTheSameShow_HasADifferentKey_AndARepeatHasTheSame()
    {
        var one = new LiveTvGuideEntry { Title = "Mystery", SeasonNumber = 1, EpisodeNumber = 1, StartsAt = DateTimeOffset.UnixEpoch };
        var repeat = new LiveTvGuideEntry { Title = "Mystery", SeasonNumber = 1, EpisodeNumber = 1, StartsAt = DateTimeOffset.UnixEpoch.AddDays(3) };
        var two = new LiveTvGuideEntry { Title = "Mystery", SeasonNumber = 1, EpisodeNumber = 2, StartsAt = DateTimeOffset.UnixEpoch.AddDays(1) };
        var bySubtitle = new LiveTvGuideEntry { Title = "Mystery", Subtitle = "The  Pilot", StartsAt = DateTimeOffset.UnixEpoch };

        Assert.Equal(LiveTvKeys.ProgramKey(one), LiveTvKeys.ProgramKey(repeat));
        Assert.NotEqual(LiveTvKeys.ProgramKey(one), LiveTvKeys.ProgramKey(two));
        Assert.Equal("sub:the pilot", LiveTvKeys.ProgramKey(bySubtitle));
        Assert.Equal(LiveTvKeys.TitleKey("  The   Mystery "), LiveTvKeys.TitleKey("the mystery"));
    }
}
