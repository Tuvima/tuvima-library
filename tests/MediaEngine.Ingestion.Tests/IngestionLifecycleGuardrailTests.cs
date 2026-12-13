namespace MediaEngine.Ingestion.Tests;

public sealed class IngestionLifecycleGuardrailTests
{
    [Fact]
    public void IngestionEngine_ReusesTrackedOperationsBeforeQueueingFiles()
    {
        var source = ReadIngestionEngineSource();
        var contract = ReadRepoSource(@"src/MediaEngine.Domain/Contracts/IMediaOperationRepository.cs");
        var watcher = ReadRepoSource(@"src/MediaEngine.Ingestion/FileWatcher.cs");

        Assert.Contains("GetByIdempotencyKeyAsync", contract, StringComparison.Ordinal);
        Assert.Contains("GetActiveBySourcePathAsync", contract, StringComparison.Ordinal);
        Assert.Contains("DecideIntakeAsync", source, StringComparison.Ordinal);
        Assert.Contains("RequeueTrackedIngestionOperationAsync", source, StringComparison.Ordinal);
        Assert.Contains("if (Directory.Exists(normalizedPath))", source, StringComparison.Ordinal);
        Assert.Contains("string.IsNullOrWhiteSpace(extension)", source, StringComparison.Ordinal);
        Assert.Contains("!File.Exists(normalizedPath)", source, StringComparison.Ordinal);
        foreach (var file in new[] { "FolderScanner", "IngestionEventIntake" })
        {
            var intake = ReadRepoSource($"src/MediaEngine.Ingestion/Pipeline/Parts/{file}.cs");
            var decision = intake.IndexOf("_ops.DecideIntakeAsync(", StringComparison.Ordinal);
            var resume = intake.IndexOf("_ops.RequeueTrackedIngestionOperationAsync(", StringComparison.Ordinal);
            var ensure = intake.IndexOf("_ops.EnsureIngestionOperationAsync(evt,", StringComparison.Ordinal);
            var queue = intake.IndexOf("_debounce.EnqueueBoundedAsync(evt,", StringComparison.Ordinal);
            Assert.True(decision >= 0 && resume > decision && ensure > resume && queue > ensure,
                $"{file} must decide and restore durable work before submitting each file.");
        }
        Assert.DoesNotContain("FilesTotal", source, StringComparison.Ordinal);
        Assert.DoesNotContain("_ = EnsureIngestionOperationAsync(normalizedEvent, MediaOperationStage.Discovered, CancellationToken.None);", source, StringComparison.Ordinal);
        Assert.DoesNotContain("NotifyFilters.DirectoryName", watcher, StringComparison.Ordinal);
    }

    private static string ReadRepoSource(
        string relativePath,
        [System.Runtime.CompilerServices.CallerFilePath] string sourceFile = "")
    {
        var directory = !string.IsNullOrWhiteSpace(sourceFile)
            ? new DirectoryInfo(Path.GetDirectoryName(sourceFile)!)
            : new DirectoryInfo(Directory.GetCurrentDirectory());

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MediaEngine.slnx")))
        {
            directory = directory.Parent;
        }

        if (directory is null)
        {
            directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MediaEngine.slnx")))
            {
                directory = directory.Parent;
            }
        }

        var root = directory?.FullName ?? throw new DirectoryNotFoundException("Could not find repository root.");
        return File.ReadAllText(Path.Combine(root, relativePath));
    }

    private static string ReadIngestionEngineSource()
    {
        var enginePath = FindRepoFile(@"src/MediaEngine.Ingestion/IngestionEngine.cs");
        return string.Join(
            Environment.NewLine,
            Directory.EnumerateFiles(
                    Path.GetDirectoryName(enginePath)!,
                    "IngestionEngine*.cs",
                    SearchOption.TopDirectoryOnly)
                .Concat(Directory.EnumerateFiles(
                    Path.Combine(Path.GetDirectoryName(enginePath)!, "Pipeline"),
                    "*.cs",
                    SearchOption.AllDirectories))
                .OrderBy(file => file, StringComparer.Ordinal)
                .Select(File.ReadAllText));
    }

    private static string FindRepoFile(
        string relativePath,
        [System.Runtime.CompilerServices.CallerFilePath] string sourceFile = "")
    {
        var directory = new DirectoryInfo(Path.GetDirectoryName(sourceFile)!);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MediaEngine.slnx")))
        {
            directory = directory.Parent;
        }

        var root = directory?.FullName ?? throw new DirectoryNotFoundException("Could not find repository root.");
        return Path.Combine(root, relativePath);
    }
}
