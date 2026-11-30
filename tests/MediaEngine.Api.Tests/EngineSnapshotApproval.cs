using System.Text;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Approved-file comparison for the three Engine snapshots set up by health pass WP16 (the app's ingredient list, the
/// Engine action list and the background-service list). On a difference the actual text is written next to the approved
/// file as <c>&lt;name&gt;.received.txt</c> and the failure message lists every added and removed line, so an unplanned
/// change reads as a short diff. Accepting an intended change is a plain file copy (received over approved), or
/// <c>tools/Update-EngineSnapshots.ps1</c>.
/// </summary>
internal static class EngineSnapshotApproval
{
    private const string ApprovedSuffix = ".approved.txt";
    private const int MaxDiffLines = 120;

    public static void Verify(string fileName, string actual)
    {
        var approvedPath = ApprovedPath(fileName);
        var receivedPath = approvedPath[..^ApprovedSuffix.Length] + ".received.txt";
        var normalised = Normalise(actual);

        var expected = File.Exists(approvedPath) ? Normalise(File.ReadAllText(approvedPath)) : null;
        if (string.Equals(expected, normalised, StringComparison.Ordinal))
        {
            if (File.Exists(receivedPath))
            {
                File.Delete(receivedPath);
            }

            return;
        }

        File.WriteAllText(receivedPath, normalised, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        var difference = expected is null
            ? $"The approved file does not exist yet ({Path.GetFileName(approvedPath)})."
            : Describe(expected, normalised);
        Assert.Fail(
            $"Snapshot mismatch for '{Path.GetFileName(approvedPath)}'. Lines starting with '-' are in the approved file only; '+' are new.\n"
            + difference
            + $"\n  approved: {approvedPath}\n  received: {receivedPath}\n"
            + "If the change is intended, copy received over approved (or run tools/Update-EngineSnapshots.ps1) and review the diff. "
            + "Otherwise the code changed something it should not have.");
    }

    /// <summary>The added and removed lines between two texts, in file order, as a readable list.</summary>
    public static string Describe(string expected, string actual)
    {
        var before = expected.Split('\n');
        var after = actual.Split('\n');

        var prefix = 0;
        while (prefix < before.Length && prefix < after.Length && before[prefix] == after[prefix])
        {
            prefix++;
        }

        var suffix = 0;
        while (suffix < before.Length - prefix && suffix < after.Length - prefix
            && before[^(suffix + 1)] == after[^(suffix + 1)])
        {
            suffix++;
        }

        var left = before[prefix..(before.Length - suffix)];
        var right = after[prefix..(after.Length - suffix)];

        // Longest common subsequence of the differing middle, so a moved line shows as a removal plus an addition.
        var lengths = new int[left.Length + 1, right.Length + 1];
        for (var i = left.Length - 1; i >= 0; i--)
        {
            for (var j = right.Length - 1; j >= 0; j--)
            {
                lengths[i, j] = left[i] == right[j]
                    ? lengths[i + 1, j + 1] + 1
                    : Math.Max(lengths[i + 1, j], lengths[i, j + 1]);
            }
        }

        var lines = new List<string>();
        var a = 0;
        var b = 0;
        while (a < left.Length || b < right.Length)
        {
            if (a < left.Length && b < right.Length && left[a] == right[b])
            {
                a++;
                b++;
            }
            else if (b >= right.Length || (a < left.Length && lengths[a + 1, b] >= lengths[a, b + 1]))
            {
                lines.Add($"- (line {prefix + a + 1}) {left[a]}");
                a++;
            }
            else
            {
                lines.Add($"+ (line {prefix + b + 1}) {right[b]}");
                b++;
            }
        }

        var shown = lines.Take(MaxDiffLines).ToList();
        if (lines.Count > shown.Count)
        {
            shown.Add($"... and {lines.Count - shown.Count} more changed lines (see the received file)");
        }

        return $"{lines.Count(line => line[0] == '-')} removed, {lines.Count(line => line[0] == '+')} added:\n" + string.Join('\n', shown);
    }

    public static string Normalise(string text) => text.ReplaceLineEndings("\n").TrimEnd('\n') + "\n";

    private static string ApprovedPath(string fileName)
    {
        Assert.EndsWith(ApprovedSuffix, fileName, StringComparison.Ordinal);
        return Path.Combine(FindRepositoryRoot(), "tests", "MediaEngine.Api.Tests", "Fixtures", fileName);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "MediaEngine.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Repository root not found.");
    }
}
