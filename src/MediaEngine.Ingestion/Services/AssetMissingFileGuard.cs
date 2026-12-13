using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Contracts;
using MediaEngine.Ingestion.Contracts;

namespace MediaEngine.Ingestion.Services;

/// <summary>What is known about the file a record points at.</summary>
public enum AssetFileState
{
    /// <summary>The file is where the record says.</summary>
    Present,

    /// <summary>The file is not there, and its folder and drive can be reached, so it really is gone from that place.</summary>
    Gone,

    /// <summary>The file is not there but that proves nothing: its drive or folder is away, or a move or filing of it is under way.</summary>
    Unknown,
}

/// <summary>
/// The one rule for "is this file really missing?". An offline drive, a move in progress or a filing part-way through
/// must never cost a record its match, edits and history (spec "Safe intake and recovery" D3 and D4). Shared by the start-up
/// and scheduled tidy-up and by intake, so the two always agree.
/// </summary>
public sealed class AssetMissingFileGuard
{
    private readonly ILibraryFolderResolver? _libraryFolders;
    private readonly IImportFolderService? _importFolders;
    private readonly ImportFilingJournal? _importJournal;
    private readonly IFileMoveInProgress? _moveInProgress;

    public AssetMissingFileGuard(
        ILibraryFolderResolver? libraryFolders = null,
        IImportFolderService? importFolders = null,
        ImportFilingJournal? importJournal = null,
        IFileMoveInProgress? moveInProgress = null)
    {
        _libraryFolders = libraryFolders;
        _importFolders = importFolders;
        _importJournal = importJournal;
        _moveInProgress = moveInProgress;
    }

    /// <summary>Why the answer is <see cref="AssetFileState.Unknown"/>, for the log. Empty otherwise.</summary>
    public async Task<(AssetFileState State, string Reason)> JudgeAsync(MediaAsset asset, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(asset);
        if (File.Exists(asset.FilePathRoot))
        {
            return (AssetFileState.Present, string.Empty);
        }

        // A file Library is moving right now is not missing: the move owns it until the move is checked or undone.
        if (_moveInProgress is not null
            && await _moveInProgress.HasMoveForAssetAsync(asset.Id, ct).ConfigureAwait(false))
        {
            return (AssetFileState.Unknown, "its file is being moved");
        }

        // A file in the Import folder is only missing for real when the folder is reachable and no filing of it is part-way through.
        if (_importFolders?.GetImportPath() is { } importPath
            && _importFolders.IsInImportFolder(asset.FilePathRoot)
            && (!Directory.Exists(importPath) || _importJournal?.IsInProgress(asset.Id) == true))
        {
            return (AssetFileState.Unknown, "the Import folder is unavailable or the file is being filed");
        }

        var configured = _libraryFolders?.ResolveSourceForPath(asset.FilePathRoot);
        if (configured is not null && !IsSourceAvailable(configured.Source.Path))
        {
            return (AssetFileState.Unknown, $"its folder {configured.Source.Path} cannot be reached");
        }

        if (configured is null && !IsDriveAvailable(asset.FilePathRoot))
        {
            return (AssetFileState.Unknown, "its drive cannot be reached");
        }

        // File.Exists also reports false on an access error below a reachable root.
        try
        {
            _ = File.GetAttributes(asset.FilePathRoot);
            return (AssetFileState.Present, string.Empty);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return (AssetFileState.Gone, string.Empty);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (AssetFileState.Unknown, "the file could not be inspected");
        }
    }

    /// <summary>True when a configured library folder can be reached right now.</summary>
    public static bool IsSourceAvailable(string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return false;
        }

        try
        {
            return Directory.Exists(Path.GetFullPath(sourcePath));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            _ = ex;
            return false;
        }
    }

    private static bool IsDriveAvailable(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            return !string.IsNullOrEmpty(root) && Directory.Exists(root);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            _ = ex;
            return false;
        }
    }
}
