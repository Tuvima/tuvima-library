using MediaEngine.Application.Playback.MobileVersions;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;
using MediaEngine.Storage.Playback;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Application.Tests.Playback.MobileVersions;

/// <summary>
/// The conversion speed measurement (spec mobile-versions-of-films D1, D10, WP1): a short test encode per quality on the encoder the graphics check
/// found, recorded with date and hardware, shared by concurrent callers, and repeated only when the hardware changes. A hand-written video tool
/// spy answers the test conversions on a clock that only it moves, so the speeds are exact.
/// </summary>
public sealed class ConversionSpeedMeasurementRunnerTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima_speed_measurement_{Guid.NewGuid():N}");
    private readonly DatabaseConnection _database;
    private readonly ConfigurationDirectoryLoader _configuration;
    private readonly ConversionSpeedMeasurementRepository _repository;
    private readonly SpyFfmpeg _ffmpeg = new();
    private readonly List<ConversionSpeedMeasurementRunner> _runners = [];

    public ConversionSpeedMeasurementRunnerTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "config"));
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(Path.Combine(_root, "library.db"));
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _configuration = new ConfigurationDirectoryLoader(Path.Combine(_root, "config"));
        _configuration.SaveTranscoding(new TranscodingSettings { HardwareAcceleration = "none" });
        _repository = new ConversionSpeedMeasurementRepository(_database);
    }

    public void Dispose()
    {
        foreach (var runner in _runners)
        {
            runner.Dispose();
        }
        _database.Dispose();
        _configuration.Dispose();
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
            // A temp folder that cannot be removed is cleaned up by the operating system later.
        }
    }

    [Fact]
    public async Task Measuring_RecordsBothQualities_WithSpeedEncoderDateAndHardware()
    {
        _ffmpeg.MobileTakes = TimeSpan.FromSeconds(0.5);
        _ffmpeg.HighTakes = TimeSpan.FromSeconds(2);

        var outcome = await Runner().MeasureAsync(CancellationToken.None);

        Assert.True(outcome.Measured);
        Assert.Null(outcome.Reason);
        var stored = await _repository.ListAsync();
        Assert.Equal(2, stored.Count);
        var mobile = stored.Single(row => row.Quality == MediaVersionLabels.Mobile);
        var high = stored.Single(row => row.Quality == MediaVersionLabels.High);
        // The test conversion makes 8 seconds of picture: 0.5 s is 16 times real time, 2 s is 4 times.
        Assert.Equal((16.0, 4.0), (mobile.TimesRealTime, high.TimesRealTime));
        Assert.Equal(("libx264", "libx264"), (mobile.Encoder, high.Encoder));
        Assert.Equal((Now, Now), (mobile.MeasuredAt, high.MeasuredAt));
        Assert.Equal(mobile.HardwareFingerprint, high.HardwareFingerprint);
        Assert.StartsWith("libx264|", mobile.HardwareFingerprint, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Measuring_TestsMobileAt480pAnd700kbps_AndHighAt1080p_OnTheChosenEncoder()
    {
        await Runner().MeasureAsync(CancellationToken.None);

        Assert.Equal(2, _ffmpeg.Calls.Count);
        Assert.Contains("testsrc2=size=854x480", _ffmpeg.Calls[0], StringComparison.Ordinal);
        Assert.Contains("-b:v 700k", _ffmpeg.Calls[0], StringComparison.Ordinal);
        Assert.Contains("-c:v libx264", _ffmpeg.Calls[0], StringComparison.Ordinal);
        Assert.Contains("testsrc2=size=1920x1080", _ffmpeg.Calls[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task OnAGraphicsCard_TheTestUsesTheCardsEncoder_ThatTheGraphicsCheckFound()
    {
        _configuration.SaveTranscoding(new TranscodingSettings { HardwareAcceleration = "auto" });
        _ffmpeg.Hardware = new HardwareCapabilities { HasNvenc = true, PreferredEncoder = "h264_nvenc", GpuName = "Test Card" };

        await Runner().MeasureAsync(CancellationToken.None);

        Assert.All(_ffmpeg.Calls, call => Assert.Contains("-c:v h264_nvenc", call, StringComparison.Ordinal));
        Assert.All(await _repository.ListAsync(), row => Assert.Equal("h264_nvenc", row.Encoder));
    }

    [Fact]
    public async Task AnUnmeasuredComputer_NeedsMeasuring_StartsNoAutomaticConversion_AndHasZeroSlots()
    {
        var snapshot = await Runner().GetAsync(CancellationToken.None);

        Assert.True(snapshot.NeedsMeasuring);
        Assert.False(snapshot.CanStartAutomatic);
        Assert.False(snapshot.IsMeasuring);
        Assert.Equal(0, snapshot.SlotsFor(VersionLabel.Mobile, 0.5));
        Assert.Equal(0, snapshot.SlotsFor(VersionLabel.High, 1.0));
    }

    [Fact]
    public async Task AMeasuredComputer_ReportsItsSpeedAndSlots_FromTheMeasurementNotTheCoreCount()
    {
        _ffmpeg.MobileTakes = TimeSpan.FromSeconds(0.5); // 16 times real time
        _ffmpeg.HighTakes = TimeSpan.FromSeconds(2); // 4 times real time
        var runner = Runner();
        await runner.MeasureAsync(CancellationToken.None);

        var snapshot = await runner.GetAsync(CancellationToken.None);

        Assert.False(snapshot.NeedsMeasuring);
        Assert.True(snapshot.CanStartAutomatic);
        Assert.Equal(16.0, snapshot.Mobile!.TimesRealTime);
        Assert.Equal(4.0, snapshot.High!.TimesRealTime);
        // Half the measured slots by default: 16 times real time carries 16 conversions, 4 times carries 4.
        Assert.Equal((8, 2), (snapshot.SlotsFor(VersionLabel.Mobile, 0.5), snapshot.SlotsFor(VersionLabel.High, 0.5)));
        Assert.Equal(16, snapshot.SlotsFor(VersionLabel.Mobile, 1.0));
    }

    [Fact]
    public async Task WhenTheVideoToolIsNotReady_NothingIsMeasured_ForAPlainReason()
    {
        _ffmpeg.Available = false;
        var runner = Runner();

        var started = await runner.RequestMeasurementAsync(CancellationToken.None);
        var outcome = await runner.MeasureAsync(CancellationToken.None);

        Assert.False(started);
        Assert.False(outcome.Measured);
        Assert.Contains("video tool is not ready", outcome.Reason, StringComparison.Ordinal);
        Assert.Empty(_ffmpeg.Calls);
        Assert.Empty(await _repository.ListAsync());
    }

    [Fact]
    public async Task ATestConversionThatFails_IsNotRecorded_AndTheOtherQualityStillIs()
    {
        _ffmpeg.FailHigh = true;

        var outcome = await Runner().MeasureAsync(CancellationToken.None);

        Assert.True(outcome.Measured);
        Assert.Contains("High", outcome.Reason, StringComparison.Ordinal);
        var only = Assert.Single(await _repository.ListAsync());
        Assert.Equal(MediaVersionLabels.Mobile, only.Quality);
    }

    [Fact]
    public async Task WhenTheHardwareChanges_TheOldMeasurementNoLongerCounts_AndTheComputerIsMeasuredAgain()
    {
        var runner = Runner();
        await runner.MeasureAsync(CancellationToken.None);
        Assert.False((await runner.GetAsync(CancellationToken.None)).NeedsMeasuring);
        Assert.False(await runner.RemeasureIfHardwareChangedAsync(CancellationToken.None));

        _ffmpeg.Hardware = new HardwareCapabilities { GpuName = "A different card" };
        var afterChange = await runner.GetAsync(CancellationToken.None);
        // Keep the automatic run in flight until the explicit caller has joined it.
        _ffmpeg.HoldConversions = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = await runner.RemeasureIfHardwareChangedAsync(CancellationToken.None);
        var joined = runner.MeasureAsync(CancellationToken.None);
        _ffmpeg.HoldConversions.SetResult();
        await joined;
        var afterRun = await runner.GetAsync(CancellationToken.None);

        Assert.True(afterChange.NeedsMeasuring);
        Assert.False(afterChange.CanStartAutomatic);
        Assert.True(started);
        Assert.False(afterRun.NeedsMeasuring);
        Assert.Equal(runner.CurrentFingerprint, afterRun.HardwareFingerprint);
        Assert.Equal(4, _ffmpeg.Calls.Count);
        Assert.Equal(4, (await _repository.ListAsync()).Count);
    }

    [Fact]
    public async Task AComputerThatWasNeverMeasured_IsNotMeasuredByTheHardwareWatch()
    {
        var started = await Runner().RemeasureIfHardwareChangedAsync(CancellationToken.None);

        Assert.False(started);
        Assert.Empty(_ffmpeg.Calls);
    }

    [Fact]
    public async Task ConcurrentCalls_ShareOneRun()
    {
        _ffmpeg.HoldConversions = new TaskCompletionSource();
        var runner = Runner();

        var first = runner.MeasureAsync(CancellationToken.None);
        await _ffmpeg.FirstCallStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var second = runner.MeasureAsync(CancellationToken.None);
        var requested = await runner.RequestMeasurementAsync(CancellationToken.None);
        var measuringWhileRunning = runner.IsMeasuring;
        var statusWhileRunning = await runner.GetAsync(CancellationToken.None);
        _ffmpeg.HoldConversions.SetResult();
        var outcomes = await Task.WhenAll(first, second);

        Assert.True(requested);
        Assert.True(measuringWhileRunning);
        Assert.True(statusWhileRunning.IsMeasuring);
        Assert.Same(outcomes[0], outcomes[1]);
        Assert.Equal(2, _ffmpeg.Calls.Count); // one run: one test conversion per quality
        Assert.False(runner.IsMeasuring);
    }

    [Fact]
    public async Task AWaitingCallerThatGivesUp_DoesNotStopTheMeasurement()
    {
        _ffmpeg.HoldConversions = new TaskCompletionSource();
        var runner = Runner();
        using var giveUp = new CancellationTokenSource();

        var waiting = runner.MeasureAsync(giveUp.Token);
        await _ffmpeg.FirstCallStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await giveUp.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        _ffmpeg.HoldConversions.SetResult();
        var give = DateTime.UtcNow.AddSeconds(10);
        while ((await _repository.ListAsync()).Count < 2 && DateTime.UtcNow < give)
        {
            await Task.Delay(10);
        }

        Assert.Equal(2, (await _repository.ListAsync()).Count);
        Assert.Equal(2, _ffmpeg.Calls.Count);
    }

    [Fact]
    public async Task TheWatcher_AsksTheRunnerToCheckTheHardware_AndKeepsGoingWhenTheCheckFails()
    {
        var watcher = new ConversionSpeedMeasurementWatcher(new ThrowingRunner(), TimeProvider.System, NullLogger<ConversionSpeedMeasurementWatcher>.Instance);

        await watcher.CheckAsync(CancellationToken.None);

        // Reaching here means the failed check was logged and swallowed, so the watcher would run its next check.
    }

    private ConversionSpeedMeasurementRunner Runner()
    {
        var runner = new ConversionSpeedMeasurementRunner(
            _ffmpeg, _configuration, _repository, new FixedClock(Now, _ffmpeg), NullLogger<ConversionSpeedMeasurementRunner>.Instance);
        _runners.Add(runner);
        return runner;
    }

    /// <summary>The date is fixed; the stopwatch only moves when the video tool spy says a test conversion took time.</summary>
    private sealed class FixedClock(DateTimeOffset now, SpyFfmpeg ffmpeg) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => ffmpeg.Ticks;
    }

    private sealed class ThrowingRunner : IMobileVersionMeasurementRunner
    {
        public Task<bool> RequestMeasurementAsync(CancellationToken cancellationToken) => Task.FromResult(false);

        public Task<MeasurementOutcome> MeasureAsync(CancellationToken cancellationToken) => Task.FromResult(MeasurementOutcome.Failed("spy"));

        public Task<bool> RemeasureIfHardwareChangedAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("the data store is busy");
    }

    /// <summary>A video tool that records every test conversion and makes it take a set time on the spy's own clock.</summary>
    private sealed class SpyFfmpeg : IFFmpegService
    {
        private readonly object _lock = new();
        private long _ticks;

        public bool Available { get; set; } = true;

        public TimeSpan MobileTakes { get; set; } = TimeSpan.FromSeconds(1);

        public TimeSpan HighTakes { get; set; } = TimeSpan.FromSeconds(1);

        public bool FailHigh { get; set; }

        public HardwareCapabilities Hardware { get; set; } = new();

        /// <summary>While set, conversions wait for this signal before finishing.</summary>
        public TaskCompletionSource? HoldConversions { get; set; }

        public TaskCompletionSource FirstCallStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public long Ticks
        {
            get
            {
                lock (_lock)
                {
                    return _ticks;
                }
            }
        }

        public List<string> Calls { get; } = [];

        public string? FfmpegPath => null;

        public string? FfprobePath => null;

        public bool IsAvailable => Available;

        public HardwareCapabilities HardwareCapabilities => Hardware;

        public Task<MediaProbeResult?> ProbeAsync(string filePath, CancellationToken ct = default) => Task.FromResult<MediaProbeResult?>(null);

        public async Task<(int ExitCode, string Output, string Error)> RunAsync(string arguments, CancellationToken ct = default)
        {
            bool first;
            lock (_lock)
            {
                Calls.Add(arguments);
                first = Calls.Count == 1;
            }
            if (first)
            {
                FirstCallStarted.TrySetResult();
            }
            if (HoldConversions is { } hold)
            {
                await hold.Task.WaitAsync(ct);
            }

            var high = arguments.Contains("1920x1080", StringComparison.Ordinal);
            lock (_lock)
            {
                _ticks += (high ? HighTakes : MobileTakes).Ticks;
            }
            return high && FailHigh ? (1, string.Empty, "no graphics card") : (0, string.Empty, string.Empty);
        }
    }
}
