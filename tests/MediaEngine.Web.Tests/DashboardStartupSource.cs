namespace MediaEngine.Web.Tests;

/// <summary>
/// The Dashboard's start-up code is <c>Program.cs</c> plus the focused modules in <c>Startup/</c> and the Engine proxy routes in
/// <c>Endpoints/EngineProxyEndpoints.cs</c> (health pass WP29). Guardrails that used to read the one file read all of it through
/// this helper, so a guard follows the code when it moves between them.
/// </summary>
internal static class DashboardStartupSource
{
    /// <summary>Just <c>Program.cs</c>: the order of the start-up calls.</summary>
    public static string Program => Read("src/MediaEngine.Web/Program.cs");

    /// <summary><c>Program.cs</c> first, then every file under <c>Startup/</c> (by name) and the Engine proxy routes.</summary>
    public static string All
    {
        get
        {
            var root = FindRepoRoot();
            var files = Directory.EnumerateFiles(Path.Combine(root, "src", "MediaEngine.Web", "Startup"), "*.cs")
                .OrderBy(path => path, StringComparer.Ordinal)
                .Append(Path.Combine(root, "src", "MediaEngine.Web", "Endpoints", "EngineProxyEndpoints.cs"));
            return string.Join('\n', files.Select(File.ReadAllText).Prepend(Program));
        }
    }

    /// <summary>The text with line endings as "\n" and no indentation, so a check on how calls are chained does not depend on how deep the code sits.</summary>
    public static string WithoutIndentation(string source) =>
        System.Text.RegularExpressions.Regex.Replace(source.ReplaceLineEndings("\n"), @"\n[ \t]+", "\n");

    public static string Read(string relativePath) =>
        File.ReadAllText(Path.Combine(FindRepoRoot(), relativePath));

    public static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MediaEngine.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }
}
