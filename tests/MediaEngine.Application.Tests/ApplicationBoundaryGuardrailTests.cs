using System.Text.RegularExpressions;

namespace MediaEngine.Application.Tests;

/// <summary>
/// The Application module holds the Engine's logic and may lean on the data store, providers, ingestion, intelligence,
/// processors, AI, identity and plugin modules (health pass D14). It never leans on web hosting, and it never names the
/// shell (Api) or the Dashboard: when a service needs something only the shell can supply (who is asking, the request
/// in flight, a live connection), the Application module owns an interface for it and the shell implements it.
/// </summary>
public sealed class ApplicationBoundaryGuardrailTests
{
    // Web hosting: the ASP.NET namespaces and the request-bound types a service must never hold.
    private static readonly Regex WebHostingTypes = new(
        @"\bMicrosoft\.AspNetCore\b|\bHttpContext\b|\bIHttpContextAccessor\b|\bIWebHostEnvironment\b|\bIFormFile\b|\bHubCallerContext\b|\bIHubContext\b|\bIResult\b|\bWebApplication\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // The shell and the Dashboard: no mention of their module names at all.
    private static readonly Regex ShellOrDashboardNames = new(
        @"\bMediaEngine\.(Api|Web)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly string[] AllowedProjectReferences =
    [
        "MediaEngine.AI", "MediaEngine.Contracts", "MediaEngine.Domain", "MediaEngine.Identity", "MediaEngine.Ingestion",
        "MediaEngine.Intelligence", "MediaEngine.Plugins", "MediaEngine.Processors", "MediaEngine.Providers", "MediaEngine.Storage",
    ];

    [Fact]
    public void TheApplicationProject_IsAPlainLibraryWithNoFrameworkOrWebReferences()
    {
        var project = ProjectFile();

        Assert.DoesNotContain("Microsoft.NET.Sdk.Web", project, StringComparison.Ordinal);
        Assert.DoesNotContain("FrameworkReference", project, StringComparison.Ordinal);
        Assert.DoesNotContain("Microsoft.AspNetCore", project, StringComparison.Ordinal);
    }

    [Fact]
    public void TheApplicationProject_ReferencesOnlyTheModulesDecisionD14Allows()
    {
        var project = ProjectFile();
        var referenced = Regex.Matches(project, @"<ProjectReference\s+Include=""[^""]*[\\/](?<name>[^\\/""]+)\.csproj""")
            .Select(match => match.Groups["name"].Value)
            .ToList();

        var notAllowed = referenced.Except(AllowedProjectReferences, StringComparer.Ordinal).ToList();

        Assert.True(
            notAllowed.Count == 0,
            "The Application project may not reference: " + string.Join(", ", notAllowed)
            + ". It never leans on the shell (MediaEngine.Api), the Dashboard (MediaEngine.Web) or a plugin, and a new module needs a decision first.");
        Assert.Contains("MediaEngine.Storage", referenced);
    }

    [Fact]
    public void NoApplicationSourceFile_UsesWebHostingTypes()
    {
        var offenders = Scan(WebHostingTypes);

        Assert.True(
            offenders.Count == 0,
            "These Application files use web hosting types; keep them in the shell, or have the Application module own an interface the shell implements: "
            + string.Join("; ", offenders));
    }

    [Fact]
    public void NoApplicationSourceFile_NamesTheShellOrTheDashboard()
    {
        var offenders = Scan(ShellOrDashboardNames);

        Assert.True(
            offenders.Count == 0,
            "These Application files name the shell (MediaEngine.Api) or the Dashboard (MediaEngine.Web); reach them through an interface the Application module owns: "
            + string.Join("; ", offenders));
    }

    [Fact]
    public void TheBuiltApplicationAssembly_ReferencesNoAspNetCoreAssembly()
    {
        // The Identity project brings the ASP.NET shared framework into the build, so the project file alone cannot prove it; the compiler
        // writes a reference to an assembly only when the code uses one of its types, so the references of the built assembly can.
        var referenced = typeof(MediaEngine.Application.Activity.PersonalActivityRecorder).Assembly.GetReferencedAssemblies()
            .Select(name => name.Name ?? string.Empty)
            .ToList();

        Assert.Contains("MediaEngine.Domain", referenced);
        var web = referenced
            .Where(name => name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) || name == "Microsoft.Net.Http.Headers")
            .ToList();
        Assert.True(web.Count == 0, "The Application assembly uses web hosting assemblies: " + string.Join(", ", web));
    }

    [Theory]
    [InlineData("using Microsoft.AspNetCore.Http;")]
    [InlineData("public Task Run(HttpContext context) => Task.CompletedTask;")]
    [InlineData("private readonly IHttpContextAccessor _accessor;")]
    [InlineData("public Task<IResult> Handle() => throw new NotSupportedException();")]
    public void TheWebHostingCheck_CatchesTheTypesItIsMeantToCatch(string line)
    {
        Assert.Matches(WebHostingTypes, SourceTree.WithoutCommentsAndQuotedText(line));
    }

    [Theory]
    [InlineData("using MediaEngine.Api.Security;")]
    [InlineData("var x = MediaEngine.Web.Services.Thing.Value;")]
    public void TheShellNameCheck_CatchesTheNamesItIsMeantToCatch(string line)
    {
        Assert.Matches(ShellOrDashboardNames, SourceTree.WithoutCommentsAndQuotedText(line));
    }

    [Fact]
    public void TheCheckSeesTheApplicationFiles_SoItCannotPassByScanningNothing()
    {
        Assert.NotEmpty(SourceTree.CsFiles(SourceTree.ApplicationProject));
    }

    // The project file without its comments, so the note that explains the rule does not trip it.
    private static string ProjectFile() => Regex.Replace(
        File.ReadAllText(Path.Combine(SourceTree.ApplicationProject, "MediaEngine.Application.csproj")),
        "<!--.*?-->",
        string.Empty,
        RegexOptions.Singleline);

    private static List<string> Scan(Regex pattern) => SourceTree.CsFiles(SourceTree.ApplicationProject)
        .Where(file => pattern.IsMatch(SourceTree.WithoutCommentsAndQuotedText(File.ReadAllText(file.FullPath))))
        .Select(file => file.Relative)
        .ToList();
}
