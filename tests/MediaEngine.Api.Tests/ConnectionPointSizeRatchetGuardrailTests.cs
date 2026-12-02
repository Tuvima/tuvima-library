using System.Text.RegularExpressions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// The Engine's connection points read the request, call one service and shape the answer (health pass WP19). This records how big the
/// largest connection-point file is today and how many of them reach the data store themselves, and fails when either goes up. Each
/// WP19 change that thins a file lowers that file's own ceiling here; a ceiling is never raised.
/// </summary>
public sealed class ConnectionPointSizeRatchetGuardrailTests
{
    // The line count of the largest connection-point file in the Engine today (ItemCanonicalEndpoints.cs).
    private const int LargestConnectionPointFile = 2414;

    // Every file in the Metadata connection point (MetadataEndpoints*.cs) holds at most this many lines (done in WP19 file 1; the largest is lower).
    private const int MetadataFileCeiling = 800;

    // Every file in the Collection connection point (Collection*Endpoints.cs) holds at most this many lines (done in WP19 file 2; the largest is lower).
    private const int CollectionFileCeiling = 800;

    // Connection-point files that do not have a ceiling of their own may not pass the largest of them today (PluginEndpoints.cs).
    private const int UnlistedFileCeiling = 1599;

    // Connection points that still hold their own queries or open their own connection (IDatabaseConnection, CreateConnection, Dapper, SQLite).
    private const int FilesHoldingTheirOwnConnection = 2;

    // Connection points that import the data store module at all (repositories and read services included).
    private const int FilesImportingTheDataStoreModule = 44;

    // The three large files that are still to be thinned (WP19 files 3 to 5). Each later change lowers its own number.
    private static readonly Dictionary<string, int> LargeFileCeilings = new(StringComparer.Ordinal)
    {
        ["ItemCanonicalEndpoints.cs"] = 2414,
        ["SettingsEndpoints.cs"] = 1972,
        ["ViewEndpoints.cs"] = 1954,
    };

    private static readonly Regex DataStoreConnection = new(
        @"\bIDatabaseConnection\b|\bCreateConnection\s*\(|\bDapper\b|\bMicrosoft\.Data\.Sqlite\b|\bSqliteConnection\b|\bIDbConnection\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex DataStoreImport = new(
        @"^using\s+(static\s+)?MediaEngine\.Storage\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Multiline);

    // Whole-line comments (// and ///) and block comments, so a mention in prose does not count.
    private static readonly Regex Comments = new(
        @"^[ \t]*//[^\n]*$|/\*.*?\*/",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Multiline | RegexOptions.Singleline);

    [Fact]
    public void NoConnectionPointFile_IsLargerThanTheLargestOneRecordedToday()
    {
        var offenders = Sizes().Where(item => item.Lines > LargestConnectionPointFile)
            .Select(item => $"{item.Name}: {item.Lines}").ToList();

        Assert.True(offenders.Count == 0, "These connection-point files are larger than the largest recorded today (" + LargestConnectionPointFile + "): " + string.Join("; ", offenders));
    }

    [Fact]
    public void TheRecordedLargestConnectionPointFile_IsStillTheLargest()
    {
        // When the largest file shrinks, lower the recorded number so the ratchet follows it down.
        var largest = Sizes().Max(item => item.Lines);

        Assert.True(
            largest == LargestConnectionPointFile,
            $"The largest connection-point file has {largest} lines but the ratchet records {LargestConnectionPointFile}: lower {nameof(LargestConnectionPointFile)}.");
    }

    [Fact]
    public void EveryMetadataConnectionPointFile_HoldsAtMostEightHundredLines()
    {
        var offenders = Sizes()
            .Where(item => item.Name.StartsWith("MetadataEndpoint", StringComparison.Ordinal) && item.Lines > MetadataFileCeiling)
            .Select(item => $"{item.Name}: {item.Lines}").ToList();

        Assert.True(offenders.Count == 0, "Metadata connection-point files hold more than " + MetadataFileCeiling + " lines; move the logic into a service: " + string.Join("; ", offenders));
    }

    [Fact]
    public void EveryCollectionConnectionPointFile_HoldsAtMostEightHundredLines()
    {
        var offenders = Sizes()
            .Where(item => item.Name.StartsWith("Collection", StringComparison.Ordinal) && item.Lines > CollectionFileCeiling)
            .Select(item => $"{item.Name}: {item.Lines}").ToList();

        Assert.True(offenders.Count == 0, "Collection connection-point files hold more than " + CollectionFileCeiling + " lines; move the logic into a service: " + string.Join("; ", offenders));
    }

    [Fact]
    public void ALargeConnectionPointFile_NeverGrowsPastItsCeiling()
    {
        var sizes = Sizes().ToDictionary(item => item.Name, item => item.Lines, StringComparer.Ordinal);
        var offenders = LargeFileCeilings
            .Where(ceiling => !sizes.TryGetValue(ceiling.Key, out var lines) || lines > ceiling.Value)
            .Select(ceiling => $"{ceiling.Key}: {(sizes.TryGetValue(ceiling.Key, out var lines) ? lines : -1)} lines, ceiling {ceiling.Value}")
            .ToList();

        Assert.True(offenders.Count == 0, "These files grew past their ceiling (or are gone: remove the entry once the file is thin): " + string.Join("; ", offenders));
    }

    [Fact]
    public void AConnectionPointFileWithoutACeilingOfItsOwn_StaysUnderTheLargestUnlistedFile()
    {
        var offenders = Sizes()
            .Where(item => !LargeFileCeilings.ContainsKey(item.Name)
                && !item.Name.StartsWith("MetadataEndpoint", StringComparison.Ordinal)
                && !item.Name.StartsWith("Collection", StringComparison.Ordinal)
                && item.Lines > UnlistedFileCeiling)
            .Select(item => $"{item.Name}: {item.Lines}").ToList();

        Assert.True(offenders.Count == 0, "These files are larger than " + UnlistedFileCeiling + " lines and have no ceiling of their own: " + string.Join("; ", offenders));
    }

    [Fact]
    public void NoMoreConnectionPointsHoldTheirOwnConnection_ThanRecordedToday()
    {
        var holding = Files().Where(file => DataStoreConnection.IsMatch(WithoutComments(file.Text))).Select(file => file.Name).OrderBy(name => name, StringComparer.Ordinal).ToList();

        Assert.True(
            holding.Count == FilesHoldingTheirOwnConnection,
            $"{holding.Count} connection points reach the data store with their own connection; the ratchet records {FilesHoldingTheirOwnConnection} (lower the number when one moves, never raise it): " + string.Join(", ", holding));
    }

    [Fact]
    public void NoMoreConnectionPointsImportTheDataStoreModule_ThanRecordedToday()
    {
        var importing = Files().Where(file => DataStoreImport.IsMatch(file.Text)).Select(file => file.Name).OrderBy(name => name, StringComparer.Ordinal).ToList();

        Assert.True(
            importing.Count == FilesImportingTheDataStoreModule,
            $"{importing.Count} connection points import the data store module; the ratchet records {FilesImportingTheDataStoreModule} (lower the number when one stops, never raise it).");
    }

    [Fact]
    public void TheCeilingsOnlyGoDown()
    {
        Assert.True(MetadataFileCeiling <= UnlistedFileCeiling && CollectionFileCeiling <= UnlistedFileCeiling && UnlistedFileCeiling <= LargestConnectionPointFile);
        Assert.All(LargeFileCeilings.Values, ceiling => Assert.True(ceiling <= LargestConnectionPointFile));
    }

    private static string WithoutComments(string text) => Comments.Replace(text, string.Empty);

    private static IEnumerable<(string Name, string Text)> Files()
    {
        var folder = Path.Combine(FindRepoRoot(), "src", "MediaEngine.Api", "Endpoints");
        return Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)
            .Select(path => (Name: Path.GetRelativePath(folder, path).Replace('\\', '/'), Text: File.ReadAllText(path)));
    }

    private static IEnumerable<(string Name, int Lines)> Sizes() => Files()
        .Select(file => (file.Name, Lines: file.Text.Split('\n').Length - (file.Text.EndsWith('\n') ? 1 : 0)));

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MediaEngine.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Could not locate repository root.");
    }
}
