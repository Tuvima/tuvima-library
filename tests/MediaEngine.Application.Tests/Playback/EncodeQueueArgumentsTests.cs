using System.Text.RegularExpressions;
using MediaEngine.Application.Playback;
using MediaEngine.Domain.Models;

namespace MediaEngine.Application.Tests;

/// <summary>Every offline copy is 8-bit H.264 with normal colour, however the source was mastered (issue 1490); a film copy is one small mobile or high version (mobile versions spec WP2).</summary>
public sealed class EncodeQueueArgumentsTests
{
    [Fact]
    public async Task OriginalRequiresCompatibleAudioAndCopiesEveryByte()
    {
        var facts = new MediaProbeResult { AudioCodec = "flac", Channels = 2 };
        Assert.True(EncodeQueueService.SupportsOriginal("album.FLAC", facts));
        Assert.False(EncodeQueueService.SupportsOriginal("album.mp3", facts));
        Assert.False(EncodeQueueService.SupportsOriginal("album.flac", facts with { VideoCodec = "h264" }));
        Assert.False(EncodeQueueService.SupportsOriginal("album.flac", facts with { Channels = 6 }));
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var input = Path.Combine(dir.FullName, "source.bin");
            var output = Path.Combine(dir.FullName, "copy.bin");
            var bytes = Enumerable.Range(0, 130001).Select(i => (byte)(i % 251)).ToArray();
            await File.WriteAllBytesAsync(input, bytes);
            await EncodeQueueService.CopyOriginalAsync(input, output, CancellationToken.None);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(output));
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Theory]
    [InlineData("audio-small", "-c:a aac -b:a 64k")]
    [InlineData("audio-mobile", "-c:a aac -b:a 96k")]
    [InlineData("audio-lossless", "-c:a flac")]
    public void AudioDownloadsRespectQuality(string profile, string encoder)
    {
        var args = EncodeQueueService.BuildArguments("in.flac", "out", profile);
        Assert.Contains(encoder, args);
        Assert.Contains("-vn", args);
        Assert.DoesNotContain("-c:v", args);
    }

    [Theory]
    [InlineData("audio-small")]
    [InlineData("audio-mobile")]
    public void AacDownloadsUseASampleAccurateMovieClock(string profile)
    {
        int[] rates = [96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350];
        var fallback = EncodeQueueService.BuildArguments("in.flac", "out.m4a", profile);
        Assert.Contains("-movie_timescale 28224000 ", fallback);
        foreach (var rate in rates)
        {
            var args = EncodeQueueService.BuildArguments("in.flac", "out.m4a", profile, new MediaProbeResult { SampleRate = rate });
            Assert.Contains($"-movie_timescale {rate} ", args);
            Assert.Equal(0, 28_224_000 % rate);
        }

        foreach (var rate in new int?[] { null, 0, -1, 12345, 192000 })
        {
            var args = EncodeQueueService.BuildArguments("in.flac", "out.m4a", profile, new MediaProbeResult { SampleRate = rate });
            Assert.Equal(fallback, args);
        }
    }

    [Theory]
    [InlineData("audio-mobile", 28224000)]
    [InlineData("audio-small", 44100)]
    public void MultipleTracksOnlyUseTheFirstRateWhenExplicitlyMapped(string profile, int clock)
    {
        var probe = new MediaProbeResult
        {
            SampleRate = 44100,
            AudioStreams = [new(0, "aac", "en", false), new(1, "aac", "es", true)],
        };
        var args = EncodeQueueService.BuildArguments("in.mkv", "out.m4a", profile, probe);
        Assert.Contains($"-movie_timescale {clock} ", args);
    }

    [Theory]
    [InlineData("audio-lossless")]
    [InlineData("mobile")]
    [InlineData("tv-adaptive-hls")]
    public void OtherCopiesLeaveTheMovieClockAlone(string profile)
    {
        var args = EncodeQueueService.BuildArguments("in.mkv", "out", profile, new MediaProbeResult { SampleRate = 44100 });
        Assert.DoesNotContain("-movie_timescale", args);
    }

    private static MediaProbeResult Source(string? transfer, string pixelFormat = "yuv420p10le", int height = 2160) => new()
    {
        Height = height,
        PixelFormat = pixelFormat,
        ColorTransfer = transfer,
    };

    private static MediaProbeResult Film(IReadOnlyList<MediaProbeAudioStream> audio, IReadOnlyList<EmbeddedSubtitleStream> subtitles) => new()
    {
        Height = 1080,
        PixelFormat = "yuv420p",
        ColorTransfer = "bt709",
        AudioStreams = audio,
        SubtitleStreams = subtitles,
    };

    private static int CountOf(string text, string pattern) => Regex.Matches(text, pattern).Count;

    [Theory]
    [InlineData("mobile", "scale=-2:480,format=yuv420p")]
    [InlineData("high", "scale=-2:1080,format=yuv420p")]
    [InlineData("mobile-small", "scale=-2:480,format=yuv420p")]
    [InlineData("mobile-standard", "scale=-2:480,format=yuv420p")]
    [InlineData("something-else", "scale=-2:720,format=yuv420p")]
    public void ACopyOfA10BitSdrFilm_IsForcedTo8Bit(string profile, string filter)
    {
        var args = EncodeQueueService.BuildArguments("in.mkv", "out.mp4", profile, Source("bt709"));

        Assert.Contains($"-vf {filter} ", args);
        Assert.DoesNotContain("-color_trc", args);
    }

    [Theory]
    [InlineData("smpte2084")]
    [InlineData("arib-std-b67")]
    public void ACopyOfAnHdrFilm_IsToneMappedAndTaggedAsOrdinaryColour(string transfer)
    {
        var args = EncodeQueueService.BuildArguments("in.mkv", "out.mp4", "mobile", Source(transfer));

        Assert.Contains(AdaptiveHlsService.BuildVideoFilter(480, transfer), args);
        Assert.Contains("tonemap=tonemap=hable", args);
        Assert.Contains("format=yuv420p", args);
        Assert.Contains("-color_primaries bt709 -color_trc bt709 -colorspace bt709", args);
    }

    [Fact]
    public void ACopyWhoseSourceIsNotKnown_StillComesOutAs8BitVideo()
    {
        var args = EncodeQueueService.BuildArguments("in.mkv", "out.mp4", "mobile");

        Assert.Contains("-vf scale=-2:480,format=yuv420p ", args);
    }

    [Fact]
    public void TheTvCopyOfA10BitFilm_KeepsItsSizeButIsForcedTo8Bit()
    {
        var args = EncodeQueueService.BuildArguments("in.mkv", "out.m3u8", "tv-adaptive-hls", Source("bt709"));

        Assert.Contains("-vf format=yuv420p ", args);
        Assert.DoesNotContain("scale=", args);
    }

    [Fact]
    public void TheTvCopyOfAnHdrFilm_IsToneMappedAtTheSourceHeight()
    {
        var args = EncodeQueueService.BuildArguments("in.mkv", "out.m3u8", "tv-adaptive-hls", Source("smpte2084", height: 1080));

        Assert.Contains(AdaptiveHlsService.BuildVideoFilter(1080, "smpte2084"), args);
        Assert.Contains("-color_trc bt709", args);
    }

    [Fact]
    public void AnAudioCopy_HasNoPictureArguments()
    {
        var args = EncodeQueueService.BuildArguments("in.mkv", "out.m4a", "audio-mobile", Source("smpte2084"));

        Assert.DoesNotContain("-vf", args);
        Assert.DoesNotContain("-color_trc", args);
    }

    [Fact]
    public void ACopyMadeWithTheAppleVideoEncoder_UsesABitrateAndTheSame8BitPicture()
    {
        var args = EncodeQueueService.BuildArguments("in.mkv", "out.mp4", "mobile", Source("smpte2084"), "h264_videotoolbox");

        Assert.Contains("-c:v h264_videotoolbox -b:v 700k", args);
        Assert.Contains("-profile:v main", args);
        Assert.DoesNotContain("-crf", args);
        Assert.DoesNotContain("-preset", args);
        Assert.Contains(AdaptiveHlsService.BuildVideoFilter(480, "smpte2084"), args);
    }

    [Fact]
    public void TheMobileCopy_Is480pWithA700KbpsCeilingAndStereoAudioAt96k()
    {
        var args = EncodeQueueService.BuildArguments("in.mkv", "out.mp4", "mobile", Source("bt709"));

        Assert.Contains("scale=-2:480", args);
        Assert.Contains("-maxrate 700k -bufsize 1400k", args);
        Assert.Contains("-c:a aac -ac 2 -b:a 96k", args);
        Assert.Contains("-movflags +faststart", args);
    }

    [Fact]
    public void TheHighCopy_Is1080pAtAbout2Point5GbAnHourWithStereoAudioAt128k()
    {
        var args = EncodeQueueService.BuildArguments("in.mkv", "out.mp4", "high", Source("bt709"));

        Assert.Contains("scale=-2:1080", args);
        Assert.Contains("-maxrate 5400k", args);
        Assert.Contains("-profile:v high", args);
        Assert.Contains("-c:a aac -ac 2 -b:a 128k", args);
    }

    [Theory]
    [InlineData("mobile")]
    [InlineData("high")]
    public void AFilmCopy_PutsAKeyframeEveryTwoSecondsSoVersionsLineUp(string profile)
    {
        var args = EncodeQueueService.BuildArguments("in.mkv", "out.mp4", profile, Source("bt709"));

        Assert.Contains("-force_key_frames \"expr:gte(t,n_forced*2)\"", args);
        Assert.Contains("-sc_threshold 0", args);
    }

    [Fact]
    public void AFilmCopy_KeepsExactlyOneAudioTrack_TheOneInTheProfilesLanguage()
    {
        var probe = Film(
            [
                new MediaProbeAudioStream(0, "ac3", "jpn", true, 6),
                new MediaProbeAudioStream(1, "ac3", "eng", false, 6),
                new MediaProbeAudioStream(2, "ac3", "eng", false, 2, "Director's commentary", IsCommentary: true),
            ],
            []);

        var args = EncodeQueueService.BuildArguments("in.mkv", "out.mp4", "mobile", probe, languages: new EncodeLanguages("English", "Japanese"));

        Assert.Equal(1, CountOf(args, @"-map 0:a"));
        Assert.Contains("-map 0:a:1 ", args);
        Assert.DoesNotContain("-map 0:a:0", args);
    }

    [Fact]
    public void AFilmCopyWhoseAudioIsNotKnown_StillMapsOneAudioTrack()
    {
        var args = EncodeQueueService.BuildArguments("in.mkv", "out.mp4", "mobile");

        Assert.Equal(1, CountOf(args, @"-map 0:a"));
    }

    [Fact]
    public void AFilmCopy_DropsPictureSubtitlesAndKeepsNoSubtitleStreamInTheVideo()
    {
        var probe = Film(
            [new MediaProbeAudioStream(0, "ac3", "eng", true, 6)],
            [
                new EmbeddedSubtitleStream(2, "hdmv_pgs_subtitle", "eng", false, false),
                new EmbeddedSubtitleStream(3, "dvd_subtitle", "fra", false, false),
            ]);

        var args = EncodeQueueService.BuildArguments("in.mkv", "out.mp4", "mobile", probe, languages: new EncodeLanguages("English", "English"));

        Assert.DoesNotContain("-map 0:2", args);
        Assert.DoesNotContain("-map 0:3", args);
        Assert.DoesNotContain("-map 0:s", args);
        Assert.DoesNotContain("-filter_complex", args);
        Assert.Contains(" -sn ", args);
    }

    [Fact]
    public void AFilmCopy_WritesTheTextSubtitlesOfTheProfileAndOriginalLanguagesBesideTheCopy()
    {
        var outputPath = Path.Combine("films", "Dune (2021) - Mobile.mp4");
        var probe = Film(
            [new MediaProbeAudioStream(0, "ac3", "eng", true, 6)],
            [
                new EmbeddedSubtitleStream(2, "subrip", "eng", false, false),
                new EmbeddedSubtitleStream(3, "ass", "fra", false, false),
                new EmbeddedSubtitleStream(4, "mov_text", "jpn", false, false),
            ]);

        var args = EncodeQueueService.BuildArguments("in.mkv", outputPath, "mobile", probe, languages: new EncodeLanguages("English", "Japanese"));

        Assert.Contains($"-map 0:2 -c:s webvtt -f webvtt \"{EncodeQueueService.SideSubtitlePath(outputPath, "eng")}\"", args);
        Assert.Contains($"-map 0:4 -c:s webvtt -f webvtt \"{EncodeQueueService.SideSubtitlePath(outputPath, "jpn")}\"", args);
        Assert.DoesNotContain("-map 0:3", args);
        Assert.EndsWith("Dune (2021) - Mobile.jpn.vtt\"", args);
    }

    [Fact]
    public void ASideSubtitle_IsNamedLikeTheCopyWithTheLanguageBeforeVtt()
    {
        var path = EncodeQueueService.SideSubtitlePath(Path.Combine("films", "Title (2020) - Mobile.mp4"), "eng");

        Assert.Equal(Path.Combine("films", "Title (2020) - Mobile.eng.vtt"), path);
    }

    [Fact]
    public void AForeignFilmWithOnlyAPictureSubtitleInTheProfileLanguage_HasThatSubtitleBurnedIn()
    {
        var probe = Film(
            [new MediaProbeAudioStream(0, "dts", "jpn", true, 6)],
            [new EmbeddedSubtitleStream(4, "hdmv_pgs_subtitle", "eng", false, false)]);

        var args = EncodeQueueService.BuildArguments("in.mkv", "out.mp4", "mobile", probe, languages: new EncodeLanguages("English", "Japanese"));

        Assert.Contains("-filter_complex \"[0:v:0][0:4]overlay[burned];[burned]scale=-2:480", args);
        Assert.Contains("-map \"[v]\"", args);
        Assert.DoesNotContain("-map 0:v:0?", args);
        Assert.DoesNotContain("-vf ", args);
        Assert.DoesNotContain("-map 0:4", args);
    }

    [Fact]
    public void AForeignFilmWithATextSubtitleInTheProfileLanguage_BurnsNothingIn()
    {
        var probe = Film(
            [new MediaProbeAudioStream(0, "dts", "jpn", true, 6)],
            [
                new EmbeddedSubtitleStream(3, "hdmv_pgs_subtitle", "eng", false, false),
                new EmbeddedSubtitleStream(4, "subrip", "eng", false, false),
            ]);

        var args = EncodeQueueService.BuildArguments("in.mkv", "out.mp4", "mobile", probe, languages: new EncodeLanguages("English", "Japanese"));

        Assert.DoesNotContain("-filter_complex", args);
        Assert.Contains("-map 0:4 -c:s webvtt", args);
    }

    [Fact]
    public void AFilmInTheProfilesOwnLanguage_BurnsNothingIn()
    {
        var probe = Film(
            [new MediaProbeAudioStream(0, "ac3", "eng", true, 6)],
            [new EmbeddedSubtitleStream(2, "hdmv_pgs_subtitle", "eng", false, false)]);

        var args = EncodeQueueService.BuildArguments("in.mkv", "out.mp4", "mobile", probe, languages: new EncodeLanguages("English", "English"));

        Assert.DoesNotContain("-filter_complex", args);
    }

    [Theory]
    [InlineData("mobile", 0.3, 0.45)]
    [InlineData("mobile-small", 0.3, 0.45)]
    [InlineData("mobile-standard", 0.3, 0.45)]
    [InlineData("high", 2.3, 2.7)]
    public void TheSizeSelfCheck_PutsEachFilmCopyNearItsTargetGigabytesAnHour(string profile, double low, double high)
    {
        var gigabytesPerHour = EncodeQueueService.EstimatedGigabytesPerHour(profile);

        Assert.InRange(gigabytesPerHour, low, high);
    }

    [Fact]
    public void APieceOfAFilmCopy_StartsAtItsOwnSecond_IsAsLongAsThePiece_AndHoldsNoSubtitleFile()
    {
        var probe = Film(
            [new MediaProbeAudioStream(0, "aac", "eng", true, 6)],
            [new EmbeddedSubtitleStream(3, "subrip", "eng", false, false)]);

        var args = EncodeQueueService.BuildFilmPieceArguments(
            "in.mkv", "part-0002.mp4.tmp", "mobile", 1200, 600, probe, "libx264", new EncodeLanguages("English", "English"));

        Assert.StartsWith("-y -ss 1200 -t 600 -i \"in.mkv\"", args);
        Assert.Contains("-force_key_frames \"expr:gte(t,n_forced*2)\"", args);
        Assert.Contains("-ac 2", args);
        Assert.Contains("-f mp4 \"part-0002.mp4.tmp\"", args);
        Assert.DoesNotContain("webvtt", args);
        Assert.DoesNotContain("-movflags", args);
        Assert.Contains("-sn", args);
    }

    [Fact]
    public void TheSubtitleFilesOfAFilmCopy_AreWrittenOnceForTheWholeFilm_BesideTheCopyWithItsName()
    {
        var probe = Film(
            [new MediaProbeAudioStream(0, "aac", "eng", true, 6)],
            [new EmbeddedSubtitleStream(3, "subrip", "eng", false, false)]);

        var args = EncodeQueueService.BuildSideSubtitleArguments("in.mkv", "/films/Dune (2021) - Mobile.mp4", probe, new EncodeLanguages("English", "English"));

        Assert.NotNull(args);
        Assert.StartsWith("-y -i \"in.mkv\"", args);
        Assert.Contains("-map 0:3 -c:s webvtt", args);
        Assert.Contains("Dune (2021) - Mobile.eng.vtt", args);
        Assert.DoesNotContain("-ss", args);
    }

    [Fact]
    public void AFilmWithNoTextSubtitle_NeedsNoSubtitleRun()
    {
        var probe = Film([new MediaProbeAudioStream(0, "aac", "eng", true, 6)], []);

        Assert.Null(EncodeQueueService.BuildSideSubtitleArguments("in.mkv", "out - Mobile.mp4", probe, new EncodeLanguages("English", "English")));
    }

    [Fact]
    public void APieceOfAnotherKindOfCopy_IsRefused()
    {
        Assert.Throws<ArgumentException>(() =>
            EncodeQueueService.BuildFilmPieceArguments("in.mkv", "p.tmp", "audio-mobile", 0, 600, null, "libx264", new EncodeLanguages(null, null)));
    }

    [Theory]
    [InlineData("mobile-small", "mobile")]
    [InlineData("Mobile-Standard", "mobile")]
    [InlineData(" mobile ", "mobile")]
    [InlineData("high", "high")]
    [InlineData("audio-mobile", "audio-mobile")]
    [InlineData("tv-adaptive-hls", "tv-adaptive-hls")]
    public void TheTwoRetiredFilmKeys_BecomeMobileAndNothingElseIsChanged(string key, string expected)
    {
        Assert.Equal(expected, EncodeProfiles.Normalize(key));
    }
}
