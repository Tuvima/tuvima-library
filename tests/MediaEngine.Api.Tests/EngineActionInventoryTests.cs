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
    private const int MaxUnreferencedActions = 38;

    // The health checks are mapped in Program.cs, after MapEngineEndpoints, so the registration-only host the
    // inventory builds never sees them. They are listed here and in the file so they are not invisible, and
    // ProgramStillMapsTheHealthChecks keeps this list honest.
    private static readonly string[] ProgramMappedActions =
    [
        "ANY\t/health", "ANY\t/health/live", "ANY\t/health/ready",
    ];

    private static readonly string[] KnownCallers =
    [
        "dashboard", "apps", "plugin", "tool", "cast", "signalr", "engine-issued", "unreferenced",
    ];

    [Fact]
    public async Task EveryMappedEngineActionIsListedWithTheCallerThatUsesIt()
    {
        var mapped = await MappedActionsAsync();
        mapped.UnionWith(ProgramMappedActions);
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
        var problems = ListedActions().Select(row => ProblemWith(row.Key, row.Value)).OfType<string>().ToList();

        Assert.True(problems.Count == 0,
            "These Engine actions have no caller named (remove the action, or name who calls it):\n" + string.Join('\n', problems));
    }

    [Fact]
    public void AnUnreferencedRowWithoutAReason_IsAProblem_AndOneWithAReasonIsNot()
    {
        var bare = ParseRow("GET\t/x\tunreferenced");
        var blank = ParseRow("GET\t/x\tunreferenced\t  ");
        var named = ParseRow("GET\t/x\tunreferenced\tVideos D21; no Dashboard caller, removal candidate");
        var called = ParseRow("GET\t/x\tdashboard");

        Assert.Contains("needs a reason", ProblemWith("GET\t/x", bare));
        Assert.Contains("needs a reason", ProblemWith("GET\t/x", blank));
        Assert.Null(ProblemWith("GET\t/x", named));
        Assert.Null(ProblemWith("GET\t/x", called));
        Assert.Contains("unreferenced' cannot be combined", ProblemWith("GET\t/x", ParseRow("GET\t/x\tunreferenced,dashboard\twhy")));
        Assert.NotNull(ProblemWith("GET\t/x", ParseRow("GET\t/x\t")));
    }

    [Fact]
    public void TheActionsNoFirstPartyCallerUsesOnlyShrink()
    {
        var count = ListedActions().Count(row => row.Value.Callers.Contains("unreferenced", StringComparer.Ordinal));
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

    [Fact]
    public void ProgramStillMapsTheHealthChecks()
    {
        var program = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "src", "MediaEngine.Api", "Program.cs"));
        foreach (var action in ProgramMappedActions)
        {
            var address = action[(action.IndexOf('\t') + 1)..];
            Assert.Contains($"app.MapHealthChecks(\"{address}\"", program, StringComparison.Ordinal);
        }
    }

    private sealed record ListedRow(string[] Callers, string Reason);

    private static ListedRow ParseRow(string line)
    {
        var parts = line.Split('\t');
        Assert.True(parts.Length is 3 or 4, $"Inventory row needs verb, address, callers and, for unreferenced rows, a reason: '{line}'");
        return new ListedRow(parts[2].Split(',', StringSplitOptions.RemoveEmptyEntries), parts.Length == 4 ? parts[3] : string.Empty);
    }

    private static string? ProblemWith(string action, ListedRow row)
    {
        var callers = row.Callers;
        if (callers.Length == 0 || callers.Any(caller => !KnownCallers.Contains(caller, StringComparer.Ordinal)))
        {
            return $"{action}: '{string.Join(',', callers)}'";
        }

        if (callers.Contains("unreferenced", StringComparer.Ordinal) && callers.Length > 1)
        {
            return $"{action}: 'unreferenced' cannot be combined with a caller";
        }

        if (callers.Contains("unreferenced", StringComparer.Ordinal) && string.IsNullOrWhiteSpace(row.Reason))
        {
            return $"{action}: 'unreferenced' needs a reason (the Locked or Built spec, plugin contract or policy test that names it)";
        }

        return null;
    }

    private static Dictionary<string, ListedRow> ListedActions()
    {
        var path = Path.Combine(FindRepositoryRoot(), "tests", "MediaEngine.Api.Tests", "EngineActionInventory.tsv");
        var rows = new Dictionary<string, ListedRow>(StringComparer.Ordinal);
        foreach (var line in File.ReadAllLines(path))
        {
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            var parts = line.Split('\t');
            var key = $"{parts[0]}	{parts[1]}";
            var row = ParseRow(line);
            Assert.True(rows.TryAdd(key, row), $"Inventory lists '{key}' twice.");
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
