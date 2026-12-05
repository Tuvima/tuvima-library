namespace MediaEngine.Application.Tests.TuvimaId;

/// <summary>
/// Spec sign-in-without-email D3 and the Tuvima reply of 2026-12-04: Library never sends <c>tuvima_email_check</c> and never relies on
/// <c>tuvima_email_match</c>. Linking is only by the one-time local sign-in (the invitation route is not built). The sign-in tests already show
/// the pushed request carries no email; this scan stops anyone adding the parameter back in code.
/// </summary>
public sealed class TuvimaIdNoEmailGuardrailTests
{
    private static readonly string[] Forbidden = ["\"tuvima_email_check\"", "\"tuvima_email_match\"", "\"email_check\"", "\"email_match\""];

    [Fact]
    public void NoLibraryCode_NamesTheTuvimaIdEmailCheckOrEmailMatchAsAValue()
    {
        var root = FindRepoRoot();
        var offenders = new[] { "src/MediaEngine.Application/TuvimaId", "src/MediaEngine.Api", "src/MediaEngine.Contracts/TuvimaId", "src/MediaEngine.Web/Services" }
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(root, folder), "*.cs", SearchOption.AllDirectories))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(file => Forbidden.Any(text => File.ReadAllText(file).Contains(text, StringComparison.Ordinal)))
            .Select(file => Path.GetRelativePath(root, file))
            .ToList();

        Assert.Empty(offenders);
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
