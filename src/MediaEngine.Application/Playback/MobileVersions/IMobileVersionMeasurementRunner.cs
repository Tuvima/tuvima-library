namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>What one speed measurement found: the speeds it could record (Mobile and High), or a plain reason nothing was recorded.</summary>
public sealed record MeasurementOutcome(bool Measured, string? Reason, IReadOnlyList<ConversionSpeedMeasurement> Measurements)
{
    public static MeasurementOutcome Failed(string reason) => new(false, reason, []);
}

/// <summary>
/// Runs the short test encode that measures how fast this computer converts (spec D1, WP1) and stores the answer. Only one measurement runs at
/// a time: a call made while one is running joins it.
/// </summary>
public interface IMobileVersionMeasurementRunner
{
    /// <summary>
    /// Asks for a measurement ("Measure again") and returns at once. True when one is running (started now or already going), false when none
    /// could be started (the video tool is not ready).
    /// </summary>
    Task<bool> RequestMeasurementAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Measures and waits for the answer (the end of first-run setup calls this). A measurement that is already running is joined, not repeated.
    /// Cancelling the caller stops the wait, not the measurement.
    /// </summary>
    Task<MeasurementOutcome> MeasureAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Starts a measurement in the background when this computer was measured before but the encoder or hardware is not the one that was measured
    /// (spec D1). Returns true when one was started.
    /// </summary>
    Task<bool> RemeasureIfHardwareChangedAsync(CancellationToken cancellationToken);
}
