using System.Text.RegularExpressions;

namespace MediaEngine.Application.Tests;

/// <summary>
/// Counts, for every ordered pair of areas in the Application module, how many files of one area import the other. An area is
/// a top-level folder of the project (<c>Activity</c>, <c>Display</c> and so on) whose namespace is
/// <c>MediaEngine.Application.&lt;Area&gt;</c>; the contract folders (<c>ReadModels</c>, <c>Services</c>) and the registration
/// modules (<c>DependencyInjection</c>) are not areas.
/// </summary>
internal static class AreaLinks
{
    private static readonly HashSet<string> NotAreas = new(StringComparer.Ordinal)
    {
        "bin", "obj", "Properties", "ReadModels", "Services", "DependencyInjection",
    };

    public static IReadOnlyList<string> AreasIn(string applicationProject) =>
        Directory.Exists(applicationProject)
            ? Directory.EnumerateDirectories(applicationProject)
                .Select(path => Path.GetFileName(path)!)
                .Where(name => !NotAreas.Contains(name))
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList()
            : [];

    /// <summary>The number of files per "From->To" pair; a pair with no link is not listed.</summary>
    public static IReadOnlyDictionary<string, int> Count(string applicationProject)
    {
        var areas = AreasIn(applicationProject);
        var links = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var from in areas)
        {
            var imports = areas.Where(to => to != from)
                .Select(to => (To: to, Pattern: new Regex(@"\bMediaEngine\.Application\." + Regex.Escape(to) + @"\b", RegexOptions.CultureInvariant)))
                .ToList();
            foreach (var file in SourceTree.CsFiles(Path.Combine(applicationProject, from)))
            {
                var text = SourceTree.WithoutComments(File.ReadAllText(file.FullPath));
                foreach (var (to, pattern) in imports.Where(import => import.Pattern.IsMatch(text)))
                {
                    var key = from + "->" + to;
                    links[key] = links.GetValueOrDefault(key) + 1;
                }
            }
        }

        return links;
    }
}
