using Dapper;
using MediaEngine.Api.Services.Playback;
using MediaEngine.Application.Playback;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;
using MediaEngine.Storage.Playback;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Api.Tests;

/// <summary>A screen that cannot show a picture's HDR range gets the colours converted to SDR, on the graphics card when it can and the processor otherwise (hdr-and-surround spec D2, D6, Q1, Q2, WP3).</summary>
public sealed class PlaybackToneMapTests
{
    private static ClientCapabilitiesDto Screen(int schema = 2, bool supportsHdr = false, params string[] hdrFormats) =>
        new() { SchemaVersion = schema, SupportsHdr = supportsHdr, HdrFormats = hdrFormats };

    private static MediaProbeResult Picture(string hdrFormat, int? doviCompatibility = null, int? doviProfile = null) => new()
    {
        VideoCodec = "hevc",
        AudioCodec = "aac",
        Height = 2160,
        PixelFormat = "yuv420p10le",
        ColorTransfer = "smpte2084",
        HdrFormat = hdrFormat,
        DolbyVisionProfile = doviProfile,
        DolbyVisionBaseCompatibility = doviCompatibility,
    };

    // ── What each screen can show ────────────────────────────────────────────

    [Fact]
    public void AnHdr10Picture_OnAScreenThatMeasuredNoHdr_IsConverted() =>
        Assert.Equal("HDR10", HdrScreen.Need(Picture("HDR10"), Screen())?.Format);

    [Fact]
    public void AnHdr10Picture_OnAScreenThatShowsHdr10_IsLeftAlone() =>
        Assert.Null(HdrScreen.Need(Picture("HDR10"), Screen(hdrFormats: HdrScreen.Hdr10)));

    [Fact]
    public void AnHlgPicture_OnAScreenThatShowsOnlyHdr10_IsConverted() =>
        Assert.NotNull(HdrScreen.Need(Picture("HLG"), Screen(hdrFormats: HdrScreen.Hdr10)));

    [Fact]
    public void AnHlgPicture_OnAScreenThatShowsHlg_IsLeftAlone() =>
        Assert.Null(HdrScreen.Need(Picture("HLG"), Screen(hdrFormats: HdrScreen.Hlg)));

    [Fact]
    public void AnHdr10PlusPicture_OnAScreenThatShowsHdr10_PlaysItsHdr10Picture() =>
        Assert.Null(HdrScreen.Need(Picture("HDR10+"), Screen(hdrFormats: HdrScreen.Hdr10)));

    [Fact]
    public void AnSdrPicture_IsNeverConverted() =>
        Assert.Null(HdrScreen.Need(new MediaProbeResult { VideoCodec = "h264", ColorTransfer = "bt709", HdrFormat = "SDR" }, Screen()));

    [Fact]
    public void AScreenThatDidNotMeasureItself_IsNeverConvertedFor() =>
        Assert.Null(HdrScreen.Need(Picture("HDR10"), Screen(schema: 1)));

    [Fact]
    public void AnUnknownScreen_IsNeverConvertedFor() =>
        Assert.Null(HdrScreen.Need(Picture("HDR10"), null));

    [Fact]
    public void AnHdrScreenThatDidNotSayWhichRanges_IsReadAsHdr10AndHlg()
    {
        var screen = Screen(supportsHdr: true);

        Assert.Null(HdrScreen.Need(Picture("HDR10"), screen));
        Assert.Null(HdrScreen.Need(Picture("HLG"), screen));
        Assert.NotNull(HdrScreen.Need(Picture("Dolby Vision", doviCompatibility: 0, doviProfile: 5), screen));
    }

    [Fact]
    public void DolbyVision_OnAScreenThatShowsDolbyVision_IsLeftAlone() =>
        Assert.Null(HdrScreen.Need(Picture("Dolby Vision", doviCompatibility: 0, doviProfile: 5), Screen(hdrFormats: HdrScreen.DolbyVision)));

    [Theory]
    [InlineData(7, 6)]
    [InlineData(8, 1)]
    public void DolbyVisionWithAnHdr10Layer_OnAnHdr10Screen_PlaysThatLayer(int profile, int compatibility) =>
        Assert.Null(HdrScreen.Need(Picture("Dolby Vision", compatibility, profile), Screen(hdrFormats: HdrScreen.Hdr10)));

    [Theory]
    [InlineData(7, 6)]
    [InlineData(8, 1)]
    public void DolbyVisionWithAnHdr10Layer_OnAnSdrScreen_IsConvertedFromThatLayer(int profile, int compatibility)
    {
        var need = HdrScreen.Need(Picture("Dolby Vision", compatibility, profile), Screen());

        Assert.NotNull(need);
        Assert.Equal("HDR10", need.BaseLayer);
        Assert.Equal("Dolby Vision (HDR10 layer)", need.Describe);
    }

    [Fact]
    public void DolbyVisionWithAnSdrLayer_PlaysThatLayerOnAnySdrScreen() =>
        Assert.Null(HdrScreen.Need(Picture("Dolby Vision", doviCompatibility: 2, doviProfile: 8), Screen()));

    [Theory]
    [InlineData(5, 0)]
    [InlineData(5, 1)] // Even contradictory metadata cannot give profile 5 an HDR10 layer.
    [InlineData(5, 6)]
    [InlineData(7, null)]
    public void DolbyVisionWithNoPlainLayer_OnAnHdr10Screen_IsConverted(int profile, int? compatibility)
    {
        var need = HdrScreen.Need(Picture("Dolby Vision", compatibility, profile), Screen(hdrFormats: HdrScreen.Hdr10));

        Assert.NotNull(need);
        Assert.Null(need.BaseLayer);
    }

    [Fact]
    public void WhenHdrIsTurnedOff_AnyHdrPictureIsConverted_AndAnSdrOneIsNot()
    {
        Assert.True(HdrScreen.TurnedOff(Picture("HDR10"))?.TurnedOff);
        Assert.Null(HdrScreen.TurnedOff(new MediaProbeResult { HdrFormat = "SDR" }));
    }

    // ── The ladder ───────────────────────────────────────────────────────────

    private static PlaybackProfileDto Player() =>
        PlaybackCapabilitiesService.ProfileFor("web") with { SupportedVideoCodecs = ["h264", "hevc"], SupportedAudioCodecs = ["aac"], SupportedContainers = ["mp4", "mkv"], DisplayName = "Chrome" };

    private static PlaybackDecision Decide(HdrToneMapNeed? toneMap, bool forceEncode = false, string? encodeReason = null, bool stereoOnly = false) =>
        PlaybackLadder.Decide(new PlaybackLadderInput(
            ".mkv", Player(), Picture("HDR10") with { Channels = 6 }, false, forceEncode, encodeReason, null, ["hevc"], stereoOnly, MaxAudioChannels: null, ToneMap: toneMap));

    [Theory]
    [InlineData(7, 6, "truehd", ".mkv", PlaybackRungs.ConvertSound)]
    [InlineData(8, 1, "dts", ".mkv", PlaybackRungs.ConvertSound)]
    [InlineData(7, 6, "ac3", ".mkv", PlaybackRungs.Repackage)]
    [InlineData(8, 1, "ac3", ".mp4", PlaybackRungs.Direct)]
    [InlineData(5, 0, "ac3", ".mp4", PlaybackRungs.EncodePicture)]
    public void AnHdr10PlayerWithDolbyDigital_OnlyConvertsWhatItNeeds(int profile, int compatibility, string sound, string extension, string expected)
    {
        var report = ClientCapabilitiesNormalizer.Normalize(new ClientCapabilitiesDto
        {
            SchemaVersion = 2,
            Containers = ["mp4"],
            VideoCodecs = ["hevc"],
            TenBitVideoCodecs = ["hevc"],
            HdrFormats = [HdrScreen.Hdr10],
            AudioCodecs = ["aac", "ac3"],
            MaxAudioChannels = 6,
            MaxHeight = 2160,
        });
        var probe = Picture("Dolby Vision", compatibility, profile) with
        {
            AudioCodec = sound,
            Channels = sound == "ac3" ? 6 : 8,
            AudioFormat = sound == "dts" ? "DTS-HD Master Audio" : null,
        };

        var decision = PlaybackLadder.Decide(new PlaybackLadderInput(
            extension, PlaybackCapabilitiesService.ResolveProfile("tv", report), probe,
            TenBitVideoCodecs: report.TenBitVideoCodecs, MaxAudioChannels: report.MaxAudioChannels, ToneMap: HdrScreen.Need(probe, report)));

        Assert.Equal(expected, decision.Rung);
        Assert.Equal(expected is PlaybackRungs.Repackage or PlaybackRungs.ConvertSound, decision.CopyVideo);
        Assert.Equal(expected == PlaybackRungs.EncodePicture, decision.ToneMap is not null);
        if (expected == PlaybackRungs.ConvertSound)
        {
            Assert.Equal(new AudioConversion("ac3", 6), decision.Conversion);
            Assert.Contains("ac3", decision.CopyAudioCodecs);
        }
    }

    [Fact]
    public void AnHdrFile_OnAScreenThatShowsIt_IsPlayedWithoutAnyColourConversion()
    {
        var decision = Decide(toneMap: null);

        Assert.NotEqual(PlaybackRungs.EncodePicture, decision.Rung);
        Assert.Null(decision.ToneMap);
    }

    [Fact]
    public void AnHdrFile_OnAScreenThatCannotShowIt_EncodesThePictureWithItsColoursConverted()
    {
        var decision = Decide(new HdrToneMapNeed("HDR10"));

        Assert.Equal(PlaybackRungs.EncodePicture, decision.Rung);
        Assert.False(decision.CopyVideo);
        Assert.Equal("tone-map-hdr", decision.Code);
        Assert.Equal("Chrome cannot show HDR10, so the colours are converted", decision.Reason);
        Assert.Contains("colours converted", decision.FullReason);
        Assert.NotNull(decision.ToneMap);
    }

    [Fact]
    public void ADolbyVisionFile_WithAnHdr10Layer_NamesTheLayerItConvertsFrom()
    {
        var decision = Decide(new HdrToneMapNeed("Dolby Vision", "HDR10"));

        Assert.Contains("Dolby Vision (HDR10 layer)", decision.Reason);
    }

    [Fact]
    public void AStartThatAlreadyEncodesForTheConnection_KeepsThatReason_AndIsMarkedAsConvertingColoursToo()
    {
        var decision = Decide(new HdrToneMapNeed("HDR10"), forceEncode: true, encodeReason: "The connection needs a smaller picture");

        Assert.Equal("The connection needs a smaller picture", decision.Reason);
        Assert.NotNull(decision.ToneMap);
    }

    [Fact]
    public void WhenHdrIsTurnedOff_TheReasonSaysSo()
    {
        var decision = Decide(new HdrToneMapNeed("HDR10", TurnedOff: true));

        Assert.Equal("HDR is turned off for this profile, so the picture is converted", decision.Reason);
    }

    [Fact]
    public void AColourConvertedStart_WithStereoOnly_CopiesNoSurroundSound()
    {
        var decision = Decide(new HdrToneMapNeed("HDR10"), stereoOnly: true);

        Assert.Empty(decision.CopyAudioCodecs);
        Assert.NotNull(decision.ToneMap);
    }

    [Fact]
    public void AColourConvertedStart_KeepsTheSoundThePlayerPlays()
    {
        var decision = Decide(new HdrToneMapNeed("HDR10"));

        Assert.Contains("aac", decision.CopyAudioCodecs);
    }

    // ── What the player is told ──────────────────────────────────────────────

    private static PlaybackDecision ConvertedDecision() =>
        new(PlaybackRungs.EncodePicture, "Chrome cannot show HDR10, so the colours are converted", false, ["aac"], "tone-map-hdr", ToneMap: new HdrToneMapNeed("HDR10"));

    [Fact]
    public void TheLabelOnTheGraphicsCard_SaysTheColoursAreConverted_WithNoWarning()
    {
        var run = new AdaptiveHlsRunInfo { Encoder = "h264_nvenc", RanOn = PlaybackEncodePlaces.GraphicsCard, ToneMapRanOn = PlaybackEncodePlaces.GraphicsCard };

        var path = PlaybackPathBuilder.ForStream(ConvertedDecision(), "preparing", run, null);

        Assert.True(path.ToneMapped);
        Assert.Equal(PlaybackEncodePlaces.GraphicsCard, path.ToneMapRanOn);
        Assert.Null(path.ToneMapWarning);
        Assert.Equal("Converting colours for this screen · using your graphics card", path.WaitingLabel);
    }

    [Fact]
    public void TheLabelOnTheProcessor_CarriesAWarning()
    {
        var run = new AdaptiveHlsRunInfo { RanOn = PlaybackEncodePlaces.Processor, ToneMapRanOn = PlaybackEncodePlaces.Processor };

        var path = PlaybackPathBuilder.ForStream(ConvertedDecision(), "preparing", run, null);

        Assert.Equal(PlaybackEncodePlaces.Processor, path.ToneMapRanOn);
        Assert.Equal(HdrToneMap.ProcessorWarning, path.ToneMapWarning);
        Assert.StartsWith("Converting colours for this screen", path.WaitingLabel, StringComparison.Ordinal);
        Assert.Contains("takes longer", path.WaitingLabel);
    }

    [Fact]
    public void ARunThatConvertsNoColours_HasTheOrdinaryLabel()
    {
        var decision = new PlaybackDecision(PlaybackRungs.EncodePicture, "HEVC cannot be played", false, ["aac"]);

        var path = PlaybackPathBuilder.ForStream(decision, "preparing", new AdaptiveHlsRunInfo { RanOn = PlaybackEncodePlaces.Processor }, null);

        Assert.False(path.ToneMapped);
        Assert.Equal("Preparing picture · using the processor", path.WaitingLabel);
    }

    [Fact]
    public void AReadyPackageWithNoRunInformation_StillSaysItsColoursWereConverted()
    {
        var path = PlaybackPathBuilder.ForStream(ConvertedDecision(), "ready", null, null);

        Assert.True(path.ToneMapped);
    }

    // ── The ffmpeg arguments ─────────────────────────────────────────────────

    private static HardwareCapabilities Card(string encoder) => new() { HardwareToneMapEncoders = [encoder] };

    [Fact]
    public void TheProcessorFilter_ConvertsHdrToBt709_AndAnSdrPictureIsOnlyScaled()
    {
        Assert.Contains("tonemap=tonemap=hable", AdaptiveHlsService.BuildVideoFilter(1080, "smpte2084"));
        Assert.Contains("tonemap=tonemap=hable", AdaptiveHlsService.BuildVideoFilter(1080, "arib-std-b67"));
        Assert.DoesNotContain("tonemap", AdaptiveHlsService.BuildVideoFilter(1080, "bt709"));
    }

    [Theory]
    [InlineData("h264_nvenc", "cuda", "tonemap_cuda")]
    [InlineData("h264_qsv", "qsv", "vpp_qsv")]
    [InlineData("h264_vaapi", "vaapi", "tonemap_vaapi")]
    public void AGraphicsEncoderWithItsOwnFilter_ConvertsTheColoursOnTheCard(string encoder, string decoder, string filter)
    {
        var pipeline = HdrToneMap.HardwareFor(encoder, Card(encoder), 1080);

        Assert.NotNull(pipeline);
        Assert.Equal(["-hwaccel", decoder, "-hwaccel_output_format", decoder], pipeline.InputArguments);
        Assert.Contains(filter, pipeline.Filter);
        Assert.Contains("1080", pipeline.Filter);
    }

    [Fact]
    public void AGraphicsEncoderWhoseFilterFfmpegDoesNotList_ConvertsTheColoursOnTheProcessor()
    {
        Assert.Null(HdrToneMap.HardwareFor("h264_nvenc", new HardwareCapabilities(), 1080));
        Assert.Null(HdrToneMap.HardwareFor("libx264", Card("h264_nvenc"), 1080));
        Assert.Null(HdrToneMap.HardwareFor("h264_videotoolbox", Card("h264_videotoolbox"), 1080));
    }

    [Fact]
    public void OnlyAPqOrHlgPicture_NeedsItsColoursConvertedByAnEncode()
    {
        Assert.True(HdrToneMap.AppliesTo(new MediaProbeResult { ColorTransfer = "smpte2084" }));
        Assert.True(HdrToneMap.AppliesTo(new MediaProbeResult { ColorTransfer = "arib-std-b67" }));
        Assert.False(HdrToneMap.AppliesTo(new MediaProbeResult { ColorTransfer = "bt709" }));
        Assert.False(HdrToneMap.AppliesTo(null));
    }

    // ── A whole start (no real ffmpeg) ───────────────────────────────────────

    [Fact]
    public async Task OnACardWithItsOwnFilter_TheStartConvertsTheColoursOnTheCard_AndSaysSo()
    {
        using var world = await World.CreateAsync("auto", new HardwareCapabilities { HasNvenc = true, PreferredEncoder = "h264_nvenc", HardwareToneMapEncoders = ["h264_nvenc"] });

        var result = await world.RunAsync(new HlsStartPlan(ConvertedDecision(), 1080));

        Assert.Equal("ready", result.Status);
        var video = Assert.Single(world.Ffmpeg.Calls, call => call.Contains("0:v:0"));
        Assert.Contains("tonemap_cuda", video[Array.IndexOf(video, "-vf") + 1]);
        Assert.Equal("cuda", video[Array.IndexOf(video, "-hwaccel") + 1]);
        Assert.Equal("h264_nvenc", video[Array.IndexOf(video, "-c:v") + 1]);
        Assert.Contains(world.Log.Messages, line => line.StartsWith("Play:", StringComparison.Ordinal) && line.Contains("colours converted to SDR on the graphics card"));
    }

    [Fact]
    public async Task WithoutAGraphicsCard_TheStartConvertsTheColoursOnTheProcessor_WithTheProcessorFilter()
    {
        using var world = await World.CreateAsync("cpu", new HardwareCapabilities());

        await world.RunAsync(new HlsStartPlan(ConvertedDecision(), 1080));

        var video = Assert.Single(world.Ffmpeg.Calls, call => call.Contains("0:v:0"));
        Assert.Contains("zscale", video[Array.IndexOf(video, "-vf") + 1]);
        Assert.Contains("tonemap=tonemap=hable", video[Array.IndexOf(video, "-vf") + 1]);
        Assert.Equal("libx264", video[Array.IndexOf(video, "-c:v") + 1]);
        Assert.Contains(world.Log.Messages, line => line.StartsWith("Play:", StringComparison.Ordinal) && line.Contains("colours converted to SDR on the processor (slow without a graphics card)"));
    }

    [Fact]
    public async Task ACardThatFailsOnItsOwnFilter_RestartsOnTheProcessor_AndTheColourConversionMovesWithIt()
    {
        using var world = await World.CreateAsync("auto",
            new HardwareCapabilities { HasNvenc = true, PreferredEncoder = "h264_nvenc", HardwareToneMapEncoders = ["h264_nvenc"] }, failEncoder: "h264_nvenc");

        var result = await world.RunAsync(new HlsStartPlan(ConvertedDecision(), 1080));

        Assert.Equal("ready", result.Status);
        var videoCalls = world.Ffmpeg.Calls.Where(call => call.Contains("0:v:0")).ToArray();
        Assert.Equal(2, videoCalls.Length);
        Assert.Contains("tonemap_cuda", videoCalls[0][Array.IndexOf(videoCalls[0], "-vf") + 1]);
        Assert.Contains("zscale", videoCalls[1][Array.IndexOf(videoCalls[1], "-vf") + 1]);
        Assert.DoesNotContain("-hwaccel", videoCalls[1]);
    }

    [Fact]
    public async Task AChosenPictureSubtitle_KeepsTheColourConversionOnTheProcessor_BecauseTheSubtitleIsDrawnThere()
    {
        using var world = await World.CreateAsync("auto", new HardwareCapabilities { HasNvenc = true, PreferredEncoder = "h264_nvenc", HardwareToneMapEncoders = ["h264_nvenc"] });

        await world.RunAsync(new HlsStartPlan(ConvertedDecision(), 1080, BurnSubtitleRelativeIndex: 0, BurnSubtitleStreamIndex: 3));

        var video = Assert.Single(world.Ffmpeg.Calls, call => call.Contains("-filter_complex"));
        Assert.Contains("zscale", video[Array.IndexOf(video, "-filter_complex") + 1]);
        Assert.DoesNotContain("tonemap_cuda", video[Array.IndexOf(video, "-filter_complex") + 1]);
    }

    [Fact]
    public async Task ACopiedPicture_ConvertsNoColours()
    {
        using var world = await World.CreateAsync("auto", new HardwareCapabilities { HasNvenc = true, PreferredEncoder = "h264_nvenc", HardwareToneMapEncoders = ["h264_nvenc"] });

        await world.RunAsync(new HlsStartPlan(new PlaybackDecision(PlaybackRungs.Repackage, "MKV", true, ["aac"])));

        Assert.Contains(world.Log.Messages, line => line.StartsWith("Play:", StringComparison.Ordinal) && line.Contains("colours not converted"));
        Assert.DoesNotContain(world.Ffmpeg.Calls, call => call.Contains("-vf"));
    }

    private sealed class World : IDisposable
    {
        private readonly string _root;
        private readonly DatabaseConnection _db;
        private readonly ConfigurationDirectoryLoader _config;
        private readonly Guid _asset;
        public FakeFfmpeg Ffmpeg { get; }
        public SpyLog Log { get; }
        public AdaptiveHlsService Service { get; }

        private World(string root, DatabaseConnection db, ConfigurationDirectoryLoader config, Guid asset, FakeFfmpeg ffmpeg, SpyLog log, AdaptiveHlsService service)
        {
            _root = root; _db = db; _config = config; _asset = asset; Ffmpeg = ffmpeg; Log = log; Service = service;
        }

        public static async Task<World> CreateAsync(string acceleration, HardwareCapabilities hardware, string? failEncoder = null)
        {
            var root = Path.Combine(Path.GetTempPath(), "playback-tonemap-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var db = new DatabaseConnection(Path.Combine(root, "test.db"));
            db.InitializeSchema(); db.RunStartupChecks();
            var config = new ConfigurationDirectoryLoader(Path.Combine(root, "config"));
            config.SaveCore(new CoreConfiguration { LibraryRoot = root });
            config.SaveTranscoding(new TranscodingSettings { HardwareAcceleration = acceleration, VariantCachePath = "variants" });
            var asset = Guid.NewGuid(); var edition = Guid.NewGuid(); var work = Guid.NewGuid();
            var source = Path.Combine(root, "source.mkv"); await File.WriteAllTextAsync(source, "test source");
            using (var conn = db.CreateConnection())
            {
                conn.Execute("""
                    INSERT INTO works(id,media_type) VALUES(@work,'Movies');
                    INSERT INTO editions(id,work_id) VALUES(@edition,@work);
                    INSERT INTO media_assets(id,edition_id,content_hash,file_path_root,status) VALUES(@asset,@edition,'hash',@source,'Normal');
                    """, new { asset, edition, work, source });
            }
            var inspection = new PlaybackStateRepository(db);
            await inspection.StoreInspectionAsync(asset, "hash", 100, 20, "mkv", System.Text.Json.JsonSerializer.Serialize(
                Picture("HDR10") with { Height = 2160, Duration = TimeSpan.FromSeconds(20) }));
            var ffmpeg = new FakeFfmpeg(hardware, failEncoder);
            var log = new SpyLog();
            var service = new AdaptiveHlsService(new AdaptiveHlsPackageRepository(db), new MediaAssetRepository(db), new TextTrackRepository(db),
                ffmpeg, config, new Lifetime(), log, inspection);
            return new World(root, db, config, asset, ffmpeg, log, service);
        }

        public async Task<AdaptiveHlsPreparation> RunAsync(HlsStartPlan plan)
        {
            var tracks = new[] { new PlaybackTrackDto { Index = 0, Codec = "aac", DisplayName = "Audio", IsDefault = true } };
            var result = await Service.EnsurePackageAsync(_asset, "hash", tracks, default, plan);
            for (var attempt = 0; attempt < 80 && result.Status != "ready" && result.Status != "failed"; attempt++)
            {
                await Task.Delay(250);
                result = await Service.EnsurePackageAsync(_asset, "hash", tracks, default, plan);
            }
            return result;
        }

        public void Dispose()
        {
            _config.Dispose(); _db.Dispose();
            try { Directory.Delete(_root, true); } catch (IOException) { /* SQLite pooling can retain the temporary database. */ }
        }
    }

    private sealed class FakeFfmpeg(HardwareCapabilities hardware, string? failEncoder) : IFFmpegService
    {
        private readonly object _gate = new();
        private readonly List<string[]> _calls = [];
        public IReadOnlyList<string[]> Calls { get { lock (_gate) { return _calls.ToArray(); } } }
        public string? FfmpegPath => "fake";
        public string? FfprobePath => "fake";
        public bool IsAvailable => true;
        public HardwareCapabilities HardwareCapabilities { get; } = hardware with { HasHlsMuxer = true, HasH264Encoder = true, HasAacEncoder = true };
        public Task<MediaProbeResult?> ProbeAsync(string path, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<(int ExitCode, string Output, string Error)> RunAsync(string args, CancellationToken ct = default) => throw new NotSupportedException();
        public async Task<(int ExitCode, string Output, string Error)> RunAsync(IReadOnlyList<string> args, CancellationToken ct = default)
        {
            var copy = args.ToArray();
            lock (_gate) { _calls.Add(copy); }
            var playlist = copy[^1];
            if (playlist.EndsWith(".vtt", StringComparison.OrdinalIgnoreCase))
            {
                await File.WriteAllTextAsync(playlist, "WEBVTT\n", ct);
                return (0, "", "");
            }
            var codecIndex = Array.IndexOf(copy, "-c:v");
            if (failEncoder is not null && codecIndex >= 0 && copy[codecIndex + 1] == failEncoder)
            {
                return (1, "", "Driver does not support the required nvenc API version.");
            }
            var segment = copy.Contains("fmp4") ? "segment_00000.m4s" : "segment_00000.ts";
            await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(playlist)!, segment), "segment", ct);
            await File.WriteAllTextAsync(playlist, $"#EXTM3U\n#EXT-X-TARGETDURATION:4\n#EXTINF:4,\n{segment}\n#EXT-X-ENDLIST\n", ct);
            return (0, "", "");
        }
    }

    /// <summary>Keeps what the packager logs, so a test can read the one line that says where the colours were converted.</summary>
    private sealed class SpyLog : ILogger<AdaptiveHlsService>
    {
        private readonly object _gate = new();
        private readonly List<string> _messages = [];
        public IReadOnlyList<string> Messages { get { lock (_gate) { return _messages.ToArray(); } } }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_gate) { _messages.Add(formatter(state, exception)); }
        }
    }

    private sealed class Lifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() { }
    }
}
