namespace MediaEngine.Application.Tests;

/// <summary>
/// The shell's services folder (<c>src/MediaEngine.Api/Services</c>) is being emptied into the Application module (health pass
/// WP22 to WP28), so it may only get smaller. <c>shell-services-baseline.txt</c> lists every service file still in it. A file
/// that is not on the list fails (nothing new goes into the shell: new Engine services start in the Application module), and a
/// listed file that is gone fails until its line is removed, so the list shrinks in the same change that moves the file.
/// </summary>
public sealed class ShellServicesShrinkGuardrailTests
{
    // The number of files on the list, as a chain of the values it has had, oldest first; the last one is in force.
    // Moving files out appends the new, lower number; the chain must never rise (TheRecordedCountChain_OnlyGoesDown).
    // 880 = the folder at the start of WP22; 876 after the Activity pilot moved four files out; 874 after the two files
    // the pilot leans on (the display rules and the artwork owner rule) moved with it.
    private static readonly int[] RecordedFileCountChain = [880, 876, 874];

    private static string BaselinePath => Path.Combine(SourceTree.Root, "tests", "MediaEngine.Application.Tests", "shell-services-baseline.txt");

    [Fact]
    public void NoNewFile_IsAddedToTheShellsServicesFolder()
    {
        var listed = Listed().ToHashSet(StringComparer.Ordinal);

        var added = Present().Where(file => !listed.Contains(file)).ToList();

        Assert.True(
            added.Count == 0,
            "These files are new in the shell's services folder, which may only shrink. Put new Engine services in the Application module (src/MediaEngine.Application/<Area>/): "
            + string.Join(", ", added));
    }

    [Fact]
    public void EveryListedFile_IsStillInTheShellsServicesFolder()
    {
        var present = Present().ToHashSet(StringComparer.Ordinal);

        var gone = Listed().Where(file => !present.Contains(file)).ToList();

        Assert.True(
            gone.Count == 0,
            "These files left the shell's services folder; remove their lines from shell-services-baseline.txt and append the new, lower count to RecordedFileCountChain: "
            + string.Join(", ", gone));
    }

    [Fact]
    public void TheList_HoldsTheRecordedNumberOfFiles()
    {
        var listed = Listed();

        Assert.Equal(RecordedFileCountChain[^1], listed.Count);
        Assert.Equal(listed.Count, listed.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void TheRecordedCountChain_OnlyGoesDown()
    {
        var rising = RecordedFileCountChain.Zip(RecordedFileCountChain.Skip(1), (older, newer) => newer > older).Any(rose => rose);

        Assert.False(rising, "The list of service files still in the shell may only get shorter: " + string.Join(" -> ", RecordedFileCountChain));
    }

    [Fact]
    public void TheList_IsKeptInOrder_SoTwoChangesDoNotFightOverItsLayout()
    {
        var listed = Listed();

        Assert.Equal(listed.OrderBy(line => line, StringComparer.Ordinal).ToList(), listed);
    }

    private static List<string> Present() => SourceTree.CsFiles(SourceTree.ShellServices).Select(file => file.Relative).ToList();

    private static List<string> Listed() => File.ReadAllLines(BaselinePath)
        .Select(line => line.Trim())
        .Where(line => line.Length > 0 && !line.StartsWith('#'))
        .ToList();
}
