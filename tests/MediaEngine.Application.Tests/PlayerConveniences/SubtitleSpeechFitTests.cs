using MediaEngine.AI.Speech;
using MediaEngine.Application.PlayerConveniences;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Application.Tests;

public sealed class SubtitleSpeechFitTests
{
    private static readonly SpeechRange[] Speech =
    [
        new(1800, 3600), new(4900, 7000), new(8100, 9600), new(14200, 17500),
        new(21800, 24000), new(26100, 27800), new(28300, 31000), new(36700, 40700),
    ];

    private static SpeechWindow[] Samples() =>
        [new(100_000, 45_000, Speech), new(500_000, 45_000, Speech), new(900_000, 45_000, Speech)];

    private static SubtitleLine[] Captions(params int[] delays) =>
        Samples().SelectMany((window, index) => window.Speech.Select(cue => new SubtitleLine(
            0, window.StartMs + cue.StartMs + delays[index], window.StartMs + cue.EndMs + delays[index], "Dialogue"))).ToArray();

    [Theory]
    [InlineData(-2400)]
    [InlineData(0)]
    [InlineData(3200)]
    public void StableOffsetIsInvertedAndMeasuredAtOfferedTiming(int delay)
    {
        var result = SubtitleSpeechFit.Estimate(Samples(), Captions(delay, delay, delay));
        Assert.NotNull(result);
        Assert.Equal(-delay, result.OffsetMs);
        Assert.Equal(100, result.ScorePercent);
    }

    [Fact]
    public void DifferentCutsOrDriftingOffsetsMustNotBeAutoCorrected()
    {
        var result = SubtitleSpeechFit.Estimate(Samples(), Captions(0, 1800, 3600));
        Assert.NotNull(result);
        Assert.Null(result.OffsetMs);
        Assert.InRange(result.ScorePercent, 0, 99);
    }

    [Fact]
    public void SilenceAndSparseEvidenceDoNotProduceScores()
    {
        var windows = Samples();
        Assert.Null(SubtitleSpeechFit.Estimate(windows[..2], Captions(0, 0, 0)));
        Assert.Null(SubtitleSpeechFit.Estimate(windows.Select(w => w with { Speech = [] }).ToArray(), Captions(0, 0, 0)));
    }

    [Fact]
    public async Task ReusesOnlySpeechFromTheSameVideoAndPreservesTheSource()
    {
        var path = Path.GetTempFileName();
        try
        {
            var ffmpeg = new Decoder();
            using var analysis = new SubtitleSpeechAnalysis(ffmpeg, NullLogger<SubtitleSpeechAnalysis>.Instance, new Detector());
            var captions = "WEBVTT\n\n" + string.Concat(new[] { 12, 31, 50, 69, 88 }.SelectMany(percent => Speech.Select(s =>
            {
                var offset = percent * 10_000 - 22_500 + 1_700;
                return FormattableString.Invariant($"{TimeSpan.FromMilliseconds(offset + s.StartMs):hh\\:mm\\:ss\\.fff} --> {TimeSpan.FromMilliseconds(offset + s.EndMs):hh\\:mm\\:ss\\.fff}\nWords\n\n");
            })));
            var fit = await analysis.AnalyzeAsync(path, 1000, captions, CancellationToken.None);
            Assert.NotNull(fit);
            Assert.Equal(-1700, fit.OffsetMs);
            Assert.Equal(5, ffmpeg.Files.Count);
            Assert.All(ffmpeg.Files, file => Assert.False(File.Exists(file)));
            var again = await analysis.AnalyzeAsync(path, 1000, fit.AlignedWebVtt!, CancellationToken.None);
            Assert.Equal(0, again!.OffsetMs);
            Assert.Equal(5, ffmpeg.Files.Count);
            await File.WriteAllTextAsync(path, "changed");
            await analysis.AnalyzeAsync(path, 1000, captions, CancellationToken.None);
            Assert.Equal(10, ffmpeg.Files.Count);
            Assert.Equal("changed", await File.ReadAllTextAsync(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class Detector : ISpeechActivityDetector
    {
        public bool IsAvailable => true;
        public Task<IReadOnlyList<SpeechRange>> DetectAsync(string mono16kWavPath, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SpeechRange>>(Speech);
    }

    private sealed class Decoder : IFFmpegService
    {
        public List<string> Files { get; } = [];
        public string? FfmpegPath => null;
        public string? FfprobePath => null;
        public bool IsAvailable => true;
        public HardwareCapabilities HardwareCapabilities { get; } = new();
        public Task<MediaProbeResult?> ProbeAsync(string filePath, CancellationToken ct = default) =>
            Task.FromResult<MediaProbeResult?>(new MediaProbeResult
            {
                AudioStreams = [
                    new(0, "aac", "en", true, IsCommentary: true),
                    new(1, "aac", "en", false, IsDescriptive: true),
                    new(2, "aac", "en", false)
                ]
            });
        public Task<(int ExitCode, string Output, string Error)> RunAsync(string arguments, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public async Task<(int ExitCode, string Output, string Error)> RunBackgroundAsync(
            IReadOnlyList<string> arguments, CancellationToken ct = default)
        {
            Assert.Contains("0:a:2", arguments);
            Files.Add(arguments[^1]);
            await File.WriteAllTextAsync(arguments[^1], "sample", ct);
            return (0, "", "");
        }
    }

    [Fact]
    public void RepeatingActivityCannotIdentifyAUniqueShift()
    {
        var pulses = Enumerable.Range(0, 15).Select(i => new SpeechRange(i * 3000, i * 3000 + 1500)).ToArray();
        var windows = Samples().Select(w => w with { Speech = pulses }).ToArray();
        var cues = windows.SelectMany(w => pulses.Select(s => new SubtitleLine(0, w.StartMs + s.StartMs + 1000,
            w.StartMs + s.EndMs + 1000, "Dialogue"))).ToArray();
        Assert.Null(SubtitleSpeechFit.Estimate(windows, cues)!.OffsetMs);
    }
}
