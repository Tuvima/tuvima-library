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

namespace MediaEngine.Application.Tests.Playback;

/// <summary>One stream across a film's versions (mobile-versions-of-films D18): the same packaging service, copy only, one sound track.</summary>
public sealed class VersionedHlsPackageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "versioned-hls-" + Guid.NewGuid().ToString("N"));
    private readonly DatabaseConnection _db;
    private readonly ConfigurationDirectoryLoader _config;
    private readonly RecordingFfmpeg _ffmpeg = new();
    private readonly AdaptiveHlsPackageRepository _packages;
    private readonly AdaptiveHlsService _service;
    private readonly Guid _asset = Guid.NewGuid();
    private readonly string _mobile;
    private readonly string _high;

    public VersionedHlsPackageTests()
    {
        Directory.CreateDirectory(_root);
        _db = new DatabaseConnection(Path.Combine(_root, "test.db"));
        _db.InitializeSchema();
        _db.RunStartupChecks();
        _config = new ConfigurationDirectoryLoader(Path.Combine(_root, "config"));
        _config.SaveCore(new CoreConfiguration { LibraryRoot = _root });
        _config.SaveTranscoding(new TranscodingSettings { HardwareAcceleration = "cpu", VariantCachePath = "variants" });
        var original = Path.Combine(_root, "Dune (2021).mkv");
        _mobile = Path.Combine(_root, "Dune (2021) - Mobile.mp4");
        _high = Path.Combine(_root, "Dune (2021) - High.mp4");
        foreach (var file in new[] { original, _mobile, _high })
        {
            File.WriteAllText(file, "file");
        }

        var work = Guid.NewGuid();
        var edition = Guid.NewGuid();
        using (var connection = _db.CreateConnection())
        {
            connection.Execute("""
                INSERT INTO works(id, media_type) VALUES(@work, 'Movies');
                INSERT INTO editions(id, work_id) VALUES(@edition, @work);
                INSERT INTO media_assets(id, edition_id, content_hash, file_path_root, status) VALUES(@asset, @edition, 'hash', @original, 'Normal');
                """, new { work, edition, asset = _asset, original });
        }

        var inspection = new PlaybackStateRepository(_db);
        inspection.StoreInspectionAsync(_asset, "hash", 100, 7200, "mkv", System.Text.Json.JsonSerializer.Serialize(
            new MediaProbeResult { Height = 2160, Duration = TimeSpan.FromSeconds(7200), VideoCodec = "hevc", AudioCodec = "eac3" })).GetAwaiter().GetResult();
        _packages = new AdaptiveHlsPackageRepository(_db);
        _service = new AdaptiveHlsService(
            _packages, new MediaAssetRepository(_db), new TextTrackRepository(_db), _ffmpeg, _config, new Lifetime(),
            NullLogger<AdaptiveHlsService>.Instance, inspection);
    }

    public void Dispose()
    {
        _config.Dispose();
        _db.Dispose();
        try { Directory.Delete(_root, true); } catch (IOException) { /* SQLite pooling can retain the temporary database. */ }
    }

    private HlsVersionSound Stereo => new("Stereo", _mobile, 0, "aac", "en", ["aac"], AudioConversion.StereoAac, 2, 4);

    private HlsStartPlan Plan(params HlsVersionPicture[] pictures) => new(
        new PlaybackDecision(PlaybackRungs.Repackage, "A version plays", CopyVideo: true, ["aac"], "film-version"),
        Versions: new HlsVersionStreams(pictures, Stereo));

    private HlsVersionPicture Mobile => new("Mobile", "mobile", _mobile, 480, 700, 4);
    private HlsVersionPicture High => new("High", "high", _high, 1080, 5400, 4);

    private async Task<AdaptiveHlsPreparation> RunAsync(HlsStartPlan plan)
    {
        var result = await _service.EnsurePackageAsync(_asset, "hash", [], default, plan);
        for (var attempt = 0; attempt < 80 && result.Status is not ("ready" or "failed"); attempt++)
        {
            await Task.Delay(250);
            result = await _service.EnsurePackageAsync(_asset, "hash", [], default, plan);
        }

        return result;
    }

    private async Task<string> MasterAsync(AdaptiveHlsPreparation package)
    {
        await using var resource = await _service.OpenResourceAsync(package.PackageId, _asset, "master.m3u8");
        Assert.NotNull(resource);
        using var reader = new StreamReader(resource.Stream);
        return await reader.ReadToEndAsync();
    }

    [Fact]
    public async Task TwoVersions_BecomeOneStreamList_WithTheSmallerStepFirst_AndOneSoundTrack()
    {
        var package = await RunAsync(Plan(Mobile, High));

        Assert.Equal("ready", package.Status);
        var master = await MasterAsync(package);
        var steps = master.Split('\n').Where(line => line.StartsWith("#EXT-X-STREAM-INF", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, steps.Count);
        Assert.Contains("BANDWIDTH=860000", steps[0], StringComparison.Ordinal);
        Assert.Contains("BANDWIDTH=5560000", steps[1], StringComparison.Ordinal);
        Assert.Single(master.Split('\n'), line => line.StartsWith("#EXT-X-MEDIA:TYPE=AUDIO", StringComparison.Ordinal));
        Assert.Contains("v0/index.m3u8", master, StringComparison.Ordinal);
        Assert.Contains("v1/index.m3u8", master, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheStartingVersionIsListedFirst_SoAPlayerBeginsThere()
    {
        var package = await RunAsync(Plan(High, Mobile));

        var master = await MasterAsync(package);
        var firstStep = master.Split('\n').First(line => line.StartsWith("#EXT-X-STREAM-INF", StringComparison.Ordinal));
        Assert.Contains("BANDWIDTH=5560000", firstStep, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EveryPictureIsCutAsItIs_OnTheSharedKeyframeBeat_AndNothingIsConverted()
    {
        await RunAsync(Plan(Mobile, High));

        var pictures = _ffmpeg.Calls.Where(call => call.Contains("0:v:0")).ToList();
        Assert.Equal(2, pictures.Count);
        Assert.All(pictures, call =>
        {
            Assert.Equal("copy", call[Array.IndexOf(call, "-c:v") + 1]);
            var hlsTime = int.Parse(call[Array.IndexOf(call, "-hls_time") + 1]);
            Assert.True(hlsTime >= 2 && hlsTime % 2 == 0, "pieces are a whole number of the two-second keyframe beat long");
        });
        Assert.Contains(pictures, call => call.Contains(_mobile));
        Assert.Contains(pictures, call => call.Contains(_high));
        Assert.DoesNotContain(_ffmpeg.Calls, call => call.Contains("libx264") || call.Contains("h264_nvenc"));
    }

    [Fact]
    public async Task TheOneSoundTrack_IsCutOnce_FromTheChosenSource()
    {
        await RunAsync(Plan(Mobile, High));

        var sound = Assert.Single(_ffmpeg.Calls, call => call.Contains("0:a:0"));
        Assert.Contains(_mobile, sound);
        Assert.Equal("copy", sound[Array.IndexOf(sound, "-c:a") + 1]);
    }

    [Fact]
    public async Task EachCombinationOfVersions_KeepsItsOwnCachedStream()
    {
        var both = await RunAsync(Plan(Mobile, High));
        var mobileOnly = await RunAsync(Plan(Mobile));
        var again = await RunAsync(Plan(Mobile, High));

        Assert.NotEqual(both.PackageId, mobileOnly.PackageId);
        Assert.Equal(both.PackageId, again.PackageId);
    }

    [Fact]
    public async Task AFailedVersionCopy_FailsTheStream_AndLeavesNothingHalfBuilt()
    {
        _ffmpeg.FailOn = _high;

        var package = await RunAsync(Plan(Mobile, High));

        Assert.Equal("failed", package.Status);
    }

    private sealed class RecordingFfmpeg : IFFmpegService
    {
        private readonly object _gate = new();
        private readonly List<string[]> _calls = [];
        public string? FailOn { get; set; }
        public IReadOnlyList<string[]> Calls { get { lock (_gate) { return _calls.ToArray(); } } }
        public string? FfmpegPath => "fake";
        public string? FfprobePath => "fake";
        public bool IsAvailable => true;
        public HardwareCapabilities HardwareCapabilities { get; } = new() { HasHlsMuxer = true, HasH264Encoder = true, HasAacEncoder = true };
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

            if (FailOn is not null && copy.Contains(FailOn))
            {
                return (1, "", "The copy could not be read.");
            }

            await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(playlist)!, "segment_00000.ts"), "segment", ct);
            await File.WriteAllTextAsync(playlist, "#EXTM3U\n#EXT-X-TARGETDURATION:6\n#EXTINF:6,\nsegment_00000.ts\n#EXT-X-ENDLIST\n", ct);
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
