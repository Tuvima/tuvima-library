using System.Xml.Linq;

namespace MediaEngine.Api.Tests;

public sealed class ArchitectureBoundaryTests
{
    [Fact]
    public void Domain_DoesNotReferenceInfrastructureOrUiProjects()
    {
        var refs = ProjectReferences("src", "MediaEngine.Domain", "MediaEngine.Domain.csproj");
        Assert.Empty(refs);
    }

    [Fact]
    public void Application_DoesNotReferenceTheShellOrUiProjects()
    {
        // Health pass D14: the Application module now leans on the data store, providers, ingestion, processors, AI and the other
        // inward modules; it still never leans on the shell, the Dashboard or a plugin. ApplicationBoundaryGuardrailTests (in the
        // Application tests) holds the full allowed list.
        var refs = ProjectReferences("src", "MediaEngine.Application", "MediaEngine.Application.csproj");
        var forbidden = refs
            .Where(reference => ForbiddenApplicationReferences.Any(forbidden =>
                reference.Contains(forbidden, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        Assert.Empty(forbidden);
    }

    [Fact]
    public void Web_DoesNotReferenceStorage()
    {
        var refs = ProjectReferences("src", "MediaEngine.Web", "MediaEngine.Web.csproj");
        Assert.DoesNotContain(refs, reference =>
            reference.Contains("MediaEngine.Storage", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ProviderFacingLibraries_DoNotReferenceStorage()
    {
        string[] projects =
        [
            "MediaEngine.Providers",
            "MediaEngine.Intelligence",
            "MediaEngine.Processors",
            "MediaEngine.AI",
        ];

        var offenders = projects
            .SelectMany(project => ProjectReferences("src", project, $"{project}.csproj")
                .Where(reference => reference.Contains(
                    "MediaEngine.Storage",
                    StringComparison.OrdinalIgnoreCase))
                .Select(reference => $"{project}: {reference}"))
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void ConcreteRepositories_LiveInStorage()
    {
        var repoRoot = FindRepoRoot();
        var sourceRoot = Path.Combine(repoRoot, "src");
        var storageRoot = Path.Combine(sourceRoot, "MediaEngine.Storage");
        var repositoryDeclaration = new System.Text.RegularExpressions.Regex(
            @"\b(?:class|record(?:\s+class)?)\s+\w*Repository\b",
            System.Text.RegularExpressions.RegexOptions.Compiled);

        var offenders = Directory.EnumerateFiles(sourceRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.StartsWith(storageRoot, StringComparison.OrdinalIgnoreCase))
            .Where(path => repositoryDeclaration.IsMatch(File.ReadAllText(path)))
            .Select(path => Path.GetRelativePath(repoRoot, path))
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void ApiServiceImplementationFiles_DoNotDeclareInterfaces()
    {
        var repoRoot = FindRepoRoot();
        var serviceImplementation = new System.Text.RegularExpressions.Regex(
            @"\bclass\s+\w+(?:Service|Repository|Store|DataService|Cache)\b",
            System.Text.RegularExpressions.RegexOptions.Compiled);
        var interfaceDeclaration = new System.Text.RegularExpressions.Regex(
            @"\binterface\s+I\w+",
            System.Text.RegularExpressions.RegexOptions.Compiled);

        var offenders = ServiceSourceFiles(repoRoot)
            .Select(path => new { Path = path, Text = File.ReadAllText(path) })
            .Where(file =>
                serviceImplementation.IsMatch(file.Text)
                && interfaceDeclaration.IsMatch(file.Text))
            .Select(file => Path.GetRelativePath(repoRoot, file.Path))
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void ApiPersistenceTypes_UseRepositoryOrServiceTaxonomy()
    {
        var repoRoot = FindRepoRoot();
        var legacyTypeName = new System.Text.RegularExpressions.Regex(
            @"\bclass\s+(?<name>\w+(?:Store|DataService))\b",
            System.Text.RegularExpressions.RegexOptions.Compiled);

        var offenders = ServiceSourceFiles(repoRoot)
            .SelectMany(path => legacyTypeName.Matches(File.ReadAllText(path))
                .Select(match => new
                {
                    Path = Path.GetRelativePath(repoRoot, path),
                    Name = match.Groups["name"].Value,
                }))
            .Where(type => !string.Equals(
                type.Name,
                "DataProtectionSecretStore",
                StringComparison.Ordinal))
            .Select(type => $"{type.Path}: {type.Name}")
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void ApiBatchReadMigrations_DoNotRegressToPerItemRepositoryCalls()
    {
        var repoRoot = FindRepoRoot();
        var forbiddenSnippets = new Dictionary<string, string[]>
        {
            ["src/MediaEngine.Api/Endpoints/UniverseGraphEndpoints.cs"] =
            [
                "entityRepo.FindByQidAsync(neighborQid",
            ],
            ["src/MediaEngine.Api/Services/ReadServices/PersonCreditReadService.cs"] =
            [
                "personRepo.FindByQidAsync(entry.Qid",
                "personRepo.FindByNameAsync(entry.Name",
            ],
            ["src/MediaEngine.Api/Services/ReadServices/CollectionCatalogReadService.cs"] =
            [
                "personRepo.FindByQidAsync(reference.LookupValue",
                "personRepo.FindByNameAsync(reference.LookupValue",
            ],
            ["src/MediaEngine.Api/Endpoints/MetadataEndpoints.cs"] =
            [
                "entityAssetRepo.GetByEntityAsync(artworkEntityId",
                "canonicalRepo.GetByEntityAsync(sourceId",
            ],
            ["src/MediaEngine.Api/Endpoints/CollectionEndpoints.cs"] =
            [
                "collectionRepo.GetByIdAsync(p.CollectionId",
            ],
        };

        var offenders = forbiddenSnippets
            .SelectMany(entry =>
            {
                var path = Path.Combine(repoRoot, entry.Key.Replace('/', Path.DirectorySeparatorChar));
                var text = File.ReadAllText(path);
                return entry.Value
                    .Where(snippet => text.Contains(snippet, StringComparison.Ordinal))
                    .Select(snippet => $"{entry.Key}: {snippet}");
            })
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void ActiveRazorComponents_DoNotImportStorageImplementationModelsOrSql()
    {
        var repoRoot = FindRepoRoot();
        var componentRoot = Path.Combine(repoRoot, "src", "MediaEngine.Web", "Components");
        // A component's code may sit beside it in Name.razor.cs and Name.*.cs files; the rule covers those too.
        var razorFiles = Directory.EnumerateFiles(componentRoot, "*.razor", SearchOption.AllDirectories).ToList();
        var codeFiles = razorFiles.SelectMany(path => Directory.EnumerateFiles(
            Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + ".*.cs"));
        var offenders = razorFiles.Concat(codeFiles)
            .Distinct(StringComparer.Ordinal)
            .Select(path => new { Path = path, Text = File.ReadAllText(path) })
            .Where(file =>
                file.Text.Contains("using MediaEngine.Domain.Configuration", StringComparison.Ordinal)
                || file.Text.Contains("CreateCommand(", StringComparison.Ordinal)
                || file.Text.Contains("CommandText", StringComparison.Ordinal))
            .Select(file => Path.GetRelativePath(repoRoot, file.Path))
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void ApiEndpointFiles_WithDirectDatabaseAccess_AreExplicitlyTracked()
    {
        var repoRoot = FindRepoRoot();
        var endpointRoot = Path.Combine(repoRoot, "src", "MediaEngine.Api", "Endpoints");
        var offenders = Directory.EnumerateFiles(endpointRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => File.ReadAllText(path).Contains("IDatabaseConnection", StringComparison.Ordinal))
            .Select(path => Path.GetRelativePath(repoRoot, path).Replace('\\', '/'))
            .Except(EndpointDatabaseAccessAllowlist, StringComparer.OrdinalIgnoreCase)
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void ApiEndpointFiles_OutsideLegacyAllowlist_DoNotContainDirectSql()
    {
        var repoRoot = FindRepoRoot();
        var endpointRoot = Path.Combine(repoRoot, "src", "MediaEngine.Api", "Endpoints");
        var offenders = Directory.EnumerateFiles(endpointRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => !EndpointDatabaseAccessAllowlist.Contains(
                Path.GetRelativePath(repoRoot, path).Replace('\\', '/'),
                StringComparer.OrdinalIgnoreCase))
            .Select(path => new { Path = path, Text = File.ReadAllText(path) })
            .Where(file => ContainsDirectSql(file.Text))
            .Select(file => Path.GetRelativePath(repoRoot, file.Path))
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void LegacyEndpointDatabaseAllowlist_DoesNotIncludeMigratedFiles()
    {
        Assert.DoesNotContain(
            "src/MediaEngine.Api/Endpoints/SystemEndpoints.cs",
            EndpointDatabaseAccessAllowlist,
            StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void PhaseOneEndpointFiles_DoNotContainDirectSql()
    {
        var repoRoot = FindRepoRoot();
        string[] endpointFiles =
        [
            Path.Combine(repoRoot, "src", "MediaEngine.Api", "Endpoints", "ProgressEndpoints.cs"),
            Path.Combine(repoRoot, "src", "MediaEngine.Api", "Endpoints", "PersonEndpoints.cs"),
            Path.Combine(repoRoot, "src", "MediaEngine.Api", "Endpoints", "IngestionEndpoints.cs"),
        ];

        var offenders = endpointFiles
            .Select(path => new { Path = path, Text = File.ReadAllText(path) })
            .Where(file => ContainsDirectSql(file.Text))
            .Select(file => Path.GetRelativePath(repoRoot, file.Path))
            .ToList();

        Assert.Empty(offenders);
    }

    private static IReadOnlyList<string> ProjectReferences(params string[] projectPathParts)
    {
        var repoRoot = FindRepoRoot();
        var projectPath = Path.Combine([repoRoot, .. projectPathParts]);
        var document = XDocument.Load(projectPath);
        return document
            .Descendants("ProjectReference")
            .Select(element => element.Attribute("Include")?.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .ToList();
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

    private static readonly string[] ForbiddenApplicationReferences =
    [
        "MediaEngine.Api",
        "MediaEngine.Web",
        "MediaEngine.Plugin.",
    ];

    // The shell's services folder and the Application module hold the Engine's services; a rule about services covers both.
    private static IEnumerable<string> ServiceSourceFiles(string repoRoot) =>
        new[]
        {
            Path.Combine(repoRoot, "src", "MediaEngine.Api", "Services"),
            Path.Combine(repoRoot, "src", "MediaEngine.Application"),
        }
        .SelectMany(root => Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
            && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    private static bool ContainsDirectSql(string text)
    {
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.TrimStart();
            if (line.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }

            if (line.Contains(".WithSummary(", StringComparison.Ordinal)
                || line.Contains(".WithDescription(", StringComparison.Ordinal))
            {
                continue;
            }

            if (line.Contains("CreateCommand(", StringComparison.Ordinal)
                || line.Contains("CommandText", StringComparison.Ordinal)
                || DirectSqlStatementRegex.IsMatch(line))
            {
                return true;
            }
        }

        return false;
    }

    private static readonly System.Text.RegularExpressions.Regex DirectSqlStatementRegex =
        new(@"^\s*(SELECT|INSERT|UPDATE|DELETE)\s+", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly string[] EndpointDatabaseAccessAllowlist =
    [
        // Endpoint handlers are route-only; database access belongs to typed services and repositories.
    ];
}
