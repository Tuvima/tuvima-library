using System.Diagnostics;
using System.Text.RegularExpressions;

namespace MediaEngine.Application.Tests;

/// <summary>
/// No current engineering or rules document names a source, test, tool or config path that no longer exists (health pass WP29;
/// wave 5 moved whole folders, and a document that still names the old place sends the next reader, or agent, to nothing).
/// Checked: the rules, the code tours (<c>AGENTS.md</c>, the <c>CLAUDE.md</c> files), the architecture pages and every
/// engineering document that is not a record. Not checked, by design: <c>engineering/specs/</c> (a Locked body is never
/// rewritten), and the folders kept as history (plans, proposals, reports, handoffs, validation, docs-overhaul).
/// A path that cannot be fixed yet is listed, with its reason, in <c>doc-paths-allowlist.txt</c>; that list may only shrink.
/// </summary>
public sealed class DocumentedPathsGuardrailTests
{
    private static readonly string[] RecordFolders = ["specs", "plans", "proposals", "reports", "handoffs", "validation", "docs-overhaul"];

    // A path in running text: starts with one of the repository's code folders and runs to the end of the word.
    // The character after it decides whether it is a whole path (a "<", "*", "{" or "[" after it means a pattern or placeholder).
    private static readonly Regex NamedPath = new(
        @"(?<![\w/.\-])((?:src|tests|tools|config|clients|scripts)/[A-Za-z0-9_.\-/]*)(?![A-Za-z0-9_.\-/])(.?)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    [Fact]
    public void NoCurrentDocument_NamesAPathThatNoLongerExists()
    {
        var allowed = Allowlist().Select(entry => (entry.Document, entry.Path)).ToHashSet();
        var missing = MissingPaths().Where(found => !allowed.Contains(found)).ToList();

        Assert.True(
            missing.Count == 0,
            "These documents name a path that does not exist (fix the document, or, if it cannot be fixed yet, list it with its reason in doc-paths-allowlist.txt):\n"
            + string.Join('\n', missing.Select(found => $"{found.Document}: {found.Path}")));
    }

    [Fact]
    public void EveryAllowlistEntry_IsStillNeeded_AndHasAReason()
    {
        var entries = Allowlist();
        var stillMissing = MissingPaths().ToHashSet();

        Assert.All(entries, entry => Assert.False(string.IsNullOrWhiteSpace(entry.Reason), $"{entry.Document}: {entry.Path} has no reason."));
        var stale = entries.Where(entry => !stillMissing.Contains((entry.Document, entry.Path))).ToList();
        Assert.True(
            stale.Count == 0,
            "These allow-list entries are stale (the path exists now, or the document no longer names it); remove them:\n"
            + string.Join('\n', stale.Select(entry => $"{entry.Document}: {entry.Path}")));
    }

    [Fact]
    public void TheCheckSeesTheDocuments_SoItCannotPassByScanningNothing()
    {
        var documents = Documents();

        Assert.Contains("AGENTS.md", documents);
        Assert.Contains("engineering/architecture/overview.md", documents);
        Assert.Contains("engineering/architecture/decisions/0017-where-engine-logic-lives.md", documents);
        Assert.Contains(".claude/rules/architecture-boundaries.md", documents);
        Assert.Contains("docs/architecture/backup-and-restore.md", documents);
        Assert.DoesNotContain(documents, document => document.StartsWith("engineering/specs/", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("a path `src/MediaEngine.Api/Services/Plugins/PluginCatalog.cs` that moved", "src/MediaEngine.Api/Services/Plugins/PluginCatalog.cs")]
    [InlineData("see src/MediaEngine.Api/Services/Plugins/. Then", "src/MediaEngine.Api/Services/Plugins")]
    public void TheCheckFindsAPathInRunningText(string text, string expected)
    {
        var found = NamedPath.Matches(text).Select(match => match.Groups[1].Value.TrimEnd('.', ',', ';', ':', ')', '/')).ToList();

        Assert.Contains(expected, found);
    }

    [Fact]
    public void TheCheckWouldFlagAMovedPath()
    {
        Assert.False(File.Exists(Path.Combine(SourceTree.Root, "src", "MediaEngine.Api", "Services", "Plugins", "PluginCatalog.cs")));
        Assert.True(File.Exists(Path.Combine(SourceTree.Root, "src", "MediaEngine.Application", "Plugins", "PluginCatalog.cs")));
    }

    private static List<string> Documents()
    {
        var root = SourceTree.Root;
        var documents = new List<string> { "AGENTS.md", "CLAUDE.md", "src/MediaEngine.Web/CLAUDE.md" };
        documents.AddRange(MarkdownIn(".claude/rules"));
        documents.AddRange(MarkdownIn("docs/architecture"));
        foreach (var folder in Directory.EnumerateDirectories(Path.Combine(root, "engineering")).Select(Path.GetFileName))
        {
            if (!RecordFolders.Contains(folder!, StringComparer.Ordinal))
            {
                documents.AddRange(MarkdownIn("engineering/" + folder));
            }
        }

        documents.AddRange(Directory.EnumerateFiles(Path.Combine(root, "engineering"), "*.md").Select(Relative));
        return documents.Distinct(StringComparer.Ordinal).Where(document => File.Exists(Path.Combine(root, document))).Order(StringComparer.Ordinal).ToList();
    }

    private static IEnumerable<string> MarkdownIn(string folder)
    {
        var path = Path.Combine(SourceTree.Root, folder);
        return Directory.Exists(path)
            ? Directory.EnumerateFiles(path, "*.md", SearchOption.AllDirectories).Select(Relative)
            : [];
    }

    private static string Relative(string fullPath) => Path.GetRelativePath(SourceTree.Root, fullPath).Replace('\\', '/');

    private static List<(string Document, string Path)> MissingPaths()
    {
        var missing = new List<(string, string)>();
        foreach (var document in Documents())
        {
            var text = File.ReadAllText(Path.Combine(SourceTree.Root, document));
            foreach (Match match in NamedPath.Matches(text))
            {
                var path = match.Groups[1].Value.TrimEnd('.', ',', ';', ':', ')', '/');
                var next = match.Groups[2].Value;
                if (path.Length == 0 || path.Contains('<') || (next.Length == 1 && "<*{[".Contains(next[0])))
                {
                    continue;
                }

                if (!ExistsInTheRepository(path))
                {
                    missing.Add((document, path));
                }
            }
        }

        return missing.Distinct().ToList();
    }

    // A path exists when the repository has it, not when this machine happens to: a folder the Engine creates at run time
    // (config/.keys, for one) or any other git-ignored local file must not change the answer. Falls back to the disk
    // only where git cannot answer (a source archive with no repository).
    private static bool ExistsInTheRepository(string path)
    {
        var tracked = TrackedPaths.Value;
        if (tracked is null)
        {
            return File.Exists(Path.Combine(SourceTree.Root, path)) || Directory.Exists(Path.Combine(SourceTree.Root, path));
        }

        return tracked.Contains(path) || tracked.GetViewBetween(path + "/", path + "/\uffff").Count > 0;
    }

    private static readonly Lazy<SortedSet<string>?> TrackedPaths = new(ReadTrackedPaths);

    private static SortedSet<string>? ReadTrackedPaths()
    {
        try
        {
            var start = new ProcessStartInfo("git", "ls-files -z --cached --others --exclude-standard")
            {
                WorkingDirectory = SourceTree.Root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            using var process = Process.Start(start);
            if (process is null)
            {
                return null;
            }

            var output = process.StandardOutput.ReadToEnd();
            process.StandardError.ReadToEnd();
            if (!process.WaitForExit(30_000) || process.ExitCode != 0)
            {
                return null;
            }

            return new SortedSet<string>(
                output.Split('\0', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // No git on this machine: the caller reads the disk instead.
            return null;
        }
    }

    private static List<(string Document, string Path, string Reason)> Allowlist() =>
        File.ReadAllLines(Path.Combine(SourceTree.Root, "tests", "MediaEngine.Application.Tests", "doc-paths-allowlist.txt"))
            .Where(line => line.Trim().Length > 0 && !line.TrimStart().StartsWith('#'))
            .Select(line => line.Split('|', 3, StringSplitOptions.TrimEntries))
            .Select(parts => (parts[0], parts.Length > 1 ? parts[1] : string.Empty, parts.Length > 2 ? parts[2] : string.Empty))
            .ToList();
}
