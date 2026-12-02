using System.Runtime.InteropServices;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.Playback;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>
/// Measures how fast this computer converts (spec mobile-versions-of-films D1, D10, WP1): a short test encode of a generated picture at the
/// Mobile size (480p, 700 kbps) and at the High size (1080p), on the encoder the graphics check in Playback settings already found (it is read,
/// never tested again), recorded as times faster than real time with the date and a fingerprint of the hardware. Also tells the conversion
/// queue whether this computer is measured (<see cref="IMeasurementReadiness"/>). One run at a time: callers share it.
/// </summary>
public sealed class ConversionSpeedMeasurementRunner(
    IFFmpegService ffmpeg,
    IConfigurationLoader configuration,
    ConversionSpeedMeasurementRepository measurements,
    TimeProvider clock,
    ILogger<ConversionSpeedMeasurementRunner> logger)
    : IMobileVersionMeasurementRunner, IMeasurementReadiness, IDisposable
{
    internal const string FfmpegNotReadyReason = "The video tool is not ready yet, so this computer could not be measured.";

    private readonly object _gate = new();
    private readonly CancellationTokenSource _stopping = new();
    private Task<MeasurementOutcome>? _running;

    public bool IsMeasuring
    {
        get
        {
            lock (_gate)
            {
                return _running is { IsCompleted: false };
            }
        }
    }

    public string CurrentFingerprint => Describe().Fingerprint;

    public async Task<MeasurementReadinessSnapshot> GetAsync(CancellationToken cancellationToken)
    {
        var stored = await measurements.ListAsync(cancellationToken).ConfigureAwait(false);
        return MeasurementReadinessSnapshot.From(stored, CurrentFingerprint, IsMeasuring);
    }

    public Task<bool> RequestMeasurementAsync(CancellationToken cancellationToken)
    {
        if (!ffmpeg.IsAvailable)
        {
            return Task.FromResult(false);
        }

        _ = StartOrJoin(); // The run reports its own failures (it never throws), so nothing waits on it here.
        return Task.FromResult(true);
    }

    public Task<MeasurementOutcome> MeasureAsync(CancellationToken cancellationToken) =>
        ffmpeg.IsAvailable ? StartOrJoin().WaitAsync(cancellationToken) : Task.FromResult(MeasurementOutcome.Failed(FfmpegNotReadyReason));

    public async Task<bool> RemeasureIfHardwareChangedAsync(CancellationToken cancellationToken)
    {
        if (!ffmpeg.IsAvailable || IsMeasuring)
        {
            return false;
        }

        var snapshot = await GetAsync(cancellationToken).ConfigureAwait(false);
        if (!snapshot.NeedsMeasuring)
        {
            return false;
        }

        // A computer that was never measured waits for first-run setup or a first request; only a measurement that no longer fits is redone.
        var stored = await measurements.ListAsync(cancellationToken).ConfigureAwait(false);
        if (stored.Count == 0)
        {
            return false;
        }

        logger.LogInformation("The encoder or hardware changed since the last conversion speed measurement; measuring this computer again");
        _ = StartOrJoin();
        return true;
    }

    public void Dispose() => _stopping.Cancel();

    /// <summary>The fingerprint of an encoder choice on this hardware: the encoder, the graphics card's name and the processor.</summary>
    internal static string Fingerprint(string encoder, string? graphicsCardName, int processorCount) =>
        $"{encoder}|{(string.IsNullOrWhiteSpace(graphicsCardName) ? "-" : graphicsCardName.Trim())}|{processorCount} cores|{RuntimeInformation.OSArchitecture}";

    private (HlsEncoderChoice Choice, string Fingerprint) Describe()
    {
        // The encoder the setup graphics check found: read from its stored answer, not tested again.
        var choice = AdaptiveHlsService.ChooseEncoder(configuration.LoadTranscoding().HardwareAcceleration, ffmpeg.HardwareCapabilities);
        return (choice, Fingerprint(choice.Encoder, ffmpeg.HardwareCapabilities.GpuName, Environment.ProcessorCount));
    }

    private Task<MeasurementOutcome> StartOrJoin()
    {
        lock (_gate)
        {
            if (_running is null || _running.IsCompleted)
            {
                _running = Task.Run(() => RunAsync(_stopping.Token));
            }

            return _running;
        }
    }

    private async Task<MeasurementOutcome> RunAsync(CancellationToken ct)
    {
        try
        {
            if (!ffmpeg.IsAvailable)
            {
                return MeasurementOutcome.Failed(FfmpegNotReadyReason);
            }

            var (choice, fingerprint) = Describe();
            var recorded = new List<ConversionSpeedMeasurement>();
            string? reason = null;
            foreach (var (label, picture) in new[] { (VersionLabel.Mobile, SyntheticTestEncode.Mobile), (VersionLabel.High, SyntheticTestEncode.Full) })
            {
                var speed = await TimesRealTimeAsync(choice.Encoder, picture, ct).ConfigureAwait(false);
                var measurement = new ConversionSpeedMeasurement(choice.Encoder, label, speed, clock.GetUtcNow(), fingerprint);
                if (!measurement.IsUsable)
                {
                    reason ??= $"The {(label == VersionLabel.Mobile ? "Mobile" : "High")} test conversion did not finish, so that speed could not be measured.";
                    continue;
                }

                await measurements.SaveAsync(new ConversionSpeedMeasurementRow(
                    fingerprint, measurement.Encoder, label == VersionLabel.High ? MediaVersionLabels.High : MediaVersionLabels.Mobile,
                    measurement.TimesRealTime, measurement.MeasuredAt), ct).ConfigureAwait(false);
                recorded.Add(measurement);
                logger.LogInformation("Conversion speed measured: {Quality} {Speed:0.0}x real time on {Encoder}", label, speed, choice.Encoder);
            }

            return new MeasurementOutcome(recorded.Count > 0, reason, recorded);
        }
        catch (OperationCanceledException)
        {
            return MeasurementOutcome.Failed("The measurement was stopped.");
        }
        catch (Exception ex)
        {
            // The run is shared and has no caller to hand an exception to; it is logged and reported as a plain reason so the status shows "not measured".
            logger.LogWarning(ex, "The conversion speed measurement failed");
            return MeasurementOutcome.Failed("The speed of this computer could not be measured.");
        }
    }

    private async Task<double> TimesRealTimeAsync(string encoder, TestPicture picture, CancellationToken ct)
    {
        try
        {
            return await SyntheticTestEncode.RunAsync(ffmpeg, clock, encoder, picture, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return 0; // The test conversion hit its own time limit: it counts as not measured.
        }
    }
}
