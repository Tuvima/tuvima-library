namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>
/// Runs the short test encode that measures how fast this computer converts (spec D1, WP1) and stores the answer. The Engine connection point
/// "Measure again" only asks for it through this port; the real runner is added by the packet that wires the measurement.
/// </summary>
public interface IMobileVersionMeasurementRunner
{
    /// <summary>Asks for a measurement. Returns true when one was started, false when none could be (nothing is measuring yet).</summary>
    Task<bool> RequestMeasurementAsync(CancellationToken cancellationToken);
}

/// <summary>
/// The stand-in until the measurement is wired (a later packet): it starts nothing, so the computer stays "not measured yet" and no automatic
/// conversion starts (spec A1). The real runner replaces this registration.
/// </summary>
public sealed class NotYetMeasuredMeasurementRunner : IMobileVersionMeasurementRunner
{
    public Task<bool> RequestMeasurementAsync(CancellationToken cancellationToken) => Task.FromResult(false);
}
