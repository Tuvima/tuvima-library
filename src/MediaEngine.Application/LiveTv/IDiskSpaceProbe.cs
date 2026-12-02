namespace MediaEngine.Application.LiveTv;

/// <summary>Free space on the drive that holds a folder (spec live-tv-and-dvr: the disk guard).</summary>
public interface IDiskSpaceProbe
{
    /// <summary>Bytes free where <paramref name="path"/> lives, or null when that cannot be read (a network share, say).</summary>
    long? FreeBytes(string path);
}

/// <summary>Reads free space from the drive or mount whose root is the longest match for the path.</summary>
public sealed class DriveDiskSpaceProbe : IDiskSpaceProbe
{
    public long? FreeBytes(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            DriveInfo? best = null;
            var bestLength = -1;
            foreach (var drive in DriveInfo.GetDrives())
            {
                var root = drive.RootDirectory.FullName;
                var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
                if (root.Length > bestLength && (full.Equals(root, comparison) || full.StartsWith(prefix, comparison)))
                {
                    best = drive;
                    bestLength = root.Length;
                }
            }

            return best is { IsReady: true } ? best.AvailableFreeSpace : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Free space is unknown for this location (a network share); the guard then lets the recording go on and the disk itself reports a full drive.
            _ = ex;
            return null;
        }
    }
}
