using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>The real <see cref="IRunningProcessControl"/>, over the operating system's process list.</summary>
public sealed class SystemRunningProcessControl(ILogger<SystemRunningProcessControl> logger) : IRunningProcessControl
{
    private static readonly TimeSpan GoneWithin = TimeSpan.FromSeconds(10);

    /// <inheritdoc />
    public RunningProcessFacts? Find(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            if (process.HasExited)
            {
                return null;
            }

            string? path = null;
            try
            {
                path = process.MainModule?.FileName;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
            {
                // The program file of a process this one may not inspect stays unknown, and an unknown file never counts as the same program.
            }

            return new RunningProcessFacts(new DateTimeOffset(process.StartTime.ToUniversalTime()), path);
        }
        catch (ArgumentException)
        {
            return null; // No process has this id.
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            return null; // It ended while being read.
        }
    }

    /// <inheritdoc />
    public bool Stop(int processId, RunningProcessFacts verified)
    {
        try
        {
            // One handle for the check and the kill, so the id cannot move to another program in between.
            using var process = Process.GetProcessById(processId);
            if (process.HasExited)
            {
                return true;
            }

            if (!Matches(process, verified))
            {
                return true; // It is no longer the process that was verified: it is gone as far as the caller is concerned.
            }

            process.Kill(entireProcessTree: true);
            return process.WaitForExit(GoneWithin);
        }
        catch (ArgumentException)
        {
            return true; // Already gone.
        }
        catch (InvalidOperationException)
        {
            return true; // It ended on its own between the check and the kill.
        }
        catch (Exception ex) when (ex is Win32Exception or AggregateException or NotSupportedException)
        {
            // Killing a whole tree reports each child it could not end as one AggregateException; the system can also refuse outright.
            logger.LogWarning(ex, "The process {ProcessId} could not be ended", processId);
            return false;
        }
    }

    private static bool Matches(Process process, RunningProcessFacts verified)
    {
        string? path = null;
        try
        {
            path = process.MainModule?.FileName;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            // Unreadable means unverifiable: it does not match.
        }

        return path is not null
            && string.Equals(path, verified.ExecutablePath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            && new DateTimeOffset(process.StartTime.ToUniversalTime()) == verified.StartedAt;
    }
}
