using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using MediaEngine.Application.Backups;
using MediaEngine.Contracts.System;

namespace MediaEngine.Application.Tests;

/// <summary>
/// The folder step of a restore (backup and restore spec D25): which library folders of a backup are not on this computer, how an answer
/// re-points the whole library (folder paths only), and what an answer is refused for.
/// </summary>
public sealed class RestoreFolderPlannerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima-restore-folders-{Guid.NewGuid():N}");

    public RestoreFolderPlannerTests() => Directory.CreateDirectory(_root);

    [Fact]
    public void Rewrite_ReplacesTheOldPrefix_ForTheFolderItselfAndEveryFolderUnderIt()
    {
        var moves = new List<(string Old, string New)> { (RestoreFolderPlanner.Normalise(@"D:\Movies"), @"E:\Media\Movies") };

        Assert.Equal(@"E:\Media\Movies", RestoreFolderPlanner.Rewrite(@"D:\Movies", moves));
        Assert.Equal(@"E:\Media\Movies\Kids\Animated", RestoreFolderPlanner.Rewrite(@"D:\Movies\Kids\Animated", moves));
        Assert.Equal(@"E:\Media\Movies\Kids", RestoreFolderPlanner.Rewrite(@"d:\movies\Kids", moves));
    }

    [Fact]
    public void Rewrite_LeavesAFolderAlone_WhenItOnlySharesTheStartOfTheName()
    {
        var moves = new List<(string Old, string New)> { (RestoreFolderPlanner.Normalise(@"D:\Movies"), @"E:\Movies") };

        Assert.Equal(@"D:\MoviesExtra", RestoreFolderPlanner.Rewrite(@"D:\MoviesExtra", moves));
        Assert.Equal(@"D:\Music", RestoreFolderPlanner.Rewrite(@"D:\Music", moves));
    }

    [Fact]
    public void Rewrite_UsesTheLongestMatchingFolder_WhenTwoAnswersCoverOnePath()
    {
        var moves = new List<(string Old, string New)>
        {
            (RestoreFolderPlanner.Normalise(@"D:\Media"), @"E:\All"),
            (RestoreFolderPlanner.Normalise(@"D:\Media\Movies"), @"F:\Films"),
        };

        Assert.Equal(@"F:\Films\Kids", RestoreFolderPlanner.Rewrite(@"D:\Media\Movies\Kids", moves));
        Assert.Equal(@"E:\All\Music", RestoreFolderPlanner.Rewrite(@"D:\Media\Music", moves));
    }

    [Fact]
    public void Rewrite_KeepsTheSeparatorStyleOfTheNewFolder()
    {
        var moves = new List<(string Old, string New)> { (RestoreFolderPlanner.Normalise(@"D:\Movies"), "/mnt/movies") };

        Assert.Equal("/mnt/movies/Kids/Animated", RestoreFolderPlanner.Rewrite(@"D:\Movies\Kids\Animated", moves));
    }

    [Fact]
    public void FindMissing_AsksOnlyAboutTheTopMostMissingFolder_AndNeverAboutOneThatIsHere()
    {
        var here = Directory.CreateDirectory(Path.Combine(_root, "present")).FullName;
        using var archive = ArchiveWith(Libraries(
            ("movies", "Movies", "catalogued", [(@"D:\Movies", true, null), (@"D:\Movies\Kids", true, null), (here, true, null)]),
            ("shows", "TV Shows", "catalogued", [(@"D:\Shows", false, null), (@"d:\movies", true, null)])));

        var missing = RestoreFolderPlanner.FindMissing(archive, Directory.Exists);

        // D:\Movies\Kids is covered by D:\Movies, and the same folder spelled another way is listed once.
        Assert.Equal([@"D:\Movies", @"D:\Shows"], missing.Select(folder => folder.Path).Order().ToList());
        Assert.Equal("Movies", missing.Single(folder => folder.Path == @"D:\Movies").LibraryName);
    }

    [Fact]
    public void FindMissing_LeavesOutFoldersMergedAwayAndPersonalSpaces()
    {
        using var archive = ArchiveWith(Libraries(
            ("movies", "Movies", "catalogued", [(@"D:\Merged", true, "merged"), (@"D:\Kept", true, "none")]),
            ("personal", "Photos", "personal", [(@"D:\Photos", true, null)])));

        var missing = RestoreFolderPlanner.FindMissing(archive, _ => false);

        Assert.Equal([@"D:\Kept"], missing.Select(folder => folder.Path));
    }

    [Fact]
    public void FindMissing_ReturnsNothing_ForABackupWithoutLibrarySettings()
    {
        using var archive = ArchiveWith(null);

        Assert.Empty(RestoreFolderPlanner.FindMissing(archive, _ => false));
    }

    [Fact]
    public void Apply_RewritesOnlyFolderPaths_AndKeepsEverythingElseOfTheFile()
    {
        var newMovies = Directory.CreateDirectory(Path.Combine(_root, "new-movies")).FullName;
        var file = WriteLibraries(Libraries(
            ("movies", "Movies", "catalogued", [(@"D:\Movies", true, null), (@"D:\Movies\Kids", false, null), (@"D:\Shows", true, null)])));
        var before = JsonNode.Parse(File.ReadAllText(file))!;

        var changed = RestoreFolderPlanner.Apply(file, [new RestoreFolderMoveDto(@"D:\Movies", newMovies)], Directory.Exists);

        var after = JsonNode.Parse(File.ReadAllText(file))!;
        var sources = after["libraries"]![0]!["sources"]!.AsArray();
        Assert.Equal(2, changed);
        Assert.Equal(newMovies, sources[0]!["path"]!.GetValue<string>());
        Assert.Equal(Path.Combine(newMovies, "Kids"), sources[1]!["path"]!.GetValue<string>());
        Assert.Equal(@"D:\Shows", sources[2]!["path"]!.GetValue<string>());

        // The folder ids, the pause and the library are exactly as they were: only paths moved.
        before["libraries"]![0]!["sources"]![0]!["path"] = newMovies;
        before["libraries"]![0]!["sources"]![1]!["path"] = Path.Combine(newMovies, "Kids");
        Assert.True(JsonNode.DeepEquals(before, after));
    }

    [Fact]
    public void Apply_MovesTheStorageLocationsUnderTheOldFolderToo()
    {
        var newRoot = Directory.CreateDirectory(Path.Combine(_root, "new-root")).FullName;
        var root = JsonNode.Parse(Libraries(("movies", "Movies", "catalogued", [(@"D:\Media\Movies", true, null)])))!;
        root["storage_locations"] = new JsonArray(new JsonObject { ["id"] = "incoming", ["path"] = @"D:\Media\incoming" }, new JsonObject { ["id"] = "other", ["path"] = @"C:\Other" });
        var file = Path.Combine(_root, "libraries.json");
        File.WriteAllText(file, root.ToJsonString());

        RestoreFolderPlanner.Apply(file, [new RestoreFolderMoveDto(@"D:\Media\Movies", newRoot)], Directory.Exists);

        var locations = JsonNode.Parse(File.ReadAllText(file))!["storage_locations"]!.AsArray();
        Assert.Equal(@"D:\Media\incoming", locations[0]!["path"]!.GetValue<string>());
        Assert.Equal(@"C:\Other", locations[1]!["path"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("relative/folder", "Choose the folder where this one is now")]
    [InlineData("/mnt/../etc", "Choose the folder where this one is now")]
    [InlineData("", "Choose the folder where this one is now")]
    public void Apply_RefusesAnAnswerThatIsNotAFullPath(string newPath, string sentence)
    {
        var file = WriteLibraries(Libraries(("movies", "Movies", "catalogued", [(@"D:\Movies", true, null)])));

        var refused = Assert.Throws<InvalidOperationException>(() =>
            RestoreFolderPlanner.Apply(file, [new RestoreFolderMoveDto(@"D:\Movies", newPath)], _ => true));

        Assert.Contains(sentence, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_RefusesAFolderTheBackupDoesNotHold_AndAFolderThatIsNotThere()
    {
        var file = WriteLibraries(Libraries(("movies", "Movies", "catalogued", [(@"D:\Movies", true, null)])));
        var original = File.ReadAllText(file);

        var unknown = Assert.Throws<InvalidOperationException>(() =>
            RestoreFolderPlanner.Apply(file, [new RestoreFolderMoveDto(@"D:\Elsewhere", "/mnt/there")], _ => true));
        var missing = Assert.Throws<InvalidOperationException>(() =>
            RestoreFolderPlanner.Apply(file, [new RestoreFolderMoveDto(@"D:\Movies", "/mnt/not-here")], _ => false));

        Assert.Contains("not one of the folders in this backup", unknown.Message, StringComparison.Ordinal);
        Assert.Contains("could not be found on this computer", missing.Message, StringComparison.Ordinal);
        Assert.Equal(original, File.ReadAllText(file));
    }

    [Fact]
    public void Apply_DoesNothing_WhenThereAreNoAnswers()
    {
        var file = Path.Combine(_root, "never-written.json");

        Assert.Equal(0, RestoreFolderPlanner.Apply(file, null, _ => true));
        Assert.Equal(0, RestoreFolderPlanner.Apply(file, [], _ => true));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void CountScanning_CountsTheFoldersThatAreNotPaused_AndWhichOfThemAreOffline()
    {
        var file = WriteLibraries(Libraries(
            ("movies", "Movies", "catalogued", [(@"D:\Movies", true, null), (@"D:\Paused", false, null), ("/here", true, null)])));

        var (scanning, offline) = RestoreFolderPlanner.CountScanning(file, path => path == "/here");

        Assert.Equal(2, scanning);
        Assert.Equal(1, offline);
    }

    [Fact]
    public void RestoreRebuildStatus_SaysTheLibraryIsRebuilding_OnlyWhileARestoreHasFoldersToScanAndIngestionIsWorking()
    {
        var libraries = new MediaEngine.Domain.Configuration.LibrariesConfiguration();
        libraries.Libraries.Add(new MediaEngine.Domain.Configuration.LibraryFolderConfig
        {
            Id = "movies",
            Kind = MediaEngine.Domain.Configuration.LibraryKinds.Catalogued,
            Sources = [new() { Id = "a", Path = "/here" }, new() { Id = "b", Path = "/gone" }, new() { Id = "c", Path = "/paused", ScanEnabled = false }],
        });
        bool Exists(string path) => path == "/here";

        var working = RestoreRebuildStatus.Describe(libraries, restoreExists: true, ingestionWorking: true, Exists);
        var idle = RestoreRebuildStatus.Describe(libraries, restoreExists: true, ingestionWorking: false, Exists);
        var noRestore = RestoreRebuildStatus.Describe(libraries, restoreExists: false, ingestionWorking: true, Exists);

        Assert.True(working.Rebuilding);
        Assert.Equal(2, working.FoldersScanning);
        Assert.Equal(1, working.FoldersOffline);
        Assert.False(idle.Rebuilding);
        Assert.False(noRestore.Rebuilding);
        Assert.True(RestoreRebuildStatus.AnyFolderOffline(libraries, Exists));
        Assert.False(RestoreRebuildStatus.AnyFolderOffline(libraries, _ => true));
    }

    // -- helpers -------------------------------------------------------------------------------------------

    private string WriteLibraries(string json)
    {
        var file = Path.Combine(_root, "libraries.json");
        File.WriteAllText(file, json);
        return file;
    }

    private static string Libraries(params (string Id, string Name, string Kind, (string Path, bool Scan, string? Merge)[] Folders)[] libraries)
    {
        var array = new JsonArray();
        var counter = 0;
        foreach (var library in libraries)
        {
            var sources = new JsonArray();
            foreach (var folder in library.Folders)
            {
                var source = new JsonObject
                {
                    ["id"] = "source-" + counter++,
                    ["path"] = folder.Path,
                    ["management_mode"] = "existing_library",
                    ["scan_enabled"] = folder.Scan,
                };
                if (folder.Merge is not null)
                {
                    source["merge_state"] = folder.Merge;
                }

                sources.Add(source);
            }

            array.Add(new JsonObject { ["id"] = library.Id, ["name"] = library.Name, ["kind"] = library.Kind, ["sources"] = sources });
        }

        return new JsonObject { ["schema_version"] = "10.0", ["libraries"] = array }.ToJsonString();
    }

    private static ZipArchive ArchiveWith(string? librariesJson)
    {
        var stream = new MemoryStream();
        using (var writer = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var manifest = writer.CreateEntry("manifest.json");
            using (var entry = new StreamWriter(manifest.Open(), Encoding.UTF8))
            {
                entry.Write("{}");
            }

            if (librariesJson is not null)
            {
                var libraries = writer.CreateEntry("config/libraries.json");
                using var entry = new StreamWriter(libraries.Open(), Encoding.UTF8);
                entry.Write(librariesJson);
            }
        }

        stream.Position = 0;
        return new ZipArchive(stream, ZipArchiveMode.Read);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
