using System.Text.RegularExpressions;
using MediaEngine.Api.Services;
using MediaEngine.Application.Enrichment;
using MediaEngine.Application.Libraries;
using MediaEngine.Application.LocalAssets;
using MediaEngine.Application.LocalAssets.Filing;
using MediaEngine.Application.LocalAssets.Ocr;
using MediaEngine.Application.Pipeline;
using MediaEngine.Application.Playback;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Every background worker that takes tasks from the shared task list (<c>media_operations</c>) goes through one worker base, so the
/// loop of claim, work, finish and wait is written once (health pass WP17). A new worker that claims tasks by itself fails here:
/// derive it from <see cref="MediaOperationWorker"/> and give it only its own work.
/// </summary>
public sealed class MediaOperationWorkerGuardrailTests
{
    // The one place allowed to claim from the shared task list outside the data store itself.
    private static readonly string BaseFile = Path.Combine("src", "MediaEngine.Application", "Pipeline", "MediaOperationWorker.cs");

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

    // The one worker that claims several tasks at once without keeping the rest of its batch alive. Existing behavior, kept unchanged
    // by WP17 (a move changes no behavior, spec D9); follow-up: keep its batch alive, then delete this entry (a test fails while the
    // entry is stale).
    private static readonly Dictionary<string, string> BatchKeepAliveExceptions = new(StringComparer.Ordinal)
    {
        ["src/MediaEngine.Application/Enrichment/PeopleEnrichmentHostedService.cs"] =
            "existing behavior, kept unchanged by WP17; follow-up",
    };

    [Fact]
    public void EveryWorkerThatClaimsMoreThanOneTaskAtOnce_KeepsTheRestOfItsBatchAlive()
    {
        var offenders = ApiSources().Where(entry => BreaksBatchKeepAlive(entry.Source))
            .Select(entry => entry.Path)
            .Where(path => !BatchKeepAliveExceptions.ContainsKey(path))
            .ToList();

        Assert.True(
            offenders.Count == 0,
            "These files claim more than one task at once without keeping the batch alive through the base's WorkBatchAsync or "
            + "ClaimAndWorkBatchAsync: " + string.Join(", ", offenders));
    }

    [Fact]
    public void EveryNamedException_StillBreaksTheRule_SoAFixedWorkerLosesItsEntry()
    {
        var sources = ApiSources().ToDictionary(entry => entry.Path, entry => entry.Source, StringComparer.Ordinal);

        Assert.All(BatchKeepAliveExceptions.Keys, path => Assert.True(
            sources.TryGetValue(path, out var source) && BreaksBatchKeepAlive(source),
            $"{path} no longer breaks the rule; remove its entry."));
    }

    [Theory]
    [InlineData("src/MediaEngine.Application/Enrichment/TextTrackRefreshOperationWorker.cs", 4)]
    [InlineData("src/MediaEngine.Application/LocalAssets/DocumentTextReadOperationWorker.cs", 4)]
    [InlineData("src/MediaEngine.Application/LocalAssets/Filing/DocumentApplyRulesOperationWorker.cs", 8)]
    [InlineData("src/MediaEngine.Application/Enrichment/PeopleEnrichmentHostedService.cs", 3)]
    public void TheScan_SeesTheBatchSizeOfEachRealWorkerThatClaimsSeveralTasks(string path, int expected)
    {
        var source = ApiSources().Single(entry => entry.Path == path).Source;

        var sizes = ClaimBatchSizes(source).ToArray();

        Assert.NotEmpty(sizes);
        Assert.All(sizes, size => Assert.Equal(expected, size));
    }

    [Fact]
    public void TheScan_FlagsABatchClaimWrittenWithNamedArguments()
    {
        Assert.True(BreaksBatchKeepAlive("var c = new OperationClaim(\"o\", [\"t\"], BatchSize: 4, Lease: TimeSpan.Zero);"));
    }

    [Fact]
    public void TheScan_FlagsABatchClaimWrittenPositionally()
    {
        Assert.True(BreaksBatchKeepAlive("var c = new OperationClaim(OperationClaim.OwnerFor(\"x\"), [\"a\", \"b\"], 5, TimeSpan.Zero);"));
    }

    [Fact]
    public void TheScan_FlagsATargetTypedBatchClaim()
    {
        Assert.True(BreaksBatchKeepAlive("private static readonly OperationClaim Claim = new(\"o\", [\"t\"], BatchSize: 8, Lease: TimeSpan.Zero);"));
    }

    [Fact]
    public void TheScan_FlagsABatchClaimWhoseSizeIsANamedConstant()
    {
        Assert.True(BreaksBatchKeepAlive("const int Few = 3; OperationClaim c = new(\"o\", [\"t\"], Few, TimeSpan.Zero);"));
    }

    [Fact]
    public void TheScan_FlagsABatchClaimWhoseSizeItCannotRead()
    {
        Assert.True(BreaksBatchKeepAlive("OperationClaim c = new(\"o\", [\"t\"], Settings.Size, TimeSpan.Zero);"));
    }

    [Fact]
    public void TheScan_LeavesAClaimOfOneTaskAlone()
    {
        Assert.False(BreaksBatchKeepAlive("OperationClaim c = new(\"o\", [\"t\"], BatchSize: 1, Lease: TimeSpan.Zero);"));
        Assert.False(BreaksBatchKeepAlive("var c = new OperationClaim(\"o\", [\"t\"], 1, TimeSpan.Zero);"));
    }

    [Theory]
    [InlineData("await WorkBatchAsync(c, leased, work, ct);")]
    [InlineData("await ClaimAndWorkBatchAsync(c, work, ct);")]
    public void TheScan_AcceptsABatchClaimThatKeepsTheBatchAliveThroughTheBase(string call)
    {
        Assert.False(BreaksBatchKeepAlive("OperationClaim c = new(\"o\", [\"t\"], BatchSize: 4, Lease: TimeSpan.Zero);\n" + call));
    }

    private static IEnumerable<(string Path, string Source)> ApiSources()
    {
        var root = FindRepoRoot();
        return new[] { "MediaEngine.Api", "MediaEngine.Application" }
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(root, "src", project), "*.cs", SearchOption.AllDirectories))
            .Where(file => !IsBuildOutput(file))
            .Select(file => (Path.GetRelativePath(root, file).Replace('\\', '/'), File.ReadAllText(file)));
    }

    private static bool BreaksBatchKeepAlive(string source) =>
        ClaimBatchSizes(source).Any(size => size > 1)
        && !source.Contains("WorkBatchAsync(", StringComparison.Ordinal)
        && !source.Contains("ClaimAndWorkBatchAsync(", StringComparison.Ordinal);

    // Every OperationClaim built in the source (with "new OperationClaim(" or a target-typed "OperationClaim x = new(") and its batch
    // size: the named BatchSize argument or the third one, as a number or a constant declared in the same file. A size that cannot be
    // read counts as more than one, so the rule errs on the side of asking for the keep-alive.
    private static IEnumerable<int> ClaimBatchSizes(string source)
    {
        foreach (Match start in Regex.Matches(
                     source, @"new\s+OperationClaim\s*\(|\bOperationClaim\s+\w+\s*=\s*new\s*\(", RegexOptions.CultureInvariant))
        {
            var arguments = SplitArguments(source, start.Index + start.Length);
            var text = arguments.FirstOrDefault(argument => argument.TrimStart().StartsWith("BatchSize:", StringComparison.Ordinal))?.Split(':', 2)[1]
                ?? (arguments.Count > 2 ? arguments[2] : null);
            yield return ResolveInt(source, text?.Trim());
        }
    }

    private static int ResolveInt(string source, string? text)
    {
        if (text is not null && int.TryParse(text, out var literal))
        {
            return literal;
        }

        if (text is not null && Regex.Match(source, @"const\s+int\s+" + Regex.Escape(text) + @"\s*=\s*(?<n>\d+)\s*;") is { Success: true } constant)
        {
            return int.Parse(constant.Groups["n"].Value);
        }

        return int.MaxValue;
    }

    private static List<string> SplitArguments(string source, int from)
    {
        var arguments = new List<string>();
        var depth = 0;
        var begin = from;
        for (var index = from; index < source.Length; index++)
        {
            var character = source[index];
            if (character == '"')
            {
                index = source.IndexOf('"', index + 1);
                if (index < 0)
                {
                    break;
                }

                continue;
            }

            if (character is '(' or '[' or '{')
            {
                depth++;
            }
            else if (character is ')' or ']' or '}')
            {
                if (depth == 0)
                {
                    arguments.Add(source[begin..index]);
                    return arguments;
                }

                depth--;
            }
            else if (character == ',' && depth == 0)
            {
                arguments.Add(source[begin..index]);
                begin = index + 1;
            }
        }

        return arguments;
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

    // A text scan, so it reads one file at a time: a claim made through a chained call (for example a getter's result) or through a
    // task list held under a name declared in another file is not seen.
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
