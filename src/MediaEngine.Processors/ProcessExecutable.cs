using System.ComponentModel;
using System.Diagnostics;

namespace MediaEngine.Processors;

/// <summary>Reads the same executable identity at tool launch and during recovery.</summary>
public static class ProcessExecutable
{
    public static string? ReadPath(Process process)
    {
        try
        {
            // On Linux MainModule depends on executable mappings that may not be visible
            // yet just after exec. The kernel already identifies the program through exe.
            return OperatingSystem.IsLinux()
                ? new FileInfo($"/proc/{process.Id}/exe").LinkTarget
                : process.MainModule?.FileName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception
            or InvalidOperationException or NotSupportedException)
        {
            // Exited or inaccessible. Never substitute a command name for a verified path.
            return null;
        }
    }
}
