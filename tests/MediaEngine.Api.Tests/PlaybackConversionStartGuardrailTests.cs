using System.Text.RegularExpressions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Only the player's own request for a manifest may start a conversion. Every other reader of a manifest inside the Engine (the player
/// state, history, chapter lists) describes the title without the abilities the browser reported, so a start made from there chose another
/// method and replaced the viewer's conversion every few seconds (issues 1475, 1476, 1479).
/// </summary>
public sealed class PlaybackConversionStartGuardrailTests
{
    [Fact]
    public void OnlyThePlaybackManifestRoute_AsksForAManifestThatMayStartAConversion()
    {
        var root = FindRepoRoot();
        var offenders = new List<string>();
        foreach (var file in new[] { "MediaEngine.Api", "MediaEngine.Application" }
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(root, "src", project), "*.cs", SearchOption.AllDirectories))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            var name = Path.GetFileName(file);
            if (name is "PlaybackCapabilitiesService.cs" or "PlaybackEndpoints.cs")
            {
                continue;
            }

            foreach (Match call in Regex.Matches(File.ReadAllText(file), @"BuildManifestAsync\((?<arguments>[^;]*);"))
            {
                if (!call.Groups["arguments"].Value.Contains("describeOnly: true", StringComparison.Ordinal))
                {
                    offenders.Add($"{name}: {call.Value}");
                }
            }
        }

        Assert.True(offenders.Count == 0,
            "These manifest reads can start a conversion without the player's reported abilities; pass describeOnly: true: "
            + string.Join(" | ", offenders));
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MediaEngine.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
