using System.ComponentModel;
using System.Diagnostics;

namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>The real <see cref="IRunningProcessControl"/>, over the operating system's process list.</summary>
public sealed class SystemRunningProcessControl : IRunningProcessControl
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
    public bool Stop(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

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
        catch (Win32Exception)
        {
            return false; // The system refused (not this program's process to end, or it is mid-exit).
        }
    }
}
