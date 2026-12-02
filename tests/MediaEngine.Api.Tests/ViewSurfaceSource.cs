namespace MediaEngine.Api.Tests;

/// <summary>
/// Reads the View connection point as it is split today: the route files (<c>Endpoints/ViewEndpoints*.cs</c>) and the services they call
/// (<c>Services/View</c>). The text checks that used to read one file read the route text for what a route calls and the service method
/// for the check it runs (health pass WP19 file 4).
/// </summary>
internal static class ViewSurfaceSource
{
    private static readonly string[] MemberStarts = ["\n    public ", "\n    private ", "\n    internal ", "\n    protected "];

    public static string Root { get; } = FindRepoRoot();

    public static string Read(string relativeToApi)
    {
        var inShell = Path.Combine(Root, "src", "MediaEngine.Api", relativeToApi.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(inShell) || !relativeToApi.StartsWith("Services/View/", StringComparison.Ordinal))
        {
            return File.ReadAllText(inShell);
        }

        // The View services moved into the Application module (health pass WP24 part 2).
        return File.ReadAllText(Path.Combine(Root, "src", "MediaEngine.Application", "View", relativeToApi["Services/View/".Length..]));
    }

    /// <summary>The main route file followed by every route file split from it.</summary>
    public static string Routes() => string.Concat(RouteFiles().Select(File.ReadAllText));

    /// <summary>Every file in the View services folders (the Application module and what is left in the shell).</summary>
    public static string Services() => string.Concat(new[]
        {
            Path.Combine(Root, "src", "MediaEngine.Application", "View"),
            Path.Combine(Root, "src", "MediaEngine.Api", "Services", "View"),
        }
        .SelectMany(folder => Directory.EnumerateFiles(folder, "*.cs"))
        .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal).Select(File.ReadAllText));

    public static IEnumerable<string> RouteFiles() => Directory
        .EnumerateFiles(Path.Combine(Root, "src", "MediaEngine.Api", "Endpoints"), "ViewEndpoints*.cs")
        .OrderBy(path => path, StringComparer.Ordinal);

    /// <summary>The text of one route: from where it is mapped to the end of its chain of settings (its WithName).</summary>
    public static string Route(string source, string mapCall)
    {
        var start = source.IndexOf(mapCall, StringComparison.Ordinal);
        Assert.True(start >= 0, $"{mapCall} is missing.");
        var end = source.IndexOf(".WithName(", start, StringComparison.Ordinal);
        Assert.True(end > start, $"{mapCall} has no WithName.");
        return source[start..end];
    }

    /// <summary>The text of one member of a class: from its signature to the next member.</summary>
    public static string Member(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"{signature} is missing.");
        var next = MemberStarts
            .Select(marker => source.IndexOf(marker, start + signature.Length, StringComparison.Ordinal))
            .Where(index => index >= 0)
            .DefaultIfEmpty(source.Length)
            .Min();
        return source[start..next];
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MediaEngine.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Could not locate the repository root.");
    }
}
