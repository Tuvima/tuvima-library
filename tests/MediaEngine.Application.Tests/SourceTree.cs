using System.Text.RegularExpressions;

namespace MediaEngine.Application.Tests;

/// <summary>
/// Reads the repository's source files for the guardrails in this project. A guardrail looks at what the code says, so
/// comments (and, where asked, text in quotes) are stripped first and a mention in prose never counts.
/// </summary>
internal static class SourceTree
{
    private static readonly Regex Comments = new(
        @"//[^\n]*|/\*.*?\*/",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    private static readonly Regex QuotedText = new(
        "\"\"\".*?\"\"\"|@\"(?:[^\"]|\"\")*\"|\"(?:[^\"\\\\\\n]|\\\\.)*\"",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    public static string Root { get; } = FindRoot();

    public static string Src(params string[] parts) => Path.Combine([Root, "src", .. parts]);

    public static string ApplicationProject { get; } = Src("MediaEngine.Application");

    public static string ShellServices { get; } = Src("MediaEngine.Api", "Services");

    /// <summary>Every .cs file under the folder, build output excluded, with paths relative to it using forward slashes.</summary>
    public static IReadOnlyList<(string Relative, string FullPath)> CsFiles(string folder) =>
        Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)
                .Select(path => (Relative: Path.GetRelativePath(folder, path).Replace('\\', '/'), FullPath: path))
                .Where(file => !file.Relative.StartsWith("bin/", StringComparison.Ordinal)
                    && !file.Relative.StartsWith("obj/", StringComparison.Ordinal))
                .OrderBy(file => file.Relative, StringComparer.Ordinal)
                .ToList()
            : [];

    public static string WithoutComments(string text) => Comments.Replace(text, string.Empty);

    public static string WithoutCommentsAndQuotedText(string text) =>
        QuotedText.Replace(Comments.Replace(text, string.Empty), "\"\"");

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MediaEngine.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Could not locate repository root.");
    }
}
