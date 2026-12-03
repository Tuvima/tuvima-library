namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>What the system says about a process that is running: when it started and which program file it runs.</summary>
public sealed record RunningProcessFacts(DateTimeOffset StartedAt, string? ExecutablePath);

/// <summary>
/// Looks at and ends one process by id. It only does what it is told for an id the caller has already checked against the facts it noted when it
/// started the process (see <see cref="ConversionProcessMarker"/>); it never looks for a process by name.
/// </summary>
public interface IRunningProcessControl
{
    /// <summary>The facts of the process with this id, or null when no such process is running.</summary>
    RunningProcessFacts? Find(int processId);

    /// <summary>
    /// Ends the process and what it started, and waits a short while for it to be gone. The process is read again first and ended only if it
    /// still is the one in <paramref name="verified"/> (so an id handed to another program in between is never ended). True when it is gone,
    /// false when it could not be ended.
    /// </summary>
    bool Stop(int processId, RunningProcessFacts verified);
}
