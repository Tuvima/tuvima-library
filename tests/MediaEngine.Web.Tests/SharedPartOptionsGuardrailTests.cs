using System.Text.RegularExpressions;

namespace MediaEngine.Web.Tests;

/// <summary>
/// A shared part in <c>Components/Shared</c> (and its Providers, Shell and Tools folders, plus the five parts moved beside their one screen) declares only options it reads.
/// Health pass spec WP13: the old component library's options (variant, margin, dense, elevation, rounded, color and
/// similar) were kept on the first-party parts, accepted and ignored, and were still set at over a hundred places. An option
/// counts as read when the part's own markup or code uses it, or passes it on to another shared part that reads it; passing
/// it on to a part that ignores it is not a read, so a chain of ignored options is found in one run. There is no allowlist.
/// </summary>
public sealed partial class SharedPartOptionsGuardrailTests
{
    [Fact]
    public void SharedPart_DoesNotDeclareAnOptionItNeverReads()
    {
        var offenders = FindUnreadOptions()
            .Select(option => $"{option.Part}.{option.Name}")
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.True(
            offenders.Count == 0,
            "Shared parts declaring an option they never read (remove the option and every place that sets it): " + string.Join(", ", offenders));
    }

    private sealed record Declaration(string Part, string Name);

    private static IReadOnlyList<Declaration> FindUnreadOptions()
    {
        var sources = new Dictionary<string, string>(StringComparer.Ordinal);
        var declared = new Dictionary<string, List<(string Name, string Body)>>(StringComparer.Ordinal);

        foreach (var path in SharedSourceFiles())
        {
            var text = File.ReadAllText(path);
            var parameters = new List<(string Name, string Body)>();
            var body = text;

            foreach (Match match in ParameterRegex().Matches(text))
            {
                // Cascading values come from an ancestor and are not options a caller sets.
                if (match.Value.StartsWith("[CascadingParameter", StringComparison.Ordinal))
                {
                    continue;
                }

                parameters.Add((match.Groups["name"].Value, match.Value));
            }

            if (parameters.Count == 0)
            {
                continue;
            }

            foreach (var (_, declaration) in parameters)
            {
                body = body.Replace(declaration, " ", StringComparison.Ordinal);
            }

            var part = Path.GetFileNameWithoutExtension(path);
            sources[part] = body;
            declared[part] = parameters;
        }

        var unread = new HashSet<(string Part, string Name)>();
        bool changed;
        do
        {
            changed = false;
            foreach (var (part, parameters) in declared)
            {
                foreach (var (name, _) in parameters)
                {
                    if (unread.Contains((part, name)))
                    {
                        continue;
                    }

                    if (!IsRead(sources[part], name, unread) && !IsReadThroughAReference(part, name, sources))
                    {
                        unread.Add((part, name));
                        changed = true;
                    }
                }
            }
        }
        while (changed);

        return unread.Select(item => new Declaration(item.Part, item.Name)).ToList();
    }

    private static bool IsRead(
        string source,
        string name,
        HashSet<(string Part, string Name)> unread)
    {
        var forwards = ForwardRegex().Matches(source).ToList();
        foreach (Match use in Regex.Matches(source, $@"(?<![A-Za-z0-9_])(?<!\.){Regex.Escape(name)}(?![A-Za-z0-9_])"))
        {
            var after = source.AsSpan(use.Index + use.Length);

            // The option's name used as an attribute on a tag (Name="...") sets another part's option; it is not a read.
            if (AttributeNameRegex().IsMatch(after.Length > 4 ? after[..4].ToString() : after.ToString()))
            {
                continue;
            }

            // "this.Name" is a read; any other member access ("option.Name") is a different member.
            // A value passed on whole to another shared part (Other="@Name") only counts when that part reads it.
            var forward = forwards.FirstOrDefault(candidate => candidate.Groups["name"].Index == use.Index);
            if (forward is not null && IsForwardedToIgnoringPart(source, forward, unread))
            {
                continue;
            }

            return true;
        }

        // Reads through "this.Name" (preceded by a dot, so skipped above).
        return Regex.IsMatch(source, $@"\bthis\.{Regex.Escape(name)}(?![A-Za-z0-9_])");
    }

    /// <summary>
    /// Another shared part holds this part as a typed value (a list of tab panels, an @ref field) and reads the option
    /// through it, as the tab strip reads each panel's text and icon.
    /// </summary>
    private static bool IsReadThroughAReference(string part, string name, Dictionary<string, string> sources)
    {
        var typeReference = new Regex($@"(?<!(?:^|[^A-Za-z0-9_])<)(?<!</){Regex.Escape(part)}(?![A-Za-z0-9_])", RegexOptions.Multiline);
        var memberRead = new Regex($@"(?<holder>[A-Za-z_][A-Za-z0-9_]*)\.{Regex.Escape(name)}(?![A-Za-z0-9_])");

        // "AppSeverity.Warning" names an enum member of a shared type, not an option read through a part.
        return sources.Any(other => other.Key != part
            && typeReference.IsMatch(other.Value)
            && memberRead.Matches(other.Value).Any(match => !AppTypeNameRegex().IsMatch(match.Groups["holder"].Value)));
    }

    private static bool IsForwardedToIgnoringPart(
        string source,
        Match forward,
        HashSet<(string Part, string Name)> unread)
    {
        var tagStart = source.LastIndexOf('<', forward.Index);
        if (tagStart < 0)
        {
            return false;
        }

        var tag = TagNameRegex().Match(source, tagStart);
        if (!tag.Success)
        {
            return false;
        }

        var target = tag.Groups["tag"].Value;
        var attribute = forward.Groups["attr"].Value;

        // A target that is not a shared part with that option cannot be judged, so the pass-on counts as a read.
        return unread.Contains((target, attribute));
    }

    private static IEnumerable<string> SharedSourceFiles()
    {
        var components = Path.Combine(FindRepoRoot(), "src", "MediaEngine.Web", "Components");
        var shared = Path.Combine(components, "Shared");

        // Five parts that were shared and now sit beside the one screen that uses them (spec WP15) keep the same rule.
        var movedParts = new[] { "Details/AppChart.razor", "Listen/AppLetterStrip.razor", "Settings/AppStateCard.razor", "Settings/AppMetricCard.razor", "Settings/AppTickMenu.razor" }
            .Select(relative => Path.Combine(components, relative));

        return Directory.EnumerateFiles(shared, "*.razor", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(shared, "*.cs", SearchOption.AllDirectories))
            .Concat(movedParts);
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MediaEngine.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }

    [GeneratedRegex(@"\[(?:Cascading)?Parameter[^\]]*\]\s*(?:\[[^\]]*\]\s*)*public\s+(?:virtual\s+|override\s+|required\s+)*[^;{=]+?\s(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*\{\s*get\s*;\s*(?:set|init)\s*;\s*\}")]
    private static partial Regex ParameterRegex();

    [GeneratedRegex(@"^App[A-Z]")]
    private static partial Regex AppTypeNameRegex();

    [GeneratedRegex(@"^\s*=\s*""")]
    private static partial Regex AttributeNameRegex();

    [GeneratedRegex(@"(?<attr>[A-Za-z][A-Za-z0-9_:-]*)=""@?\(?(?<name>[A-Za-z_][A-Za-z0-9_]*)\)?""")]
    private static partial Regex ForwardRegex();

    [GeneratedRegex(@"<(?<tag>[A-Za-z][A-Za-z0-9_.]*)")]
    private static partial Regex TagNameRegex();
}
