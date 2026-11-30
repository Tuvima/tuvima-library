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

    [Fact]
    public void AnOptionOnlyNamedInACommentOrAStringIsStillUnread()
    {
        var probe = new (string Part, string Text)[]
        {
            ("AppProbe", """
                <span class="@Used">@($"{Interpolated}")</span>
                @* Dense is mentioned in a Razor comment *@
                <!-- Dense is mentioned in an HTML comment -->
                @code {
                    /// <summary>Sets Dense, which nothing reads.</summary>
                    [Parameter] public bool Dense { get; set; }
                    [Parameter] public string? Used { get; set; }
                    [Parameter] public string? Interpolated { get; set; }
                    /// <summary>Margin is also only talked about.</summary>
                    [Parameter] public int Margin { get; set; }
                    // Margin again, in a line comment.
                    private const string Note = "Dense and Margin in a string, see https://example.test/Dense";
                    /* Margin in a block comment */
                }
                """),
        };

        var offenders = FindUnreadOptions(probe).Select(option => $"{option.Part}.{option.Name}").Order(StringComparer.Ordinal).ToList();

        Assert.Equal(["AppProbe.Dense", "AppProbe.Margin"], offenders);
    }

    private static IReadOnlyList<Declaration> FindUnreadOptions() =>
        FindUnreadOptions(SharedSourceFiles().Select(path => (Path.GetFileNameWithoutExtension(path), File.ReadAllText(path))));

    private static IReadOnlyList<Declaration> FindUnreadOptions(IEnumerable<(string Part, string Text)> files)
    {
        var sources = new Dictionary<string, string>(StringComparer.Ordinal);
        var declared = new Dictionary<string, List<(string Name, string Body)>>(StringComparer.Ordinal);

        foreach (var (part, text) in files)
        {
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

            sources[part] = WithoutCommentsAndPlainStrings(body);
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

    /// <summary>
    /// Blanks comments (Razor, HTML, line, block, doc) and plain string text so a comment or a message that merely names an
    /// option cannot count as a read. Interpolated strings and attribute values holding an expression (<c>@Name</c>,
    /// <c>@(...)</c>) stay, because they do read.
    /// </summary>
    private static string WithoutCommentsAndPlainStrings(string text)
    {
        var result = new System.Text.StringBuilder(text.Length);
        var i = 0;
        var inComponentTag = false;

        while (i < text.Length)
        {
            if (Starts(text, i, "@*") && text.IndexOf("*@", i + 2, StringComparison.Ordinal) is var razorEnd and >= 0)
            {
                i = razorEnd + 2;
            }
            else if (Starts(text, i, "<!--") && text.IndexOf("-->", i + 4, StringComparison.Ordinal) is var htmlEnd and >= 0)
            {
                i = htmlEnd + 3;
            }
            else if (Starts(text, i, "/*") && text.IndexOf("*/", i + 2, StringComparison.Ordinal) is var blockEnd and >= 0)
            {
                i = blockEnd + 2;
            }
            else if (Starts(text, i, "//"))
            {
                while (i < text.Length && text[i] != '\n')
                {
                    i++;
                }
            }
            else if (text[i] == '\'' && CharLiteralRegex().Match(text, i) is { Success: true, Index: var at } literal && at == i)
            {
                i += literal.Length;
                result.Append("' '");
            }
            else if (text[i] == '"')
            {
                var end = EndOfString(text, i);
                var interpolated = i > 0 && (text[i - 1] == '$' || (i > 1 && text[i - 2] == '$' && text[i - 1] == '@'));
                var attributeValue = i > 1 && text[i - 1] == '=' && (char.IsLetterOrDigit(text[i - 2]) || text[i - 2] is '-' or '_' or ':');
                var value = text[i..end];

                // A value on a part's tag, or on a directive such as @onclick or @attributes, is an expression, not text.
                var isExpression = attributeValue && (inComponentTag || value.Contains('@', StringComparison.Ordinal) || IsDirective(text, i - 1));
                result.Append(interpolated || isExpression ? value : "\" \"");
                i = end;
            }
            else
            {
                if (text[i] == '<' && i + 1 < text.Length)
                {
                    inComponentTag = char.IsAsciiLetterUpper(text[i + 1]);
                }
                else if (text[i] == '>')
                {
                    inComponentTag = false;
                }

                result.Append(text[i]);
                i++;
            }
        }

        return result.ToString();
    }

    private static bool IsDirective(string text, int equalsIndex)
    {
        var start = equalsIndex;
        while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] is '-' or '_' or ':' or '.'))
        {
            start--;
        }

        return start > 0 && text[start - 1] == '@';
    }

    private static bool Starts(string text, int index, string token) => string.CompareOrdinal(text, index, token, 0, token.Length) == 0;

    /// <summary>The index just past the string that opens at <paramref name="start"/>, with nested quotes inside <c>@(...)</c> respected.</summary>
    private static int EndOfString(string text, int start)
    {
        if (Starts(text, start, "\"\"\""))
        {
            var raw = text.IndexOf("\"\"\"", start + 3, StringComparison.Ordinal);
            return raw < 0 ? text.Length : raw + 3;
        }

        var verbatim = start > 0 && text[start - 1] == '@';
        var depth = 0;
        for (var i = start + 1; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\\' && !verbatim)
            {
                i++;
            }
            else if (c == '"')
            {
                if (verbatim && i + 1 < text.Length && text[i + 1] == '"')
                {
                    i++;
                }
                else if (depth <= 0)
                {
                    return i + 1;
                }
                else
                {
                    i = EndOfString(text, i) - 1;
                }
            }
            else if (c is '(' or '{' or '[')
            {
                depth++;
            }
            else if (c is ')' or '}' or ']')
            {
                depth--;
            }
        }

        return text.Length;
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

    [GeneratedRegex(@"'(?:\\.[^']*|[^'\\])'")]
    private static partial Regex CharLiteralRegex();

    [GeneratedRegex(@"^App[A-Z]")]
    private static partial Regex AppTypeNameRegex();

    [GeneratedRegex(@"^\s*=\s*""")]
    private static partial Regex AttributeNameRegex();

    [GeneratedRegex(@"(?<attr>[A-Za-z][A-Za-z0-9_:-]*)=""@?\(?(?<name>[A-Za-z_][A-Za-z0-9_]*)\)?""")]
    private static partial Regex ForwardRegex();

    [GeneratedRegex(@"<(?<tag>[A-Za-z][A-Za-z0-9_.]*)")]
    private static partial Regex TagNameRegex();
}
