using System.Text.RegularExpressions;

namespace MediaEngine.Web.Tests;

/// <summary>
/// Every part in <c>Components/Shared</c> (and its Providers, Shell and Tools folders) has one line in the design system's
/// "Catalog of shared parts", in the form "- `PartName` - what it is for and when to pick it over its neighbors", and is
/// drawn, or named, on the design proof page. Health pass spec WP11: a part added without a line, or a line whose part is
/// gone, fails here, so the catalog cannot drift from the code.
/// </summary>
public sealed partial class SharedPartsCatalogGuardrailTests
{
    private const string CatalogHeading = "## Catalog of shared parts";

    [Fact]
    public void EverySharedPart_HasACatalogLine()
    {
        var cataloged = CatalogLines().Select(line => line.Part).ToHashSet(StringComparer.Ordinal);

        var missing = SharedParts().Where(part => !cataloged.Contains(part)).Order(StringComparer.Ordinal).ToList();

        Assert.True(
            missing.Count == 0,
            "Shared parts with no line in the catalog of shared parts (engineering/design/design-system.md): " + string.Join(", ", missing));
    }

    [Fact]
    public void EveryCatalogLine_NamesAPartThatStillExists()
    {
        var parts = SharedParts().ToHashSet(StringComparer.Ordinal);

        var gone = CatalogLines().Select(line => line.Part).Where(part => !parts.Contains(part)).Order(StringComparer.Ordinal).ToList();

        Assert.True(
            gone.Count == 0,
            "Catalog lines naming a part that is not in Components/Shared any more: " + string.Join(", ", gone));
    }

    [Fact]
    public void EverySharedPart_HasExactlyOneCatalogLineThatSaysWhatItIsFor()
    {
        var lines = CatalogLines();

        var repeated = lines.GroupBy(line => line.Part, StringComparer.Ordinal).Where(group => group.Count() > 1).Select(group => group.Key).ToList();
        var thin = lines.Where(line => line.Description.Length < 20).Select(line => line.Part).ToList();

        Assert.True(repeated.Count == 0, "Parts with more than one catalog line: " + string.Join(", ", repeated));
        Assert.True(thin.Count == 0, "Catalog lines too short to say what the part is for: " + string.Join(", ", thin));
    }

    [Fact]
    public void EveryCatalogedPart_IsDrawnOrNamedOnTheProofPage()
    {
        var page = File.ReadAllText(Path.Combine(WebRoot(), "Components", "Pages", "DesignSystemPreview.razor"));

        var absent = SharedParts()
            .Where(part => !Regex.IsMatch(page, $@"<{part}(?![A-Za-z0-9])") && !page.Contains($"<code>{part}</code>", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.True(
            absent.Count == 0,
            "Shared parts the proof page (DesignSystemPreview) neither draws nor names in its shell-and-service card: " + string.Join(", ", absent));
    }

    private static IReadOnlyList<(string Part, string Description)> CatalogLines()
    {
        var doc = File.ReadAllText(Path.Combine(FindRepoRoot(), "engineering", "design", "design-system.md")).Replace("\r\n", "\n");
        var start = doc.IndexOf(CatalogHeading, StringComparison.Ordinal);
        Assert.True(start >= 0, $"design-system.md has no '{CatalogHeading}' section.");

        var bodyStart = start + CatalogHeading.Length;
        var next = doc.IndexOf("\n## ", bodyStart, StringComparison.Ordinal);
        var body = next < 0 ? doc[bodyStart..] : doc[bodyStart..next];

        return CatalogLineRegex().Matches(body).Select(match => (match.Groups["part"].Value, match.Groups["text"].Value.Trim())).ToList();
    }

    private static IEnumerable<string> SharedParts() =>
        Directory.EnumerateFiles(Path.Combine(WebRoot(), "Components", "Shared"), "*.razor", SearchOption.AllDirectories)
            .Select(path => Path.GetFileNameWithoutExtension(path))
            .Distinct(StringComparer.Ordinal);

    private static string WebRoot() => Path.Combine(FindRepoRoot(), "src", "MediaEngine.Web");

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MediaEngine.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }

    [GeneratedRegex(@"^- `(?<part>[A-Za-z][A-Za-z0-9]*)` - (?<text>.+)$", RegexOptions.Multiline)]
    private static partial Regex CatalogLineRegex();
}
