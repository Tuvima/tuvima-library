using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Ingestion.Contracts;

namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>
/// Where mobile versions may be written (spec D15): only beside a film in a folder Library manages, and only while file write-back is on.
/// In a Read-only folder, or with write-back off, Library writes nothing, so no version is queued and none is made. It is a plain on or off.
/// </summary>
public sealed class MobileVersionFolderPolicy(ILibraryFolderResolver folders, IConfigurationLoader configuration)
{
    internal const string ReadOnlyFolderReason = "folder is read-only";
    internal const string WriteBackOffReason = "file write-back is off";

    /// <summary>Why no version is made for a film at this path, or null when they are (managed folder and file write-back on).</summary>
    public string? UnavailableReason(string filePath)
    {
        var source = folders.ResolveSourceForPath(filePath)?.Source;
        if (source is null || !source.AllowsFileMutation)
        {
            return ReadOnlyFolderReason;
        }

        var writeBack = configuration.LoadConfig<WriteBackConfiguration>(string.Empty, "writeback") ?? new WriteBackConfiguration();
        return writeBack.Enabled ? null : WriteBackOffReason;
    }

    /// <summary>True when versions may be written beside the film at this path.</summary>
    public bool IsManaged(string filePath) => UnavailableReason(filePath) is null;
}
