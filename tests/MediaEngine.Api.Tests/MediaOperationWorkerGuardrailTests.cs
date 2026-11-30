using System.Text.RegularExpressions;
using MediaEngine.Api.Services;
using MediaEngine.Api.Services.Libraries;
using MediaEngine.Api.Services.LocalAssets;
using MediaEngine.Api.Services.LocalAssets.Filing;
using MediaEngine.Api.Services.LocalAssets.Ocr;
using MediaEngine.Api.Services.Playback;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Every background worker that takes tasks from the shared task list (<c>media_operations</c>) goes through one worker base, so the
/// loop of claim, work, finish and wait is written once (health pass WP17). A new worker that claims tasks by itself fails here:
/// derive it from <see cref="MediaOperationWorker"/> and give it only its own work.
/// </summary>
public sealed class MediaOperationWorkerGuardrailTests
{
    // The one place allowed to claim from the shared task list outside the data store itself.
    private static readonly string BaseFile = Path.Combine("src", "MediaEngine.Api", "Services", "MediaOperationWorker.cs");

    private static readonly Regex ClaimByName = new(@"\b(?<name>\w+)\s*\.\s*LeaseNextAsync\s*\(", RegexOptions.CultureInvariant);

    private static readonly Regex DeclaredAsTaskList = new(
        @"IMediaOperationRepository\??\s+(?<name>\w+)|(?<name>\w+)\s*=\s*[^;=]*<IMediaOperationRepository>",
        RegexOptions.CultureInvariant);

    public static TheoryData<Type> TheWorkers => new()
    {
        typeof(ScrubPreviewOperationWorker),
        typeof(BookmarkFrameOperationWorker),
        typeof(TextTrackRefreshOperationWorker),
        typeof(DocumentTextReadOperationWorker),
        typeof(DocumentApplyRulesOperationWorker),
        typeof(DocumentOcrOperationWorker),
        typeof(FolderOrganiseJobWorker),
        typeof(PeopleEnrichmentHostedService),
    };

    [Theory]
    [MemberData(nameof(TheWorkers))]
    public void AWorkerOverTheSharedTaskList_DerivesFromTheSharedWorkerBase(Type worker)
    {
        Assert.True(typeof(MediaOperationWorker).IsAssignableFrom(worker), $"{worker.Name} must derive from {nameof(MediaOperationWorker)}.");
    }

    [Fact]
    public void NoFileClaimsFromTheSharedTaskList_ExceptTheWorkerBaseAndTheDataStore()
    {
        var root = FindRepoRoot();
        var offenders = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !IsBuildOutput(file))
            .Where(file => !IsAllowed(root, file))
            .Where(file => ClaimsFromTheTaskList(File.ReadAllText(file)))
            .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
            .ToList();

        Assert.True(
            offenders.Count == 0,
            "These files claim tasks from the shared task list without the shared worker base (derive from MediaOperationWorker and "
            + "supply only the worker's own work): " + string.Join(", ", offenders));
    }

    [Fact]
    public void EveryWorkerThatClaimsMoreThanOneTaskAtOnce_KeepsTheRestOfItsBatchAlive()
    {
        var root = FindRepoRoot();
        var claimsABatch = new Regex(@"new\s+OperationClaim\s*\(.*?BatchSize:\s*(?<size>\d+)", RegexOptions.Singleline | RegexOptions.CultureInvariant);
        var offenders = Directory.EnumerateFiles(Path.Combine(root, "src", "MediaEngine.Api"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !IsBuildOutput(file))
            .Select(file => (File: file, Source: File.ReadAllText(file)))
            .Where(entry => claimsABatch.Matches(entry.Source).Any(match => int.Parse(match.Groups["size"].Value) > 1))
            .Where(entry => !entry.Source.Contains("WorkBatchAsync(", StringComparison.Ordinal)
                && !entry.Source.Contains("ClaimAndWorkBatchAsync(", StringComparison.Ordinal))
            .Select(entry => Path.GetRelativePath(root, entry.File).Replace('\\', '/'))
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void TheWorkerBase_IsTheOnlyPlaceThatClaims_AndKeepsTheRestOfABatchAlive()
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), BaseFile));

        Assert.True(ClaimsFromTheTaskList(source));
        Assert.Contains(nameof(LeasedBatchRunner), source, StringComparison.Ordinal);
    }

    [Fact]
    public void TheScan_FlagsAWorkerThatClaimsFromAFieldHoldingTheTaskList()
    {
        const string worker = """
            public sealed class SneakyWorker : BackgroundService
            {
                private readonly IMediaOperationRepository _operations;
                protected override async Task ExecuteAsync(CancellationToken ct) => await _operations.LeaseNextAsync("me", [], 1, TimeSpan.Zero, ct);
            }
            """;

        Assert.True(ClaimsFromTheTaskList(worker));
    }

    [Fact]
    public void TheScan_FlagsAWorkerThatClaimsFromARepositoryTakenFromAScope()
    {
        const string worker = """
            var repository = scope.ServiceProvider.GetRequiredService<IMediaOperationRepository>();
            var jobs = await repository.LeaseNextAsync("me", [], 1, TimeSpan.Zero, ct);
            """;

        Assert.True(ClaimsFromTheTaskList(worker));
    }

    [Fact]
    public void TheScan_FlagsADerivedWorkerThatClaimsThroughTheBaseProperty()
    {
        Assert.True(ClaimsFromTheTaskList("var jobs = await Operations.LeaseNextAsync(\"me\", [], 1, TimeSpan.Zero, ct);"));
    }

    [Fact]
    public void TheScan_LeavesTheIdentityPipelineAlone()
    {
        const string stage = """
            private readonly IMediaOperationRepository _operations;
            private readonly IIdentityJobRepository _jobRepo;
            var leased = await _jobRepo.LeaseNextAsync("me", [IdentityJobState.Queued], 1, TimeSpan.Zero, ct);
            """;

        Assert.False(ClaimsFromTheTaskList(stage));
    }

    private static bool ClaimsFromTheTaskList(string source)
    {
        var taskLists = DeclaredAsTaskList.Matches(source).Select(match => match.Groups["name"].Value).Append("Operations").ToHashSet(StringComparer.Ordinal);
        return ClaimByName.Matches(source).Any(match => taskLists.Contains(match.Groups["name"].Value));
    }

    private static bool IsBuildOutput(string file)
    {
        var parts = file.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Contains("obj") || parts.Contains("bin");
    }

    private static bool IsAllowed(string root, string file)
    {
        var relative = Path.GetRelativePath(root, file);
        return string.Equals(relative, BaseFile, StringComparison.Ordinal)
            || relative.StartsWith(Path.Combine("src", "MediaEngine.Storage") + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || relative.StartsWith(Path.Combine("src", "MediaEngine.Domain") + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MediaEngine.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Could not locate repository root.");
    }
}
