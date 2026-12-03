using System.IO.Compression;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using MediaEngine.Contracts.System;
using MediaEngine.Domain.Configuration;

namespace MediaEngine.Application.Backups;

/// <summary>
/// The library folders of a restored backup (backup and restore spec D25). A backup keeps the paths its library folders had, and a new
/// computer or a different drive letter may not have them. This reads those paths from the backup's <c>config/libraries.json</c>, names the
/// ones that are not there, and re-points the whole library when the person says where a folder is now: the folder paths only, with the
/// old path rewritten to the new one in every library folder at or under it. Nothing else in the file changes, and a folder's id stays, so
/// everything keyed to the folder (its first check, kept fixes, kept progress) follows. A folder the person skips keeps its old path and
/// stays offline until it is back (or re-pointed in the library's folder settings).
/// </summary>
public static class RestoreFolderPlanner
{
    internal const string LibrariesEntry = "config/libraries.json";
    internal const string LibrariesFile = "libraries.json";

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>One library folder as the backup holds it.</summary>
    internal sealed record BackupFolder(string Path, string? LibraryName, bool Scans);

    /// <summary>
    /// The folders of the backup that this computer cannot find, as the questions to ask. A folder inside another missing folder is not
    /// asked about: re-pointing the one above moves it too. Each path is listed once.
    /// </summary>
    public static IReadOnlyList<RestoreFolderDto> FindMissing(ZipArchive archive, Func<string, bool> folderExists)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(folderExists);
        var entry = archive.GetEntry(LibrariesEntry);
        if (entry is null)
        {
            return [];
        }

        using var stream = entry.Open();
        return MissingFrom(ReadFolders(JsonNode.Parse(stream)), folderExists);
    }

    /// <summary>The same, read from a libraries file that is already unpacked.</summary>
    internal static IReadOnlyList<RestoreFolderDto> FindMissing(string librariesFile, Func<string, bool> folderExists) =>
        File.Exists(librariesFile) ? MissingFrom(ReadFolders(JsonNode.Parse(File.ReadAllText(librariesFile))), folderExists) : [];

    /// <summary>
    /// How many folders the Engine will scan on its next start (not paused, not merged away) and how many of those this computer cannot
    /// find, read from an unpacked libraries file. The first number is what "your Library is rebuilding from your folders" counts.
    /// </summary>
    internal static (int Scanning, int Offline) CountScanning(string librariesFile, Func<string, bool> folderExists)
    {
        if (!File.Exists(librariesFile))
        {
            return (0, 0);
        }

        var scanning = ReadFolders(JsonNode.Parse(File.ReadAllText(librariesFile))).Where(folder => folder.Scans).ToList();
        return (scanning.Count, scanning.Count(folder => !folderExists(folder.Path)));
    }

    /// <summary>
    /// Writes the person's answers into an unpacked libraries file: every library folder (and storage location) whose path is at or under a
    /// moved folder gets the new path in its place. Returns how many folder paths changed. Each answer is checked first: it must name a
    /// folder the backup holds and a folder that is here now, and a path made of "..", a relative path or an empty one is refused with one
    /// plain sentence, so a doctored request cannot point a library at somewhere the person never chose.
    /// </summary>
    /// <exception cref="InvalidOperationException">An answer is not one the backup can take.</exception>
    internal static int Apply(string librariesFile, IReadOnlyList<RestoreFolderMoveDto>? moves, Func<string, bool> folderExists)
    {
        if (moves is not { Count: > 0 })
        {
            return 0;
        }

        if (!File.Exists(librariesFile))
        {
            throw new InvalidOperationException("This backup holds no library folders to move.");
        }

        var root = JsonNode.Parse(File.ReadAllText(librariesFile)) ?? throw new InvalidOperationException("This backup holds no library folders to move.");
        var known = ReadFolders(root).Select(folder => Normalise(folder.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var checkedMoves = new List<(string Old, string New)>();
        foreach (var move in moves)
        {
            var oldPath = Normalise(move.OldPath);
            var newPath = move.NewPath?.Trim() ?? string.Empty;
            if (oldPath.Length == 0 || newPath.Length == 0 || !IsAbsolute(newPath) || HasParentSegment(newPath) || newPath.Any(char.IsControl))
            {
                throw new InvalidOperationException("Choose the folder where this one is now, as a full path.");
            }

            if (!known.Contains(oldPath))
            {
                throw new InvalidOperationException("That folder is not one of the folders in this backup.");
            }

            if (!folderExists(newPath))
            {
                throw new InvalidOperationException("That folder could not be found on this computer. Choose the folder where it is now.");
            }

            checkedMoves.Add((oldPath, newPath));
        }

        var changed = 0;
        foreach (var node in PathNodes(root).ToList())
        {
            var replaced = Rewrite(node.Value, checkedMoves);
            if (!string.Equals(replaced, node.Value, StringComparison.Ordinal))
            {
                node.Set(replaced);
                changed++;
            }
        }

        if (changed > 0)
        {
            File.WriteAllText(librariesFile, root.ToJsonString(WriteOptions));
        }

        return changed;
    }

    /// <summary>
    /// Rewrites <paramref name="path"/> when it is at or under one of the moved folders (the longest match wins), keeping the part below it
    /// and the separator style of the new path. A path that is not under any of them comes back unchanged.
    /// </summary>
    internal static string Rewrite(string path, IReadOnlyList<(string Old, string New)> moves)
    {
        var normalised = Normalise(path);
        (string Old, string New)? best = null;
        foreach (var move in moves)
        {
            if (IsAtOrUnder(normalised, move.Old) && (best is null || move.Old.Length > best.Value.Old.Length))
            {
                best = move;
            }
        }

        if (best is not { } chosen)
        {
            return path;
        }

        var below = normalised.Length > chosen.Old.Length ? normalised[(chosen.Old.Length + 1)..] : string.Empty;
        var newRoot = chosen.New.TrimEnd('\\', '/');
        if (below.Length == 0)
        {
            return newRoot.Length == 0 ? chosen.New : newRoot;
        }

        var separator = newRoot.Contains('\\') && !newRoot.Contains('/') ? '\\' : '/';
        return newRoot + separator + below.Replace('/', separator);
    }

    private static IReadOnlyList<RestoreFolderDto> MissingFrom(IEnumerable<BackupFolder> folders, Func<string, bool> folderExists)
    {
        var missing = folders
            .Where(folder => !folderExists(folder.Path))
            .GroupBy(folder => Normalise(folder.Path), StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();
        var normalised = missing.Select(folder => Normalise(folder.Path)).ToList();
        return missing
            .Where(folder =>
            {
                var own = Normalise(folder.Path);
                return !normalised.Any(other => other.Length < own.Length && IsAtOrUnder(own, other));
            })
            .Select(folder => new RestoreFolderDto(folder.Path, folder.LibraryName))
            .ToList();
    }

    private static List<BackupFolder> ReadFolders(JsonNode? root)
    {
        var folders = new List<BackupFolder>();
        if (root?["libraries"] is not JsonArray libraries)
        {
            return folders;
        }

        foreach (var library in libraries.OfType<JsonObject>())
        {
            // Only the Library's own folders: a personal space is made by the Library, never by a folder the person pointed it at.
            var kind = library["kind"]?.GetValue<string>();
            if (!string.IsNullOrEmpty(kind) && !string.Equals(kind, LibraryKinds.Catalogued, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var name = library["name"]?.GetValue<string>();
            if (library["sources"] is not JsonArray sources)
            {
                continue;
            }

            foreach (var source in sources.OfType<JsonObject>())
            {
                var path = source["path"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(path) || string.Equals(source["merge_state"]?.GetValue<string>(), LibrarySourceMergeStates.Merged, StringComparison.Ordinal))
                {
                    continue;
                }

                var scans = source["scan_enabled"]?.GetValue<bool>() ?? true;
                folders.Add(new BackupFolder(path.Trim(), string.IsNullOrWhiteSpace(name) ? null : name.Trim(), scans));
            }
        }

        return folders;
    }

    /// <summary>Every folder path the backup holds: library folders and storage locations, so a rewrite keeps the two in step.</summary>
    private static IEnumerable<PathNode> PathNodes(JsonNode root)
    {
        if (root["libraries"] is JsonArray libraries)
        {
            foreach (var library in libraries.OfType<JsonObject>())
            {
                if (library["sources"] is not JsonArray sources)
                {
                    continue;
                }

                foreach (var source in sources.OfType<JsonObject>())
                {
                    if (PathNode.Of(source) is { } node)
                    {
                        yield return node;
                    }
                }
            }
        }

        if (root["storage_locations"] is JsonArray locations)
        {
            foreach (var location in locations.OfType<JsonObject>())
            {
                if (PathNode.Of(location) is { } node)
                {
                    yield return node;
                }
            }
        }
    }

    private sealed record PathNode(JsonObject Owner, string Value)
    {
        public static PathNode? Of(JsonObject owner) =>
            owner["path"] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? new PathNode(owner, text) : null;

        public void Set(string path) => Owner["path"] = path;
    }

    private static bool IsAtOrUnder(string normalisedPath, string normalisedRoot) =>
        string.Equals(normalisedPath, normalisedRoot, StringComparison.OrdinalIgnoreCase)
        || (normalisedPath.Length > normalisedRoot.Length
            && normalisedPath.StartsWith(normalisedRoot, StringComparison.OrdinalIgnoreCase)
            && normalisedPath[normalisedRoot.Length] == '/');

    /// <summary>One comparable spelling of a path: forward slashes, no trailing slash. It keeps the case, so the caller compares without regard to it.</summary>
    internal static string Normalise(string? path)
    {
        var text = (path ?? string.Empty).Trim().Replace('\\', '/');
        return text.Length > 1 ? text.TrimEnd('/') : text;
    }

    private static bool IsAbsolute(string path) =>
        path.StartsWith('/')
        || path.StartsWith(@"\\", StringComparison.Ordinal)
        || (path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/');

    private static bool HasParentSegment(string path) =>
        path.Replace('\\', '/').Split('/').Any(segment => segment == "..");
}
