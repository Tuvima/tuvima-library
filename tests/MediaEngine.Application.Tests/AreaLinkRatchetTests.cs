using System.Text.Json;

namespace MediaEngine.Application.Tests;

/// <summary>
/// Links between areas only go down (health pass D17, WP22a). For every ordered pair of areas in the Application module the
/// number of files that import the other area is recorded in <c>area-links-baseline.json</c> as a chain of the values it has
/// had. The check fails when a number rises, when a pair appears that is not in the baseline, and when a number falls but the
/// baseline was not lowered with it. Areas still in the shell are not counted, so each move packet (WP23 to WP28) adds its
/// areas' pairs to the baseline in the same change that moves them.
/// </summary>
public sealed class AreaLinkRatchetTests : IDisposable
{
    private readonly string _scratch = Path.Combine(Path.GetTempPath(), $"tuvima-area-links-{Guid.NewGuid():N}");

    private static string BaselinePath => Path.Combine(SourceTree.Root, "tests", "MediaEngine.Application.Tests", "area-links-baseline.json");

    [Fact]
    public void NoPairOfAreas_LinksMoreFilesThanRecorded_AndNoNewPairAppears()
    {
        var recorded = Baseline();
        var counted = AreaLinks.Count(SourceTree.ApplicationProject);

        var problems = new List<string>();
        foreach (var (pair, count) in counted)
        {
            if (!recorded.TryGetValue(pair, out var chain))
            {
                problems.Add($"{pair}: {count} file(s) link a pair of areas that is not in the baseline");
            }
            else if (count > chain[^1])
            {
                problems.Add($"{pair}: {count} files, the baseline records {chain[^1]}");
            }
        }

        Assert.True(
            problems.Count == 0,
            "Links between areas may only go down. Remove the new import (or move the shared code down into the area both lean on): " + string.Join("; ", problems));
    }

    [Fact]
    public void WhenALinkIsRemoved_TheBaselineIsLoweredInTheSameChange()
    {
        var recorded = Baseline();
        var counted = AreaLinks.Count(SourceTree.ApplicationProject);

        var stale = recorded
            .Where(item => counted.GetValueOrDefault(item.Key) != item.Value[^1])
            .Select(item => $"{item.Key}: {counted.GetValueOrDefault(item.Key)} files now, the baseline records {item.Value[^1]}")
            .ToList();

        Assert.True(
            stale.Count == 0,
            "A link count went down; append the lower number to its chain in area-links-baseline.json (a pair that reached 0 keeps its chain ending in 0): " + string.Join("; ", stale));
    }

    [Fact]
    public void TheBaselineChains_OnlyGoDown()
    {
        var rising = Baseline()
            .Where(item => item.Value.Length == 0 || item.Value.Zip(item.Value.Skip(1), (older, newer) => newer > older).Any(rose => rose))
            .Select(item => item.Key + ": " + string.Join(" -> ", item.Value))
            .ToList();

        Assert.True(rising.Count == 0, "A link count was raised (or its chain is empty); a chain only ever goes down: " + string.Join("; ", rising));
    }

    [Fact]
    public void TheBaseline_OnlyNamesAreasThatExist()
    {
        var areas = AreaLinks.AreasIn(SourceTree.ApplicationProject).ToHashSet(StringComparer.Ordinal);

        var unknown = Baseline().Keys
            .Where(pair => pair.Split("->") is not [var from, var to] || !areas.Contains(from) || !areas.Contains(to))
            .ToList();

        Assert.True(unknown.Count == 0, "The baseline names areas that are not folders of the Application module: " + string.Join(", ", unknown));
    }

    [Fact]
    public void AnImportAddedFromOneAreaToAnother_RaisesTheCount()
    {
        // A trial change on a scratch copy of the layout: Alpha leans on Beta in one file, then in a second.
        Directory.CreateDirectory(Path.Combine(_scratch, "Alpha"));
        Directory.CreateDirectory(Path.Combine(_scratch, "Beta"));
        File.WriteAllText(Path.Combine(_scratch, "Beta", "Thing.cs"), "namespace MediaEngine.Application.Beta;\npublic sealed class Thing;\n");
        File.WriteAllText(Path.Combine(_scratch, "Alpha", "One.cs"), "using MediaEngine.Application.Beta;\nnamespace MediaEngine.Application.Alpha;\npublic sealed class One(Thing thing);\n");
        Assert.Equal(1, AreaLinks.Count(_scratch)["Alpha->Beta"]);

        File.WriteAllText(Path.Combine(_scratch, "Alpha", "Two.cs"), "namespace MediaEngine.Application.Alpha;\npublic sealed class Two(MediaEngine.Application.Beta.Thing thing);\n");

        Assert.Equal(2, AreaLinks.Count(_scratch)["Alpha->Beta"]);
        Assert.False(AreaLinks.Count(_scratch).ContainsKey("Beta->Alpha"));
    }

    [Fact]
    public void AMentionInAComment_IsNotALink()
    {
        Directory.CreateDirectory(Path.Combine(_scratch, "Alpha"));
        Directory.CreateDirectory(Path.Combine(_scratch, "Beta"));
        File.WriteAllText(Path.Combine(_scratch, "Alpha", "One.cs"), "// see MediaEngine.Application.Beta for the rest\nnamespace MediaEngine.Application.Alpha;\npublic sealed class One;\n");

        Assert.Empty(AreaLinks.Count(_scratch));
    }

    [Fact]
    public void EveryFileInAnArea_HasANamespaceThatStartsWithItsAreaName()
    {
        // The link count reads the namespace an import names, so a file must live in the namespace of its folder.
        var wrong = new List<string>();
        foreach (var area in AreaLinks.AreasIn(SourceTree.ApplicationProject))
        {
            var expected = "MediaEngine.Application." + area;
            foreach (var file in SourceTree.CsFiles(Path.Combine(SourceTree.ApplicationProject, area)))
            {
                var match = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(file.FullPath), @"^\s*namespace\s+([\w.]+)", System.Text.RegularExpressions.RegexOptions.Multiline);
                if (!match.Success || (match.Groups[1].Value != expected && !match.Groups[1].Value.StartsWith(expected + ".", StringComparison.Ordinal)))
                {
                    wrong.Add(area + "/" + file.Relative);
                }
            }
        }

        Assert.True(wrong.Count == 0, "These files are not in the namespace of their area folder: " + string.Join(", ", wrong));
    }

    [Fact]
    public void NoGlobalUsing_HidesALinkToAnArea()
    {
        // A global using would give every file a link the counter cannot see.
        var areas = AreaLinks.AreasIn(SourceTree.ApplicationProject);
        var offenders = new[] { SourceTree.ApplicationProject, SourceTree.Src("MediaEngine.Api") }
            .SelectMany(root => SourceTree.CsFiles(root))
            .Where(file => System.Text.RegularExpressions.Regex.IsMatch(
                SourceTree.WithoutComments(File.ReadAllText(file.FullPath)),
                @"^\s*global\s+using\s+(static\s+)?MediaEngine\.Application\.(" + string.Join("|", areas) + @")\b",
                System.Text.RegularExpressions.RegexOptions.Multiline))
            .Select(file => file.Relative)
            .ToList();

        Assert.True(offenders.Count == 0, "A global using of an Application area hides links from the ratchet: " + string.Join(", ", offenders));
    }

    [Fact]
    public void TheContractAndRegistrationFolders_AreNotAreas()
    {
        var areas = AreaLinks.AreasIn(SourceTree.ApplicationProject);

        Assert.DoesNotContain("ReadModels", areas);
        Assert.DoesNotContain("Services", areas);
        Assert.DoesNotContain("DependencyInjection", areas);
        Assert.Contains("Activity", areas);
    }

    public void Dispose()
    {
        if (Directory.Exists(_scratch))
        {
            Directory.Delete(_scratch, recursive: true);
        }
    }

    private static Dictionary<string, int[]> Baseline()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(BaselinePath));
        return document.RootElement.GetProperty("pairs").EnumerateObject()
            .ToDictionary(pair => pair.Name, pair => pair.Value.EnumerateArray().Select(value => value.GetInt32()).ToArray(), StringComparer.Ordinal);
    }
}
