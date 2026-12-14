namespace MediaEngine.Application.Tests;

/// <summary>The hand-kept lists of service files in the shell's services folder that the guardrails in this project read.</summary>
internal static class ShellServiceLists
{
    /// <summary>
    /// The only folders that may be named as an exception in <c>shell-services-added-by-other-threads.txt</c> (a line ending in "/").
    /// Adding another folder line fails <see cref="ShellServicesShrinkGuardrailTests"/>; a new exception is a decision, not an edit.
    /// </summary>
    public static readonly string[] AllowedExceptionFolders = ["WatchTogether/"];

    private static string AddedByOtherThreadsPath => Path.Combine(SourceTree.Root, "tests", "MediaEngine.Application.Tests", "shell-services-added-by-other-threads.txt");

    private static string BaselinePath => Path.Combine(SourceTree.Root, "tests", "MediaEngine.Application.Tests", "shell-services-baseline.txt");

    public static List<string> Baseline() => ReadList(BaselinePath);

    /// <summary>Every line of the baseline file as written, comments included (the reason check reads the line above each file).</summary>
    public static List<string> BaselineRaw() => File.ReadAllLines(BaselinePath).ToList();

    // Lines of the second list that end in "/" name a whole folder that is allowed whether or not its files exist yet (built concurrently
    // by another thread, to be moved by the health pass); they never go stale and are not counted. Every other line is one file.
    public static List<string> ExceptionFolders() => ReadList(AddedByOtherThreadsPath).Where(line => line.EndsWith('/')).ToList();

    public static List<string> AddedByOtherThreads() => ReadList(AddedByOtherThreadsPath).Where(line => !line.EndsWith('/')).ToList();

    private static List<string> ReadList(string path) => File.ReadAllLines(path)
        .Select(line => line.Trim())
        .Where(line => line.Length > 0 && !line.StartsWith('#'))
        .ToList();
}
