using MediaEngine.Domain.Configuration;

namespace MediaEngine.Application.Backups;

/// <summary>
/// What the restore summary needs to say "Your Library is rebuilding from your folders" (backup and restore spec D24). The Engine scans every
/// configured folder that is not paused on each start, with no button to press, so after a restore the Library fills itself from those
/// folders. This counts the folders being scanned and the ones that are offline (their path is not on this computer, so there is nothing to
/// scan yet), and says the Library is rebuilding while there is a restore to report on and the ingestion queue is still working.
/// </summary>
public static class RestoreRebuildStatus
{
    /// <summary>The folders the Engine scans, the ones among them that are offline, and whether the Library is rebuilding right now.</summary>
    public readonly record struct Summary(bool Rebuilding, int FoldersScanning, int FoldersOffline);

    /// <summary>
    /// True when any folder of a catalogued library, switched off or not, is not on this computer right now. The waiting clock of restored
    /// state does not run while this is true (spec D25): a title whose file is on an offline folder cannot come back yet. A folder merged
    /// away holds nothing any more and does not count.
    /// </summary>
    public static bool AnyFolderOffline(LibrariesConfiguration libraries, Func<string, bool> folderExists)
    {
        ArgumentNullException.ThrowIfNull(libraries);
        ArgumentNullException.ThrowIfNull(folderExists);
        return libraries.Libraries
            .Where(library => string.Equals(library.Kind, LibraryKinds.Catalogued, StringComparison.OrdinalIgnoreCase))
            .SelectMany(library => library.CataloguedSources)
            .Any(source => !folderExists(source.Path));
    }

    /// <summary>
    /// The folders that are scanned on each start are the catalogued libraries' folders that are not switched off and not merged away. A
    /// folder held for its first check is still scanned (nothing is filed in it until an administrator decides), so it is counted.
    /// </summary>
    public static Summary Describe(LibrariesConfiguration libraries, bool restoreExists, bool ingestionWorking, Func<string, bool> folderExists)
    {
        ArgumentNullException.ThrowIfNull(libraries);
        ArgumentNullException.ThrowIfNull(folderExists);
        var scanned = libraries.Libraries
            .Where(library => string.Equals(library.Kind, LibraryKinds.Catalogued, StringComparison.OrdinalIgnoreCase))
            .SelectMany(library => library.ScannableSources)
            .Select(source => source.Path)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var offline = scanned.Count(path => !folderExists(path));
        return new Summary(restoreExists && ingestionWorking && scanned.Count > offline, scanned.Count, offline);
    }
}
