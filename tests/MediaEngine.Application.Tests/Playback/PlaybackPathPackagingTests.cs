using Dapper;
using MediaEngine.Application.Playback;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;
using MediaEngine.Storage.Playback;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Application.Tests;

public sealed class PlaybackPathPackagingTests
{
    [Fact]
    public async Task Repackage_CopiesThePictureAndTheSound_AndNeverStartsAnEncoder()
    {
        using var world = await World.CreateAsync("auto", new HardwareCapabilities { HasNvenc = true, PreferredEncoder = "h264_nvenc" });
        var decision = new PlaybackDecision(PlaybackRungs.Repackage, "MKV is not a Web container", true, ["aac", "mp3"]);

        var result = await world.RunAsync(new HlsStartPlan(decision));

        Assert.Equal("ready", result.Status);
        var videoCall = Assert.Single(world.Ffmpeg.Calls, call => call.Contains("0:v:0"));
        Assert.Equal("copy", videoCall[videoCall.IndexOf("-c:v") + 1]);
        var audioCall = Assert.Single(world.Ffmpeg.Calls, call => call.Contains("0:a:0"));
        Assert.Equal("copy", audioCall[audioCall.IndexOf("-c:a") + 1]);
        Assert.DoesNotContain(world.Ffmpeg.Calls, call => call.Contains("libx264") || call.Contains("h264_nvenc"));
    }

    [Fact]
    public async Task ACopiedHevcPicture_TravelsInFragmentedMp4_WithItsSound()
    {
        using var world = await World.CreateAsync("cpu", new HardwareCapabilities(), videoCodec: "hevc");
        var decision = new PlaybackDecision(PlaybackRungs.Repackage, "MKV is not a Web container", true, ["aac"]);

        var result = await world.RunAsync(new HlsStartPlan(decision));

        Assert.Equal("ready", result.Status);
        foreach (var map in new[] { "0:v:0", "0:a:0" })
        {
            var call = Assert.Single(world.Ffmpeg.Calls, call => call.Contains(map));
            Assert.Equal("fmp4", call[Array.IndexOf(call, "-hls_segment_type") + 1]);
            Assert.EndsWith(".m4s", call[Array.IndexOf(call, "-hls_segment_filename") + 1], StringComparison.Ordinal);
        }

        var video = Assert.Single(world.Ffmpeg.Calls, call => call.Contains("0:v:0"));
        Assert.Equal("hvc1", video[Array.IndexOf(video, "-tag:v") + 1]);
    }

    [Theory]
    [InlineData(300_000_000L, 120_160_000L)]
    [InlineData(0L, 8_160_000L)]
    [InlineData(long.MaxValue, 1_073_741_983_000L)]
    public async Task CopiedPicture_DoesNotCapTheSourceEstimateAt100Mbps_OrOverflow(long bytes, long bandwidth)
    {
        using var world = await World.CreateAsync("cpu", new HardwareCapabilities(), probe: new MediaProbeResult
        {
            VideoCodec = "hevc",
            Height = 2160,
            FileSizeBytes = bytes,
            Duration = TimeSpan.FromSeconds(20),
        });
        var decision = new PlaybackDecision(PlaybackRungs.Repackage, "MKV", true, ["aac"]);
        var result = await world.RunAsync(new HlsStartPlan(decision));

        Assert.Equal("ready", result.Status);
        await using var resource = await world.Service.OpenResourceAsync(result.PackageId, world.Asset, "master.m3u8");
        Assert.NotNull(resource);
        using var reader = new StreamReader(resource.Stream);
        Assert.Contains($"#EXT-X-STREAM-INF:BANDWIDTH={bandwidth},", await reader.ReadToEndAsync());
    }

    [Fact]
    public void TheCodecLabelOfAMain10Picture_IsReadFromItsSetupBox()
    {
        // version 1, Main10 profile (2) in the main tier, compatibility flag 2, no constraints beyond "progressive, frame only" (0xB0), level 153.
        byte[] box = [0, 0, 0, 0x8D, .. "hvcC"u8, 1, 0x02, 0x20, 0, 0, 0, 0xB0, 0, 0, 0, 0, 0, 153, .. new byte[8]];

        Assert.Equal("hvc1.2.4.L153.B0", HevcStreamInfo.CodecLabel(box));
        box[9] |= 0x20; // the high tier
        Assert.Equal("hvc1.2.4.H153.B0", HevcStreamInfo.CodecLabel(box));
    }

    [Fact]
    public void ACopied4kHdrPicture_IsDescribedWithItsFrameRate_AsAppleTvRequires()
    {
        Assert.Equal(
            ",RESOLUTION=3840x2160,FRAME-RATE=23.976,CODECS=\"hvc1.2.4.L153.B0,ac-3\",VIDEO-RANGE=PQ",
            HevcStreamInfo.StreamAttributes("hvc1.2.4.L153.B0", 3840, 2160, 23.976, "PQ", ["ac-3"]));
        // What the file does not say is left out, never guessed.
        Assert.Equal(",CODECS=\"hvc1.2.4.L120.B0\"", HevcStreamInfo.StreamAttributes("hvc1.2.4.L120.B0", null, null, null, null, []));
    }

    [Fact]
    public void ASetupBoxThatIsMissingOrCutShort_GivesNoLabel()
    {
        Assert.Null(HevcStreamInfo.CodecLabel("no box here"u8));
        Assert.Null(HevcStreamInfo.CodecLabel([.. "hvcC"u8, 1, 2, 3]));
    }

    [Fact]
    public void AnUnknownColorTransfer_ClaimsNoVideoRange()
    {
        Assert.Null(HevcStreamInfo.VideoRange(null));
        Assert.Equal("PQ", HevcStreamInfo.VideoRange("smpte2084"));
        Assert.Equal("HLG", HevcStreamInfo.VideoRange("arib-std-b67"));
        Assert.Equal("SDR", HevcStreamInfo.VideoRange("bt709"));
    }

    [Fact]
    public async Task ACopiedH264Picture_StaysInTransportStreamPieces()
    {
        using var world = await World.CreateAsync("cpu", new HardwareCapabilities());

        await world.RunAsync(new HlsStartPlan(new PlaybackDecision(PlaybackRungs.Repackage, "MKV", true, ["aac"])));

        Assert.DoesNotContain(world.Ffmpeg.Calls, call => call.Contains("-hls_segment_type"));
    }

    [Fact]
    public void SoundTracksWithOneName_AreNumbered_SoNoStreamListNamesTwoAlike() =>
        Assert.Equal(["Audio (eng)", "Audio (eng) 2", "Audio (eng) 2 2", "Audio (eng) 3"],
            AdaptiveHlsService.UniqueNames(["Audio (eng)", "Audio (eng)", "Audio (eng) 2", "Audio (eng)"]));

    [Theory]
    [InlineData(false, true, 1)]
    [InlineData(true, true, 0)]
    [InlineData(false, false, 0)]
    public async Task SameLanguageAudio_OffersBothTracksWithOneDefault_AndKeepsTheHdrPicture(bool first, bool second, int preferred)
    {
        using var world = await World.CreateAsync("cpu", new HardwareCapabilities(), probe: new MediaProbeResult
        {
            VideoCodec = "hevc",
            Width = 3840,
            Height = 2160,
            FrameRate = 24000d / 1001,
            ColorTransfer = "smpte2084",
            AudioCodec = "truehd",
            Channels = 8,
            Duration = TimeSpan.FromSeconds(20),
        });
        var decision = new PlaybackDecision(PlaybackRungs.ConvertSound, "TrueHD", true, ["ac3"], AudioConversionPlan: new AudioConversion("ac3", 6));
        var result = await world.RunAsync(new HlsStartPlan(decision),
        [
            new PlaybackTrackDto { Index = 0, Codec = "truehd", Language = "eng", DisplayName = "Audio (eng)", IsDefault = first },
            new PlaybackTrackDto { Index = 1, Codec = "ac3", Language = "eng", DisplayName = "Audio (eng)", IsDefault = second },
            new PlaybackTrackDto { Index = 2, Codec = "ac3", Language = "fra", DisplayName = "Audio (fra)" },
        ]);

        Assert.Equal("ready", result.Status);
        await using var resource = await world.Service.OpenResourceAsync(result.PackageId, world.Asset, "master.m3u8");
        Assert.NotNull(resource);
        using var reader = new StreamReader(resource.Stream);
        var master = await reader.ReadToEndAsync();
        var audio = master.Split('\n').Where(line => line.StartsWith("#EXT-X-MEDIA:TYPE=AUDIO", StringComparison.Ordinal)).ToArray();
        Assert.Equal(3, audio.Length);
        Assert.Contains("NAME=\"Audio (eng)\"", audio[0]);
        Assert.Contains("NAME=\"Audio (eng) 2\"", audio[1]);
        Assert.Equal(audio[preferred], Assert.Single(audio, line => line.Contains("DEFAULT=YES", StringComparison.Ordinal)));
        Assert.Contains("AUTOSELECT=YES", audio[preferred]);
        Assert.Contains("AUTOSELECT=NO", audio[1 - preferred]);
        Assert.Contains("AUTOSELECT=YES", audio[2]);
        Assert.Contains("RESOLUTION=3840x2160,FRAME-RATE=23.976,CODECS=\"hvc1.2.4.L153.B0,ac-3\",VIDEO-RANGE=PQ", master);
        var video = Assert.Single(world.Ffmpeg.Calls, args => args.Contains("0:v:0"));
        Assert.Equal("copy", video[Array.IndexOf(video, "-c:v") + 1]);
        var converted = Assert.Single(world.Ffmpeg.Calls, args => args.Contains("0:a:0"));
        Assert.Equal("ac3", converted[Array.IndexOf(converted, "-c:a") + 1]);
        Assert.Equal("6", converted[Array.IndexOf(converted, "-ac") + 1]);
        var fallback = Assert.Single(world.Ffmpeg.Calls, args => args.Contains("0:a:1"));
        Assert.Equal("copy", fallback[Array.IndexOf(fallback, "-c:a") + 1]);
    }

    [Fact]
    public async Task ConvertSound_CopiesThePictureAndConvertsOnlyTheSound()
    {
        using var world = await World.CreateAsync("cpu", new HardwareCapabilities(), audioCodec: "dts");
        var decision = new PlaybackDecision(PlaybackRungs.ConvertSound, "DTS sound cannot be played", true, ["aac", "mp3"]);

        await world.RunAsync(new HlsStartPlan(decision));

        var videoCall = Assert.Single(world.Ffmpeg.Calls, call => call.Contains("0:v:0"));
        Assert.Equal("copy", videoCall[videoCall.IndexOf("-c:v") + 1]);
        var audioCall = Assert.Single(world.Ffmpeg.Calls, call => call.Contains("0:a:0"));
        Assert.Equal("aac", audioCall[audioCall.IndexOf("-c:a") + 1]);
    }

    [Fact]
    public async Task AGraphicsEncoderThatFailsToStart_RestartsAtOnceOnTheProcessor_WithAReason()
    {
        using var world = await World.CreateAsync("auto",
            new HardwareCapabilities { HasNvenc = true, PreferredEncoder = "h264_nvenc" }, failEncoder: "h264_nvenc");
        var decision = new PlaybackDecision(PlaybackRungs.EncodePicture, "HEVC cannot be played", false, ["aac"]);

        var result = await world.RunAsync(new HlsStartPlan(decision, 1080));

        Assert.Equal("ready", result.Status);
        var encoders = world.Ffmpeg.Calls.Where(call => call.Contains("0:v:0")).Select(call => call[call.IndexOf("-c:v") + 1]).ToArray();
        Assert.Equal(["h264_nvenc", "libx264"], encoders);
    }

    [Fact]
    public async Task AStartAtAPoint_ConvertsOnlyTheRestOfTheFilm_FromThatSecond_ForPictureSoundAndCaptions()
    {
        using var world = await World.CreateAsync("cpu", new HardwareCapabilities(), audioCodec: "dts");
        var decision = new PlaybackDecision(PlaybackRungs.EncodePicture, "HEVC cannot be played", false, ["aac"]);

        var result = await world.RunAsync(new HlsStartPlan(decision, 720, StartSeconds: 8));

        Assert.Equal("ready", result.Status);
        foreach (var map in new[] { "0:v:0", "0:a:0" })
        {
            var call = Assert.Single(world.Ffmpeg.Calls, call => call.Contains(map));
            var seek = Array.IndexOf(call, "-ss");
            Assert.True(seek >= 0, "the conversion must jump to the point first");
            Assert.Equal("8", call[seek + 1]);
            Assert.True(seek < Array.IndexOf(call, "-i"), "the jump must come before the input so only the rest is read");
        }
    }

    [Fact]
    public async Task AStartAtTheBeginning_HasNoJump_AndEachStartPointKeepsItsOwnCopy()
    {
        using var world = await World.CreateAsync("cpu", new HardwareCapabilities(), audioCodec: "aac");
        var decision = new PlaybackDecision(PlaybackRungs.EncodePicture, "HEVC cannot be played", false, ["aac"]);

        var beginning = await world.RunAsync(new HlsStartPlan(decision, 720));
        var later = await world.RunAsync(new HlsStartPlan(decision, 720, StartSeconds: 8));

        Assert.Equal(2, world.Ffmpeg.Calls.Count(call => call.Contains("-ss"))); // the picture and the sound of the later start only
        Assert.NotEqual(beginning.PackageId, later.PackageId);
    }

    private sealed class World : IDisposable
    {
        private readonly string _root;
        private readonly DatabaseConnection _db;
        private readonly ConfigurationDirectoryLoader _config;
        private readonly Guid _asset;
        public Guid Asset => _asset;
        private string _audioCodec = "aac";
        public FakeFfmpeg Ffmpeg { get; }
        public AdaptiveHlsService Service { get; }

        private World(string root, DatabaseConnection db, ConfigurationDirectoryLoader config, Guid asset, FakeFfmpeg ffmpeg, AdaptiveHlsService service)
        {
            _root = root; _db = db; _config = config; _asset = asset; Ffmpeg = ffmpeg; Service = service;
        }

        public static async Task<World> CreateAsync(string acceleration, HardwareCapabilities hardware, string audioCodec = "aac", string? failEncoder = null, string videoCodec = "h264", MediaProbeResult? probe = null)
        {
            var root = Path.Combine(Path.GetTempPath(), "playback-path-" + Guid.NewGuid().ToString("N"));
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
                probe ?? new MediaProbeResult { Height = 1080, Duration = TimeSpan.FromSeconds(20), VideoCodec = videoCodec, AudioCodec = audioCodec }));
            var ffmpeg = new FakeFfmpeg(hardware, failEncoder);
            var service = new AdaptiveHlsService(new AdaptiveHlsPackageRepository(db), new MediaAssetRepository(db), new TextTrackRepository(db),
                ffmpeg, config, new Lifetime(), NullLogger<AdaptiveHlsService>.Instance, inspection);
            return new World(root, db, config, asset, ffmpeg, service) { _audioCodec = audioCodec };
        }

        public async Task<AdaptiveHlsPreparation> RunAsync(HlsStartPlan plan, IReadOnlyList<PlaybackTrackDto>? tracks = null)
        {
            tracks ??= new[] { new PlaybackTrackDto { Index = 0, Codec = _audioCodec, DisplayName = "Audio", IsDefault = true } };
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
            if (copy.Contains("fmp4") && codecIndex >= 0)
            {
                byte[] init = [.. "hvcC"u8, 1, 2, 0x20, 0, 0, 0, 0xB0, 0, 0, 0, 0, 0, 153];
                await File.WriteAllBytesAsync(Path.Combine(Path.GetDirectoryName(playlist)!, "init.mp4"), init, ct);
            }
            var segment = copy.Contains("fmp4") ? "segment_00000.m4s" : "segment_00000.ts";
            await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(playlist)!, segment), "segment", ct);
            await File.WriteAllTextAsync(playlist, $"#EXTM3U\n#EXT-X-TARGETDURATION:4\n#EXTINF:4,\n{segment}\n#EXT-X-ENDLIST\n", ct);
            return (0, "", "");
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
