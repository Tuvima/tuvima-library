using System.Text.RegularExpressions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// The Engine's connection points read the request, call one service and shape the answer (health pass WP19). This records how big the
/// largest connection-point file is today and how many of them reach the data store themselves, and fails when either goes up. Each
/// WP19 change that thins a file lowers that file's own ceiling here; a ceiling is never raised.
/// </summary>
public sealed class ConnectionPointSizeRatchetGuardrailTests
{
    // Every ceiling is a chain of the values it has had, oldest first; the last one is the ceiling in force. Lowering a ceiling appends the
    // new value, so the old one stays visible in the diff, and the chain must never rise (TheCeilingChainsOnlyGoDown).

    // The line count of the largest connection-point file in the Engine (PluginEndpoints.cs today; it was CollectionEndpoints.cs until WP19 file 2, ItemCanonicalEndpoints.cs until WP19 file 3, ViewEndpoints.cs until file 4 and SettingsEndpoints.cs until file 5).
    private static readonly int[] LargestConnectionPointFileChain = [2786, 2414, 1972, 1954, 1599, 1597];

    // Every file in the Metadata connection point (MetadataEndpoints*.cs) holds at most this many lines (done in WP19 file 1; the largest is lower).
    private static readonly int[] MetadataFileChain = [800];

    // Every file in the Collection connection point (Collection*Endpoints.cs) holds at most this many lines (done in WP19 file 2; the largest is lower).
    private static readonly int[] CollectionFileChain = [800];

    // Every file in the Item connection point (ItemCanonicalEndpoints*.cs) holds at most this many lines (done in WP19 file 3; the largest is lower).
    private static readonly int[] ItemCanonicalFileChain = [800];

    // Every file in the Settings connection point (SettingsEndpoints*.cs) holds at most this many lines (done in WP19 file 5; the largest is lower).
    private static readonly int[] SettingsFileChain = [800];
    // Every file in the View connection point (ViewEndpoints*.cs) holds at most this many lines (done in WP19 file 4; the largest is lower).
    private static readonly int[] ViewFileChain = [800];

    // Connection-point files that do not have a ceiling of their own may not pass the largest of them today (PluginEndpoints.cs).
    private static readonly int[] UnlistedFileChain = [1599, 1597];

    // Connection points that still hold their own queries or open their own connection (IDatabaseConnection, CreateConnection, Dapper, SQLite).
    private static readonly int[] FilesHoldingTheirOwnConnectionChain = [2, 1];

    // Connection points that import the data store module at all (repositories and read services included).
    private static readonly int[] FilesImportingTheDataStoreModuleChain = [45, 44, 43, 42, 41];

    // Service files (under Services/) that import the connection-point module (MediaEngine.Api.Endpoints): a service never reaches back into a connection point (done in the WP19 close-out; it was 19).
    private static readonly int[] ServiceFilesImportingConnectionPointsChain = [19, 0];

    // The large files WP19 thinned: CollectionEndpoints.cs, ItemCanonicalEndpoints.cs and SettingsEndpoints.cs sit at their caps, and ViewEndpoints.cs sits at its size after file 4. Each change appends a lower number to the file's own chain.
    private static readonly Dictionary<string, int[]> LargeFileChains = new(StringComparer.Ordinal)
    {
        ["CollectionEndpoints.cs"] = [2786, 800],
        ["ItemCanonicalEndpoints.cs"] = [2414, 800],
        ["SettingsEndpoints.cs"] = [1972, 800],
        ["ViewEndpoints.cs"] = [1954, 191],
    };

    private static int LargestConnectionPointFile => LargestConnectionPointFileChain[^1];

    private static int MetadataFileCeiling => MetadataFileChain[^1];

    private static int CollectionFileCeiling => CollectionFileChain[^1];

    private static int ItemCanonicalFileCeiling => ItemCanonicalFileChain[^1];

    private static int SettingsFileCeiling => SettingsFileChain[^1];
    private static int ViewFileCeiling => ViewFileChain[^1];

    private static int UnlistedFileCeiling => UnlistedFileChain[^1];

    private static int ServiceFilesImportingConnectionPoints => ServiceFilesImportingConnectionPointsChain[^1];

    private static int FilesHoldingTheirOwnConnection => FilesHoldingTheirOwnConnectionChain[^1];

    private static int FilesImportingTheDataStoreModule => FilesImportingTheDataStoreModuleChain[^1];

    private static Dictionary<string, int> LargeFileCeilings => LargeFileChains.ToDictionary(item => item.Key, item => item.Value[^1], StringComparer.Ordinal);

    private static readonly Regex DataStoreConnection = new(
        @"\bIDatabaseConnection\b|\bCreateConnection\s*\(|\bDapper\b|\bMicrosoft\.Data\.Sqlite\b|\bSqliteConnection\b|\bIDbConnection\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex DataStoreImport = new(
        @"^using\s+(static\s+)?MediaEngine\.Storage\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Multiline);

    private static readonly Regex ConnectionPointImport = new(
        @"^[ \t]*(global\s+)?using\s+(static\s+)?(\w+\s*=\s*)?MediaEngine\.Api\.Endpoints\b",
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
    public void EveryItemConnectionPointFile_HoldsAtMostEightHundredLines()
    {
        var offenders = Sizes()
            .Where(item => item.Name.StartsWith("ItemCanonicalEndpoints", StringComparison.Ordinal) && item.Lines > ItemCanonicalFileCeiling)
            .Select(item => $"{item.Name}: {item.Lines}").ToList();

        Assert.True(offenders.Count == 0, "Item connection-point files hold more than " + ItemCanonicalFileCeiling + " lines; move the logic into a service: " + string.Join("; ", offenders));
    }

    [Fact]
    public void EverySettingsConnectionPointFile_HoldsAtMostEightHundredLines()
    {
        var offenders = Sizes()
            .Where(item => item.Name.StartsWith("SettingsEndpoints", StringComparison.Ordinal) && item.Lines > SettingsFileCeiling)
            .Select(item => $"{item.Name}: {item.Lines}").ToList();

        Assert.True(offenders.Count == 0, "Settings connection-point files hold more than " + SettingsFileCeiling + " lines; move the logic into a service: " + string.Join("; ", offenders));
    }

    [Fact]
    public void EveryViewConnectionPointFile_HoldsAtMostEightHundredLines()
    {
        var offenders = Sizes()
            .Where(item => item.Name.StartsWith("ViewEndpoints", StringComparison.Ordinal) && item.Lines > ViewFileCeiling)
            .Select(item => $"{item.Name}: {item.Lines}").ToList();

        Assert.True(offenders.Count == 0, "View connection-point files hold more than " + ViewFileCeiling + " lines; move the logic into a service: " + string.Join("; ", offenders));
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
                && !item.Name.StartsWith("ItemCanonicalEndpoints", StringComparison.Ordinal)
                && !item.Name.StartsWith("SettingsEndpoints", StringComparison.Ordinal)
                && !item.Name.StartsWith("ViewEndpoints", StringComparison.Ordinal)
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
    public void NoMoreServiceFilesImportTheConnectionPointModule_ThanRecordedToday()
    {
        // Only a real using line counts; a logger name such as "MediaEngine.Api.Endpoints.ItemCanonicalEndpoints" in a string does not.
        var folder = Path.Combine(FindRepoRoot(), "src", "MediaEngine.Api", "Services");
        var importing = Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)
            .Where(path => ConnectionPointImport.IsMatch(File.ReadAllText(path)))
            .Select(path => Path.GetRelativePath(folder, path).Replace('\\', '/'))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            importing.Count == ServiceFilesImportingConnectionPoints,
            $"{importing.Count} service files import the connection-point module (MediaEngine.Api.Endpoints); the ratchet records {ServiceFilesImportingConnectionPoints} (a service never reaches back into a connection point; move the shared helper into the services): " + string.Join(", ", importing));
    }

    [Fact]
    public void TheCeilingChainsOnlyGoDown()
    {
        var chains = new Dictionary<string, int[]>(StringComparer.Ordinal)
        {
            [nameof(LargestConnectionPointFileChain)] = LargestConnectionPointFileChain,
            [nameof(MetadataFileChain)] = MetadataFileChain,
            [nameof(CollectionFileChain)] = CollectionFileChain,
            [nameof(ItemCanonicalFileChain)] = ItemCanonicalFileChain,
            [nameof(SettingsFileChain)] = SettingsFileChain,
            [nameof(ViewFileChain)] = ViewFileChain,
            [nameof(UnlistedFileChain)] = UnlistedFileChain,
            [nameof(FilesHoldingTheirOwnConnectionChain)] = FilesHoldingTheirOwnConnectionChain,
            [nameof(FilesImportingTheDataStoreModuleChain)] = FilesImportingTheDataStoreModuleChain,
            [nameof(ServiceFilesImportingConnectionPointsChain)] = ServiceFilesImportingConnectionPointsChain,
        };
        foreach (var (file, chain) in LargeFileChains)
        {
            chains[file] = chain;
        }

        var rising = chains
            .Where(item => item.Value.Length == 0 || item.Value.Zip(item.Value.Skip(1), (older, newer) => newer > older).Any(rose => rose))
            .Select(item => item.Key + ": " + string.Join(" -> ", item.Value))
            .ToList();

        Assert.True(rising.Count == 0, "A ceiling was raised (or its chain is empty); a chain only ever goes down: " + string.Join("; ", rising));
    }

    [Fact]
    public void ThePlainCeilingsStayInOrder()
    {
        Assert.True(MetadataFileCeiling <= UnlistedFileCeiling && CollectionFileCeiling <= UnlistedFileCeiling && ItemCanonicalFileCeiling <= UnlistedFileCeiling && SettingsFileCeiling <= UnlistedFileCeiling && ViewFileCeiling <= UnlistedFileCeiling && UnlistedFileCeiling <= LargestConnectionPointFile);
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
