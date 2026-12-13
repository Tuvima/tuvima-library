namespace MediaEngine.Ingestion.Tests;

public sealed class IngestionPipelineCharacterizationTests
{
    [Fact]
    public void Restart_RepairsMissingIdentityWithoutChangingSourceOrBypassingLocalPolicy()
    {
        var source = ReadRepoSource(@"src/MediaEngine.Ingestion/Pipeline/Stages/HashDedupeStage.cs");
        var recovery = Find(source, "var missingIdentityJob = !context.BypassesExternalIdentity");
        var refresh = Find(source, "if (contentChanged || missingIdentityJob)", recovery);
        var fail = Find(source, "if (!metadataRefreshed)", refresh);
        var retry = Find(source, "await _retries.RetryRefreshAsync(context, reason, ct)", fail);
        var stop = Find(source, "return;", retry);
        Assert.True(stop < Find(source, "UpdateContentHashAsync", refresh));
        var completion = Find(source, "CompleteOperationAsync(durableOperation, summary, ct)", fail);
        Assert.True(recovery < refresh && refresh < fail && fail < completion);
        Assert.Contains("queueIdentityRefresh: !context.BypassesExternalIdentity", source);
    }

    [Fact]
    public void CandidatePipeline_HoldsHashLockAcrossEveryMutatingStage()
    {
        var source = ReadIngestionEngineSources();
        var stageOrder = Find(source, "new DelegateIngestionStage(\"settle/detect\"");
        var hashStage = Find(source, "new DelegateIngestionStage(\"hash/dedupe\"", stageOrder);
        var processStage = Find(source, "new DelegateIngestionStage(\"process\"", hashStage);
        var scoreStage = Find(source, "new DelegateIngestionStage(\"score/identify\"", processStage);
        var organizeStage = Find(source, "new DelegateIngestionStage(\"organize\"", scoreStage);
        var writeBackStage = Find(source, "new DelegateIngestionStage(\"write-back\"", organizeStage);
        var identityStage = Find(source, "new DelegateIngestionStage(\"identity-job creation\"", writeBackStage);

        Assert.True(stageOrder < hashStage);
        Assert.True(hashStage < processStage);
        Assert.True(processStage < scoreStage);
        Assert.True(scoreStage < organizeStage);
        Assert.True(organizeStage < writeBackStage);
        Assert.True(writeBackStage < identityStage);
        Assert.Contains("context.HashLock = await _concurrencyGuard.AcquireHashLockAsync", source, StringComparison.Ordinal);
        Assert.Contains("context.HashLock?.Dispose()", source, StringComparison.Ordinal);
    }

    [Fact]
    public void CandidatePipeline_DefersOrganizationUntilRetailIdentityWork()
    {
        var source = ReadRepoSource(@"src/MediaEngine.Ingestion/Pipeline/Stages/OrganizeStage.cs");
        var pipelineStart = Find(source, "internal async Task RunOrganizeStageAsync");
        var pipeline = source[pipelineStart..];

        Assert.Contains(
            "AutoOrganizeService moves them directly to the library after Stage 1 retail match.",
            pipeline,
            StringComparison.Ordinal);
        Assert.Contains("_gate.Evaluate(", pipeline, StringComparison.Ordinal);
        Assert.DoesNotContain("_organizer.Organize", pipeline, StringComparison.Ordinal);
        Assert.DoesNotContain("_organizer.Execute", pipeline, StringComparison.Ordinal);
    }

    [Fact]
    public void CandidatePipeline_CreatesReviewBeforeIdentityJob()
    {
        var source = ReadRepoSource(@"src/MediaEngine.Ingestion/Pipeline/Stages/OrganizeStage.cs")
            + Environment.NewLine
            + ReadRepoSource(@"src/MediaEngine.Ingestion/Pipeline/Stages/IdentityJobStage.cs");
        var gate = Find(source, "_gate.Evaluate(");
        var review = Find(source, "CreateIngestionReviewItemAsync(", gate);
        var identityJob = Find(source, "_identityJobRepo.CreateAsync", review);

        Assert.True(gate < review);
        Assert.True(review < identityJob);
    }

    [Fact]
    public void CandidatePipeline_PreservesIdentityJobWhenWriteBackFails()
    {
        var source = ReadRepoSource(@"src/MediaEngine.Ingestion/Pipeline/Stages/WriteBackStage.cs")
            + Environment.NewLine
            + ReadRepoSource(@"src/MediaEngine.Ingestion/Pipeline/Stages/IdentityJobStage.cs");
        var deferredFailure = Find(source, "context.DeferredWriteBackFailure = ex;");
        var identityJob = Find(source, "_identityJobRepo.CreateAsync", deferredFailure);
        var rethrow = Find(source, ".Capture(context.DeferredWriteBackFailure)", identityJob);

        Assert.True(deferredFailure < identityJob);
        Assert.True(identityJob < rethrow);
    }

    [Fact]
    public void IngestionEngine_FacadeAndImplementationFilesStayWithinSizeRatchets()
    {
        var mainPath = FindRepoFile(@"src/MediaEngine.Ingestion/IngestionEngine.cs");
        Assert.True(
            File.ReadLines(mainPath).Count() < 500,
            "IngestionEngine.cs must remain a small public facade.");

        var engineFolder = Path.GetDirectoryName(mainPath)!;
        var oversized = Directory
            .EnumerateFiles(engineFolder, "IngestionEngine*.cs", SearchOption.TopDirectoryOnly)
            .Concat(Directory.EnumerateFiles(Path.Combine(engineFolder, "Pipeline"), "*.cs", SearchOption.AllDirectories))
            .Select(path => new { Path = path, Lines = File.ReadLines(path).Count() })
            .Where(file => file.Lines > 1500)
            .Select(file => $"{Path.GetFileName(file.Path)}: {file.Lines}")
            .ToList();

        Assert.Empty(oversized);
    }

    private static string ReadIngestionEngineSources()
    {
        // The step list and the hash lock's release are in the candidate pipeline; the lock is taken in the hash/dedupe step.
        return ReadRepoSource(@"src/MediaEngine.Ingestion/IngestionEngine.cs")
            + Environment.NewLine
            + ReadRepoSource(@"src/MediaEngine.Ingestion/Pipeline/Parts/IngestionCandidatePipeline.cs")
            + Environment.NewLine
            + ReadRepoSource(@"src/MediaEngine.Ingestion/Pipeline/Stages/HashDedupeStage.cs");
    }

    private static int Find(string source, string value, int start = 0)
    {
        var index = source.IndexOf(value, start, StringComparison.Ordinal);
        Assert.True(index >= 0, $"Expected source to contain '{value}'.");
        return index;
    }

    private static string ReadRepoSource(
        string relativePath,
        [System.Runtime.CompilerServices.CallerFilePath] string sourceFile = "")
    {
        var directory = new DirectoryInfo(Path.GetDirectoryName(sourceFile)!);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MediaEngine.slnx")))
        {
            directory = directory.Parent;
        }

        var root = directory?.FullName ?? throw new DirectoryNotFoundException("Could not find repository root.");
        return File.ReadAllText(Path.Combine(root, relativePath));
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
