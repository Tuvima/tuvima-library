namespace MediaEngine.Ingestion.Tests;

public sealed class IngestionEngineReliabilityGuardrailTests
{
    [Fact]
    public void IngestionEngine_UsesInjectedScoringConfiguration()
    {
        var source = ReadIngestionEngineSource();

        Assert.DoesNotContain("new ScoringConfiguration()", source, StringComparison.Ordinal);
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(
            source, @"Configuration\s*=\s*_scoringConfig").Count);
    }

    [Fact]
    public void IngestionEngine_PollingUsesEveryConfiguredLibraryScanTarget()
    {
        var source = ReadIngestionEngineSource();
        var pollStart = source.IndexOf("internal async Task PollWatchDirectoryAsync", StringComparison.Ordinal);
        var pollEnd = source.IndexOf("// Re-organize already-ingested files", pollStart, StringComparison.Ordinal);
        Assert.True(pollStart >= 0 && pollEnd > pollStart);

        var pollSource = source[pollStart..pollEnd];
        Assert.Contains("GetConfiguredScanTargets()", pollSource, StringComparison.Ordinal);
        Assert.Contains("foreach (var target in scanTargets)", pollSource, StringComparison.Ordinal);
        Assert.Contains("target.IncludeSubdirectories", pollSource, StringComparison.Ordinal);
        Assert.DoesNotContain("Directory.EnumerateFiles(\r\n                             _options.WatchDirectory", pollSource, StringComparison.Ordinal);
    }

    [Fact]
    public void IngestionEngine_FswBufferFlushIsTaskBasedAndFingerprintAware()
    {
        var source = ReadIngestionEngineSource();

        Assert.DoesNotContain("async void FlushFswBuffer", source, StringComparison.Ordinal);
        Assert.DoesNotContain("GetAwaiter().GetResult()", source, StringComparison.Ordinal);
        Assert.Contains("internal async Task FlushFswBufferAsync", source, StringComparison.Ordinal);
        Assert.Contains("PauseWatcherAsync", source, StringComparison.Ordinal);
        Assert.Contains("_queuedFingerprints", source, StringComparison.Ordinal);
        Assert.Contains("_activePaths", source, StringComparison.Ordinal);
        Assert.DoesNotContain("_enqueuedPaths", source, StringComparison.Ordinal);
    }

    [Fact]
    public void IngestionEngine_UsesHashCacheAndRetryableLockProbeFailures()
    {
        var source = ReadIngestionEngineSource();

        Assert.Contains("ComputeHashWithCacheAsync", source, StringComparison.Ordinal);
        Assert.Contains("_hashStageDependencies.FileHashCache.TryGetAsync", source, StringComparison.Ordinal);
        Assert.Contains("_hashStageDependencies.FileHashCache.UpsertAsync", source, StringComparison.Ordinal);
        Assert.Contains("MarkRetryableOperationAsync", source, StringComparison.Ordinal);
        Assert.Contains("MarkInterruptedOperationAsync", source, StringComparison.Ordinal);
        Assert.DoesNotContain("await NoResultOperationAsync(durableOperation, candidate.FailureReason", source, StringComparison.Ordinal);
    }

    private static string ReadIngestionEngineSource()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..",
            "..",
            "..",
            "..",
            "..",
            "src",
            "MediaEngine.Ingestion",
            "IngestionEngine.cs"));

        return string.Join(
            Environment.NewLine,
            Directory.EnumerateFiles(
                    Path.GetDirectoryName(path)!,
                    "IngestionEngine*.cs",
                    SearchOption.TopDirectoryOnly)
                .Concat(Directory.EnumerateFiles(
                    Path.Combine(Path.GetDirectoryName(path)!, "Pipeline"),
                    "*.cs",
                    SearchOption.AllDirectories))
                .OrderBy(file => file, StringComparer.Ordinal)
                .Select(File.ReadAllText));
    }

    private static int CountOccurrences(string source, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = source.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }
}
