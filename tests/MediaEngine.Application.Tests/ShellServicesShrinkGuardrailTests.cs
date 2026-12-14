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
    // the pilot leans on (the display rules and the artwork owner rule) moved with it; 825 after WP23's read services moved (39 files)
    // with the ten leaf helpers they lean on. 68 after WP28 part B: what is left is the final allow-list of web-bound files, each with its reason
    // (the two Watch Together files that were covered by a folder exception now have their own lines).
    private static readonly int[] RecordedFileCountChain = [880, 876, 874, 825, 775, 724, 622, 527, 408, 354, 353, 242, 138, 68];

    // Files other threads merged into the shell's services folder after the baseline was recorded (Services/LiveTv, 21 files). They moved into the
    // Application module with WP28 part B, so the list is now empty; it may only get shorter and never takes a new line.
    private static readonly int[] AddedByOtherThreadsCountChain = [21, 0];

    [Fact]
    public void NoNewFile_IsAddedToTheShellsServicesFolder()
    {
        var listed = Listed().Concat(ListedAsAddedByOtherThreads()).ToHashSet(StringComparer.Ordinal);
        var folders = ExceptionFolders();

        var added = Present()
            .Where(file => !listed.Contains(file) && !folders.Any(folder => file.StartsWith(folder, StringComparison.Ordinal)))
            .ToList();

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
    public void EveryFileListedAsAddedByOtherThreads_IsStillInTheShell_AndIsNotAlsoOnTheBaseline()
    {
        var present = Present().ToHashSet(StringComparer.Ordinal);
        var added = ListedAsAddedByOtherThreads();

        var gone = added.Where(file => !present.Contains(file)).ToList();
        var duplicated = added.Intersect(Listed(), StringComparer.Ordinal).ToList();

        Assert.True(
            gone.Count == 0,
            "These files left the shell's services folder; remove their lines from shell-services-added-by-other-threads.txt: " + string.Join(", ", gone));
        Assert.True(duplicated.Count == 0, "These files are on both lists: " + string.Join(", ", duplicated));
        Assert.Equal(added.Count, added.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void TheList_HoldsTheRecordedNumberOfFiles()
    {
        var listed = Listed();

        Assert.Equal(RecordedFileCountChain[^1], listed.Count);
        Assert.Equal(listed.Count, listed.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void TheListOfFilesAddedByOtherThreads_HoldsTheRecordedNumber_AndOnlyGoesDown()
    {
        Assert.Equal(AddedByOtherThreadsCountChain[^1], ListedAsAddedByOtherThreads().Count);
        Assert.False(
            AddedByOtherThreadsCountChain.Zip(AddedByOtherThreadsCountChain.Skip(1), (older, newer) => newer > older).Any(rose => rose),
            "The list of files other threads added may only get shorter: " + string.Join(" -> ", AddedByOtherThreadsCountChain));
    }

    [Fact]
    public void OnlyTheNamedFolders_AreFolderExceptions()
    {
        Assert.Equal(
            ShellServiceLists.AllowedExceptionFolders.OrderBy(folder => folder, StringComparer.Ordinal).ToList(),
            ExceptionFolders().OrderBy(folder => folder, StringComparer.Ordinal).ToList());
    }

    [Fact]
    public void TheRecordedCountChain_OnlyGoesDown()
    {
        var rising = RecordedFileCountChain.Zip(RecordedFileCountChain.Skip(1), (older, newer) => newer > older).Any(rose => rose);

        Assert.False(rising, "The list of service files still in the shell may only get shorter: " + string.Join(" -> ", RecordedFileCountChain));
    }

    [Fact]
    public void EveryFileInAnExceptionFolder_IsAlsoOnTheBaseline_SoTheFolderExceptionCoversNothingNew()
    {
        var folders = ExceptionFolders();
        var listed = Listed().ToHashSet(StringComparer.Ordinal);

        var unlisted = Present()
            .Where(file => folders.Any(folder => file.StartsWith(folder, StringComparison.Ordinal)) && !listed.Contains(file))
            .ToList();

        Assert.True(
            unlisted.Count == 0,
            "A folder exception no longer lets a new file in: every file under it must be on shell-services-baseline.txt with its reason. Put new Engine services in the Application module: "
            + string.Join(", ", unlisted));
    }

    [Fact]
    public void EveryListedFile_CarriesItsReasonOnTheLineAboveIt_SoTheListStaysAnAllowListOfWebBoundFiles()
    {
        var lines = ShellServiceLists.BaselineRaw();

        var without = new List<string>();
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index].Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var above = index == 0 ? string.Empty : lines[index - 1].Trim();
            if (!above.StartsWith("# Reason: ", StringComparison.Ordinal) || above.Length < "# Reason: ".Length + 8)
            {
                without.Add(line);
            }
        }

        Assert.True(
            without.Count == 0,
            "Each file in shell-services-baseline.txt needs a line directly above it that starts with '# Reason: ' and says why it cannot live in the Application module: "
            + string.Join(", ", without));
    }

    [Fact]
    public void TheList_IsKeptInOrder_SoTwoChangesDoNotFightOverItsLayout()
    {
        var listed = Listed();

        Assert.Equal(listed.OrderBy(line => line, StringComparer.Ordinal).ToList(), listed);
    }

    private static List<string> Present() => SourceTree.CsFiles(SourceTree.ShellServices).Select(file => file.Relative).ToList();

    private static List<string> ListedAsAddedByOtherThreads() => ShellServiceLists.AddedByOtherThreads();

    private static List<string> ExceptionFolders() => ShellServiceLists.ExceptionFolders();

    private static List<string> Listed() => ShellServiceLists.Baseline();
}
