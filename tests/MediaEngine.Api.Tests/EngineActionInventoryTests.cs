using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Every action the Engine maps is listed in <c>EngineActionInventory.tsv</c> with the caller that uses it
/// (health pass WP9, D13). An action nobody calls cannot be added or kept without being named as such, and
/// the list of those can only shrink.
/// </summary>
public sealed class EngineActionInventoryTests
{
    // Actions with no first-party caller found (Dashboard, phone and TV apps, plugins, tools, cast receiver).
    // Lower this when one is removed or gets a caller; never raise it to make a new action pass.
    private const int MaxUnreferencedActions = 54;

    private static readonly string[] KnownCallers =
    [
        "dashboard", "apps", "plugin", "tool", "cast", "signalr", "engine-issued", "unreferenced",
    ];

    [Fact]
    public async Task EveryMappedEngineActionIsListedWithTheCallerThatUsesIt()
    {
        var mapped = await MappedActionsAsync();
        var listed = ListedActions();

        var missing = mapped.Except(listed.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        Assert.True(missing.Count == 0,
            "These Engine actions are mapped but not listed in EngineActionInventory.tsv; add each with the caller that uses it:\n"
            + string.Join('\n', missing));

        var stale = listed.Keys.Except(mapped, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        Assert.True(stale.Count == 0,
            "These rows in EngineActionInventory.tsv name an action that is no longer mapped; delete them:\n"
            + string.Join('\n', stale));
    }

    [Fact]
    public void EveryListedEngineActionNamesAKnownCaller()
    {
        var problems = new List<string>();
        foreach (var (action, callers) in ListedActions())
        {
            if (callers.Length == 0 || callers.Any(caller => !KnownCallers.Contains(caller, StringComparer.Ordinal)))
            {
                problems.Add($"{action}: '{string.Join(',', callers)}'");
            }
            else if (callers.Contains("unreferenced", StringComparer.Ordinal) && callers.Length > 1)
            {
                problems.Add($"{action}: 'unreferenced' cannot be combined with a caller");
            }
        }

        Assert.True(problems.Count == 0,
            "These Engine actions have no caller named (remove the action, or name who calls it):\n" + string.Join('\n', problems));
    }

    [Fact]
    public void TheActionsNoFirstPartyCallerUsesOnlyShrink()
    {
        var count = ListedActions().Count(row => row.Value.Contains("unreferenced", StringComparer.Ordinal));
        Assert.True(count <= MaxUnreferencedActions,
            $"{count} Engine actions have no first-party caller, more than the {MaxUnreferencedActions} allowed.");
    }

    private static async Task<HashSet<string>> MappedActionsAsync()
    {
        var build = typeof(MappedEndpointInventoryTests).GetMethod("BuildEndpointOnlyApplication", BindingFlags.NonPublic | BindingFlags.Static)!;
        await using var app = (WebApplication)build.Invoke(null, null)!;
        return ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["ANY"])
                .Select(method => $"{method}\t{endpoint.RoutePattern.RawText}"))
            .ToHashSet(StringComparer.Ordinal);
    }

    private static Dictionary<string, string[]> ListedActions()
    {
        var path = Path.Combine(FindRepositoryRoot(), "tests", "MediaEngine.Api.Tests", "EngineActionInventory.tsv");
        var rows = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var line in File.ReadAllLines(path))
        {
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            var parts = line.Split('\t');
            Assert.True(parts.Length == 3, $"Inventory row needs verb, address and callers: '{line}'");
            var key = $"{parts[0]}\t{parts[1]}";
            Assert.True(rows.TryAdd(key, parts[2].Split(',', StringSplitOptions.RemoveEmptyEntries)), $"Inventory lists '{key}' twice.");
        }

        return rows;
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
