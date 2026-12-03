using System.Text.RegularExpressions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Query text lives in the data store module (health pass WP18). The Engine shell (<c>src/MediaEngine.Api</c>) asks read blueprints in
/// <c>src/MediaEngine.Storage</c> for rows; it does not write queries itself. Files that still hold query text are listed here and the
/// list only gets shorter: a new file with query text fails the first test, and a listed file whose query text has moved fails the second
/// until it is taken off the list. Developer support is the only permanent exception, and each file names why.
/// </summary>
public sealed class QueryTextAllowListGuardrailTests
{
    // Statements as they are written in this codebase: upper-case keywords in a string. The whole file is matched, so a statement whose
    // keywords sit on different lines (UPDATE table, then SET on the next line) is still found. Comments are removed first.
    private static readonly Regex QueryText = new(
        @"\b(SELECT|INSERT\s+INTO|INSERT\s+OR|DELETE\s+FROM|WITH\s+RECURSIVE)\b|\bUPDATE\s+\w+\s+SET\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // Whole-line comments (// and ///) and block comments. A // inside a string, such as a web address, is left alone.
    private static readonly Regex Comments = new(
        @"^[ \t]*//[^\n]*$|/\*.*?\*/",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Multiline | RegexOptions.Singleline);

    // The number of files that waited to move when the list was recorded (the ratchet: it is only ever lowered).
    private const int WaitingToMoveCeiling = 0;

    // The ceiling recorded when group 1 (ReadServices) moved. The ceiling may be lowered as groups move, never raised above this.
    private const int CeilingAfterGroup1 = 55;

    // The ceiling recorded when group 2 (Details) moved.
    private const int CeilingAfterGroup2 = 39;

    // The ceiling recorded when group 3 (Display) moved.
    private const int CeilingAfterGroup3 = 31;

    // The ceiling recorded when group 4 (EditSession) moved.
    private const int CeilingAfterGroup4 = 26;

    // The ceiling recorded when group 5 (Playback) moved.
    private const int CeilingAfterGroup5 = 22;

    // The ceiling recorded when group 6 (View) moved.
    private const int CeilingAfterGroup6 = 18;

    // The ceiling recorded when group 7 (Security) moved.
    private const int CeilingAfterGroup7 = 15;

    // The ceiling recorded when group 8 (Matching) moved.
    private const int CeilingAfterGroup8 = 12;

    // The ceiling recorded when group 9 (Reading) moved.
    private const int CeilingAfterGroup9 = 10;

    // The ceiling recorded when group 10 (the first five loose Services files) moved.
    private const int CeilingAfterGroup10 = 5;

    // Permanent exceptions: developer support only (Development-only tools and the ingestion baseline tool). Each says why it may hold query text.
    private static readonly Dictionary<string, string> DeveloperSupport = new(StringComparer.Ordinal)
    {
        ["src/MediaEngine.Api/DevSupport/BaselineExport.cs"] = "the ingestion baseline tool exports what an ingestion run produced straight from the data store",
        ["src/MediaEngine.Api/DevSupport/BaselineOpenStore.cs"] = "the ingestion baseline tool opens a run's data store to read its state",
        ["src/MediaEngine.Api/DevSupport/BaselinePrepare.cs"] = "the ingestion baseline tool prepares a data store before a baseline run",
        ["src/MediaEngine.Api/DevSupport/BaselineWait.cs"] = "the ingestion baseline tool polls ingestion state to know when a run has settled",
        ["src/MediaEngine.Api/DevSupport/ContributorEditionRepair.cs"] = "a Development-only repair tool for sample data",
        ["src/MediaEngine.Api/DevSupport/DevHarnessResetService.cs"] = "the Development reset lists and empties every table by name",
        ["src/MediaEngine.Api/DevSupport/IntegrationTestEndpoints.cs"] = "Development-only test actions that seed and inspect the data store",
        ["src/MediaEngine.Api/DevSupport/MediaOperationDevEndpoints.cs"] = "Development-only actions that age a media operation's lease so the stalled-work paths can be tried",
        ["src/MediaEngine.Api/DevSupport/RealMediaAudit.cs"] = "the real-media audit tool reads the data store of a real-media run",
        ["src/MediaEngine.Api/DevSupport/RealMediaHarness.cs"] = "the real-media run harness reads and resets the data store of a run",
        ["src/MediaEngine.Api/DevSupport/RealMediaRepair.cs"] = "a Development-only repair tool for real-media runs",
    };

    // Files that still hold query text and are waiting to move into read blueprints in the data store module (WP18). The list only gets
    // shorter: a file leaves it when its query text has moved. It is empty now (group 11 moved the last five); the ceiling is 0, so no
    // file can be added again. The value would name the group the file belongs to.
    private static readonly Dictionary<string, string> WaitingToMove = new(StringComparer.Ordinal)
    {
    };

    [Fact]
    public void AShellFileThatHoldsQueryTextMustBeOnTheList()
    {
        var unlisted = FilesHoldingQueryText()
            .Where(file => !DeveloperSupport.ContainsKey(file) && !WaitingToMove.ContainsKey(file))
            .ToList();

        Assert.True(
            unlisted.Count == 0,
            "These Engine shell files hold query text. Put the query in a read blueprint in src/MediaEngine.Storage and call it from the shell; "
            + "do not add a file to the list:" + Environment.NewLine + string.Join(Environment.NewLine, unlisted));
    }

    [Fact]
    public void AListedFileThatNoLongerHoldsQueryTextMustBeTakenOffTheList()
    {
        var holding = FilesHoldingQueryText().ToHashSet(StringComparer.Ordinal);
        var stale = DeveloperSupport.Keys.Concat(WaitingToMove.Keys)
            .Where(file => !holding.Contains(file))
            .OrderBy(file => file, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            stale.Count == 0,
            "These files are on the query text list but no longer hold any. Remove them from the list (it only gets shorter):"
            + Environment.NewLine + string.Join(Environment.NewLine, stale));
    }

    [Fact]
    public void TheListOfFilesWaitingToMoveNeverGrows()
    {
        Assert.True(
            WaitingToMove.Count <= WaitingToMoveCeiling,
            $"{WaitingToMove.Count} files are listed as waiting to move; the ceiling is {WaitingToMoveCeiling}. The list only gets shorter.");
    }

    [Fact]
    public void TheCeilingOnlyGoesDown()
    {
        Assert.True(
            WaitingToMoveCeiling <= CeilingAfterGroup10 && CeilingAfterGroup10 <= CeilingAfterGroup9 && CeilingAfterGroup9 <= CeilingAfterGroup8 && CeilingAfterGroup8 <= CeilingAfterGroup7 && CeilingAfterGroup7 <= CeilingAfterGroup6
                && CeilingAfterGroup6 <= CeilingAfterGroup5
                && CeilingAfterGroup5 <= CeilingAfterGroup4
                && CeilingAfterGroup4 <= CeilingAfterGroup3
                && CeilingAfterGroup3 <= CeilingAfterGroup2 && CeilingAfterGroup2 <= CeilingAfterGroup1,
            $"The ceiling is {WaitingToMoveCeiling}; it was {CeilingAfterGroup1} after group 1, {CeilingAfterGroup2} after group 2, {CeilingAfterGroup3} after group 3 and {CeilingAfterGroup4} after group 4, {CeilingAfterGroup5} after group 5, {CeilingAfterGroup6} after group 6, {CeilingAfterGroup7} after group 7 and {CeilingAfterGroup8} after group 8, {CeilingAfterGroup9} after group 9, {CeilingAfterGroup10} after group 10 and may only be lowered.");
    }

    [Theory]
    [InlineData("var sql = \"SELECT id FROM works\";")]
    [InlineData("var sql = \"UPDATE works\r\n    SET title = @title\";")]
    [InlineData("var sql = \"UPDATE works\n    SET title = @title\";")]
    [InlineData("var sql = \"\"\"\n    DELETE\n    FROM works\n    \"\"\";")]
    [InlineData("var sql = \"INSERT\n INTO works (id) VALUES (1)\";")]
    [InlineData("var sql = \"WITH RECURSIVE tree AS (SELECT 1) SELECT * FROM tree\";")]
    [InlineData("var x = 1; // fine\nvar sql = \"SELECT 1\";")]
    public void TheScanner_FindsQueryText_EvenWhenTheKeywordsSitOnDifferentLines(string source)
    {
        Assert.True(HoldsQueryText(source), source);
    }

    [Theory]
    [InlineData("// SELECT id FROM works\nvar x = 1;")]
    [InlineData("/// <summary>Runs UPDATE works SET title.</summary>\npublic void A() { }")]
    [InlineData("/* DELETE FROM works */ var x = 1;")]
    [InlineData("var url = \"https://example.test/select\"; var update = 1;")]
    [InlineData("var x = \"Select a profile\";")]
    public void TheScanner_IgnoresCommentsAndOrdinaryWords(string source)
    {
        Assert.False(HoldsQueryText(source), source);
    }

    [Fact]
    public void OnlyDeveloperSupportIsAPermanentException()
    {
        var outside = DeveloperSupport.Keys.Where(file => !file.StartsWith("src/MediaEngine.Api/DevSupport/", StringComparison.Ordinal)).ToList();
        Assert.True(outside.Count == 0, "Only files under DevSupport may be permanent exceptions: " + string.Join(", ", outside));
        Assert.All(DeveloperSupport.Values, reason => Assert.False(string.IsNullOrWhiteSpace(reason)));
        Assert.DoesNotContain(WaitingToMove.Keys, file => DeveloperSupport.ContainsKey(file));
    }

    [Fact]
    public void ReadServicesHoldNoQueryText()
    {
        var holding = FilesHoldingQueryText()
            .Where(file => file.StartsWith("src/MediaEngine.Api/Services/ReadServices/", StringComparison.Ordinal)
                || file.StartsWith("src/MediaEngine.Application/ReadServices/", StringComparison.Ordinal))
            .ToList();

        Assert.True(holding.Count == 0, "Read services call read blueprints in src/MediaEngine.Storage:" + Environment.NewLine + string.Join(Environment.NewLine, holding));
    }

    [Fact]
    public void DetailsHoldNoQueryText()
    {
        var holding = FilesHoldingQueryText()
            .Where(file => file.StartsWith("src/MediaEngine.Api/Services/Details/", StringComparison.Ordinal)
                || file.StartsWith("src/MediaEngine.Application/Details/", StringComparison.Ordinal))
            .ToList();

        Assert.True(holding.Count == 0, "Detail pages call read blueprints in src/MediaEngine.Storage:" + Environment.NewLine + string.Join(Environment.NewLine, holding));
    }

    [Fact]
    public void PlaybackHoldsNoQueryText()
    {
        var holding = FilesHoldingQueryText()
            .Where(file => file.StartsWith("src/MediaEngine.Api/Services/Playback/", StringComparison.Ordinal)
                || file.StartsWith("src/MediaEngine.Application/Playback/", StringComparison.Ordinal))
            .ToList();

        Assert.True(holding.Count == 0, "Playback reads call read blueprints in src/MediaEngine.Storage/Playback:" + Environment.NewLine + string.Join(Environment.NewLine, holding));
    }

    [Fact]
    public void ThePlaybackBlueprintsTakeTheCallersConnection_AndNeverOpenOneOfTheirOwn()
    {
        // The Playback folder also holds older repositories that open their own connections, so the blueprints are named.
        string[] blueprints =
        [
            "AudiobookChapterOwnershipReadRepository.cs",
            "PlaybackManifestReadRepository.cs",
            "PlayerPlayableWorkReadRepository.cs",
            "UserPlaybackSettingsStoreRepository.cs",
        ];
        var folder = Path.Combine(FindRepoRoot(), "src", "MediaEngine.Storage", "Playback");

        var opening = blueprints
            .Where(name => File.ReadAllText(Path.Combine(folder, name)) is var text
                && (text.Contains("CreateConnection", StringComparison.Ordinal) || text.Contains(".Open(", StringComparison.Ordinal)))
            .ToList();

        Assert.True(
            opening.Count == 0,
            "A playback blueprint runs on the connection of the request that calls it, so a playback read opens the same number of connections as before the query text moved: "
            + string.Join(", ", opening));
    }

    [Fact]
    public void ViewHoldsNoQueryText()
    {
        var holding = FilesHoldingQueryText()
            .Where(file => file.StartsWith("src/MediaEngine.Api/Services/View/", StringComparison.Ordinal)
                || file.StartsWith("src/MediaEngine.Application/View/", StringComparison.Ordinal))
            .ToList();

        Assert.True(holding.Count == 0, "View services call blueprints in src/MediaEngine.Storage/View:" + Environment.NewLine + string.Join(Environment.NewLine, holding));
    }

    [Fact]
    public void TheViewBlueprintsTakeTheCallersConnection_AndNeverOpenOneOfTheirOwn()
    {
        var folder = Path.Combine(FindRepoRoot(), "src", "MediaEngine.Storage", "View");

        var opening = Directory.EnumerateFiles(folder, "*.cs")
            .Where(path => File.ReadAllText(path) is var text
                && (text.Contains("CreateConnection", StringComparison.Ordinal) || text.Contains(".Open(", StringComparison.Ordinal)))
            .Select(Path.GetFileName)
            .ToList();

        Assert.True(
            opening.Count == 0,
            "A View blueprint runs on the connection (and transaction) of the unit of work that calls it, so a View request opens the same number of connections as before the query text moved: "
            + string.Join(", ", opening));
    }

    [Fact]
    public void SecurityHoldsNoQueryText()
    {
        var holding = FilesHoldingQueryText()
            .Where(file => file.StartsWith("src/MediaEngine.Api/Security/", StringComparison.Ordinal))
            .ToList();

        Assert.True(holding.Count == 0, "Security checks call blueprints in src/MediaEngine.Storage/Security:" + Environment.NewLine + string.Join(Environment.NewLine, holding));
    }

    [Fact]
    public void TheSecurityBlueprintsTakeTheCallersConnection_AndNeverOpenOneOfTheirOwn()
    {
        var folder = Path.Combine(FindRepoRoot(), "src", "MediaEngine.Storage", "Security");

        var opening = Directory.EnumerateFiles(folder, "*.cs")
            .Where(path => File.ReadAllText(path) is var text
                && (text.Contains("CreateConnection", StringComparison.Ordinal) || text.Contains(".Open(", StringComparison.Ordinal)))
            .Select(Path.GetFileName)
            .ToList();

        Assert.True(
            opening.Count == 0,
            "A Security blueprint runs on the connection of the check that calls it, so an access check opens the same number of connections as before the query text moved: "
            + string.Join(", ", opening));
    }

    [Fact]
    public void MatchingHoldsNoQueryText()
    {
        var holding = FilesHoldingQueryText()
            .Where(file => file.StartsWith("src/MediaEngine.Api/Services/Matching/", StringComparison.Ordinal))
            .ToList();

        Assert.True(holding.Count == 0, "Matching reads call blueprints in src/MediaEngine.Storage/Matching:" + Environment.NewLine + string.Join(Environment.NewLine, holding));
    }

    [Fact]
    public void TheMatchingBlueprintsTakeTheCallersConnection_AndNeverOpenOneOfTheirOwn()
    {
        var folder = Path.Combine(FindRepoRoot(), "src", "MediaEngine.Storage", "Matching");

        var opening = Directory.EnumerateFiles(folder, "*.cs")
            .Where(path => File.ReadAllText(path) is var text
                && (text.Contains("CreateConnection", StringComparison.Ordinal) || text.Contains(".Open(", StringComparison.Ordinal)))
            .Select(Path.GetFileName)
            .ToList();

        Assert.True(
            opening.Count == 0,
            "A Matching blueprint runs on the connection of the review that calls it, so a pairing review opens the same number of connections as before the query text moved: "
            + string.Join(", ", opening));
    }

    [Fact]
    public void ReadingHoldsNoQueryText()
    {
        var holding = FilesHoldingQueryText()
            .Where(file => file.StartsWith("src/MediaEngine.Api/Services/Reading/", StringComparison.Ordinal)
                || file.StartsWith("src/MediaEngine.Application/Reading/", StringComparison.Ordinal))
            .ToList();

        Assert.True(holding.Count == 0, "Reading reads call blueprints in src/MediaEngine.Storage/Reading:" + Environment.NewLine + string.Join(Environment.NewLine, holding));
    }

    [Fact]
    public void TheReadingBlueprintsTakeTheCallersConnection_AndNeverOpenOneOfTheirOwn()
    {
        var folder = Path.Combine(FindRepoRoot(), "src", "MediaEngine.Storage", "Reading");

        var opening = Directory.EnumerateFiles(folder, "*.cs")
            .Where(path => File.ReadAllText(path) is var text
                && (text.Contains("CreateConnection", StringComparison.Ordinal) || text.Contains(".Open(", StringComparison.Ordinal)))
            .Select(Path.GetFileName)
            .ToList();

        Assert.True(
            opening.Count == 0,
            "A Reading blueprint runs on the connection of the reader request that calls it, so opening a title or its next issue opens the same number of connections as before the query text moved: "
            + string.Join(", ", opening));
    }

    // Groups 10 and 11 moved the ten loose files from the top of the shell's services folder; each blueprint is filed under the area the
    // spec's homes table gives its file (Artwork, Enrichment, Pipeline, Upkeep), not under a pile of its own.
    private static readonly string[] MovedTopLevelServices =
    [
        "src/MediaEngine.Api/Services/ArtworkAssetService.cs",
        "src/MediaEngine.Application/Artwork/ArtworkWritebackService.cs",
        "src/MediaEngine.Application/Upkeep/AssetExportService.cs",
        "src/MediaEngine.Application/Enrichment/EnrichmentRefreshScheduleService.cs",
        "src/MediaEngine.Application/Pipeline/RejectedFileCleanupService.cs",
        "src/MediaEngine.Application/Upkeep/StorageMaintenanceService.cs",
        "src/MediaEngine.Application/Pipeline/LibraryReconciliationService.cs",
        "src/MediaEngine.Application/Enrichment/MissingUniverseSweepService.cs",
        "src/MediaEngine.Application/Enrichment/MusicAlbumManifestHostedService.cs",
        "src/MediaEngine.Application/Enrichment/MusicBrainzEnrichmentHostedService.cs",
    ];

    [Fact]
    public void TheMovedTopLevelServicesHoldNoQueryText()
    {
        var holding = FilesHoldingQueryText()
            .Where(file => MovedTopLevelServices.Contains(file, StringComparer.Ordinal))
            .ToList();

        Assert.True(
            holding.Count == 0,
            "These reads call blueprints in src/MediaEngine.Storage/Artwork, Enrichment, Pipeline and Upkeep:" + Environment.NewLine + string.Join(Environment.NewLine, holding));
    }

    [Theory]
    [InlineData("Artwork")]
    [InlineData("Enrichment")]
    [InlineData("Pipeline")]
    [InlineData("Upkeep")]
    public void TheServicesBlueprintsTakeTheCallersConnection_AndNeverOpenOneOfTheirOwn(string area)
    {
        var folder = Path.Combine(FindRepoRoot(), "src", "MediaEngine.Storage", area);

        var opening = Directory.EnumerateFiles(folder, "*.cs")
            .Where(path => File.ReadAllText(path) is var text
                && (text.Contains("CreateConnection", StringComparison.Ordinal) || text.Contains(".Open(", StringComparison.Ordinal)))
            .Select(Path.GetFileName)
            .ToList();

        Assert.True(
            opening.Count == 0,
            $"A {area} blueprint runs on the connection of the service that calls it, so each service opens the same number of connections as before the query text moved: "
            + string.Join(", ", opening));
    }

    [Fact]
    public void EditSessionHoldsNoQueryText()
    {
        var holding = FilesHoldingQueryText()
            .Where(file => file.StartsWith("src/MediaEngine.Api/Services/EditSession/", StringComparison.Ordinal))
            .ToList();

        Assert.True(holding.Count == 0, "Editor reads call read blueprints in src/MediaEngine.Storage/EditSession:" + Environment.NewLine + string.Join(Environment.NewLine, holding));
    }

    [Fact]
    public void TheEditSessionBlueprintsTakeTheCallersConnection_AndNeverOpenOneOfTheirOwn()
    {
        var folder = Path.Combine(FindRepoRoot(), "src", "MediaEngine.Storage", "EditSession");
        var files = Directory.GetFiles(folder, "*ReadRepository.cs");
        Assert.NotEmpty(files);

        var opening = files
            .Where(file => File.ReadAllText(file) is var text
                && (text.Contains("CreateConnection", StringComparison.Ordinal) || text.Contains(".Open(", StringComparison.Ordinal)))
            .Select(file => Path.GetFileName(file))
            .ToList();

        Assert.True(
            opening.Count == 0,
            "An editor blueprint runs on the connection of the request that calls it, so an editor read opens the same number of connections as before the query text moved: "
            + string.Join(", ", opening));
    }

    [Fact]
    public void DisplayHoldsNoQueryText()
    {
        var holding = FilesHoldingQueryText()
            .Where(file => file.StartsWith("src/MediaEngine.Api/Services/Display/", StringComparison.Ordinal)
                || file.StartsWith("src/MediaEngine.Application/Display/", StringComparison.Ordinal))
            .ToList();

        Assert.True(holding.Count == 0, "Display reads call read blueprints in src/MediaEngine.Storage/Display:" + Environment.NewLine + string.Join(Environment.NewLine, holding));
    }

    [Fact]
    public void TheDisplayBlueprintsTakeTheCallersConnection_AndNeverOpenOneOfTheirOwn()
    {
        var folder = Path.Combine(FindRepoRoot(), "src", "MediaEngine.Storage", "Display");
        var files = Directory.GetFiles(folder, "*ReadRepository.cs");
        Assert.NotEmpty(files);

        var opening = files
            .Where(file => File.ReadAllText(file) is var text
                && (text.Contains("CreateConnection", StringComparison.Ordinal) || text.Contains(".Open(", StringComparison.Ordinal)))
            .Select(file => Path.GetFileName(file))
            .ToList();

        Assert.True(
            opening.Count == 0,
            "A display blueprint runs on the connection of the request that calls it, so a page opens the same number of connections as before the query text moved: "
            + string.Join(", ", opening));
    }

    [Fact]
    public void TheDetailBlueprintsTakeTheCallersConnection_AndNeverOpenOneOfTheirOwn()
    {
        var folder = Path.Combine(FindRepoRoot(), "src", "MediaEngine.Storage", "Details");
        var files = Directory.GetFiles(folder, "Detail*ReadRepository.cs");
        Assert.NotEmpty(files);

        var opening = files
            .Where(file => File.ReadAllText(file) is var text
                && (text.Contains("CreateConnection", StringComparison.Ordinal) || text.Contains(".Open(", StringComparison.Ordinal)))
            .Select(file => Path.GetFileName(file))
            .ToList();

        Assert.True(
            opening.Count == 0,
            "A detail blueprint runs on the connection of the request that calls it, so a page opens the same number of connections as before the query text moved: "
            + string.Join(", ", opening));
    }

    private static bool HoldsQueryText(string source) =>
        QueryText.IsMatch(Comments.Replace(source.Replace("\r\n", "\n", StringComparison.Ordinal), string.Empty));

    private static IReadOnlyList<string> FilesHoldingQueryText()
    {
        var root = FindRepoRoot();
        var found = new List<string>();

        // The shell and the Application module (where the shell's services are moving): neither holds query text.
        foreach (var path in new[] { "MediaEngine.Api", "MediaEngine.Application" }
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(root, "src", project), "*.cs", SearchOption.AllDirectories)))
        {
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (relative.Contains("/bin/", StringComparison.Ordinal) || relative.Contains("/obj/", StringComparison.Ordinal))
            {
                continue;
            }

            if (HoldsQueryText(File.ReadAllText(path)))
            {
                found.Add(relative);
            }
        }

        found.Sort(StringComparer.Ordinal);
        return found;
    }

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
