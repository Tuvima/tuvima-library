using Dapper;
using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain.Enums;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Tests.Helpers;
using MediaEngine.Processors.Models;

namespace MediaEngine.Ingestion.Tests;

// Health pass WP20 part 1: pins of what the ingestion engine does, written on the engine before it was split into stage parts.
// They drive the engine only through its public surface and its stored results, so they hold the same before and after the split.
public sealed partial class DurablePipelineTests
{
    // Pinned from the unsplit engine; a split must produce the same text.
    private static readonly string[] PinnedStepsOfAnIngestedBook =
    [
        "IngestionStarted",
        "IngestionItemProgress:detected:0:5:False",
        "IngestionItemProgress:hashing:1:15:False",
        "IngestionItemProgress:processed:2:35:False",
        "IngestionItemProgress:scored:3:55:False",
        "IngestionItemProgress:registered:4:70:False",
        "IngestionCompleted",
        "IngestionItemProgress:queued_identity:5:80:False",
    ];
    private static readonly string[] PinnedLogRowsOfAnIngestedBook = ["queued_identity:Books"];
    private static readonly string[] PinnedActivityOfAnIngestedBook =
    [
        "ServerStarted",
        "FileHashed",
        "FileProcessed",
        "FileDetected",
        "MetadataExtracted",
        "ConfidenceScored",
        "FileScored",
        "EntityChainCreated",
        "HydrationEnqueued",
        "FileIngested",
        "ServerStopped",
    ];
    private const string PinnedOperationOfAnIngestedBook = "succeeded:completed";
    private static readonly string[] PinnedLogRowsOfAMissingFile = ["missing"];
    private const string PinnedOperationOfAMissingFile = "no_result:no_result";
    private static readonly string[] PinnedStepsOfAMissingFile = ["IngestionItemProgress"];
    private static readonly string[] PinnedLogRowsOfAFailedFile = ["hashing", "failed"];
    private const string PinnedOperationOfAFailedFile = "failed_terminal:failed";

    [Fact]
    public async Task Pin_ABookIngested_AnnouncesItsStepsInOrder()
    {
        var filePath = CreateWatchFile("Foundation.epub");
        _processors.SetNextResult(new ProcessorResult
        {
            FilePath = filePath,
            DetectedType = MediaType.Books,
            Claims =
            [
                new ExtractedClaim { Key = "title", Value = "Foundation", Confidence = 0.95 },
                new ExtractedClaim { Key = "author", Value = "Isaac Asimov", Confidence = 0.90 },
            ],
        });

        await RunPipelineAsync();

        var announced = _publisher.Published
            .Where(item => item.Payload is IngestionStartedEvent or IngestionItemProgressEvent or IngestionCompletedEvent or IngestionFailedEvent)
            .Select(item => item.Payload switch
            {
                IngestionItemProgressEvent progress => $"{item.EventName}:{progress.Stage}:{progress.StageOrder}:{progress.ProgressPercent}:{progress.IsTerminal}",
                _ => item.EventName,
            })
            .ToList();

        Assert.Equal(PinnedStepsOfAnIngestedBook, announced);
    }

    [Fact]
    public async Task Pin_ABookIngested_LeavesTheSameLogRowActivityAndOperationHistory()
    {
        var filePath = CreateWatchFile("Foundation.epub");
        _processors.SetNextResult(new ProcessorResult
        {
            FilePath = filePath,
            DetectedType = MediaType.Books,
            Claims = [new ExtractedClaim { Key = "title", Value = "Foundation", Confidence = 0.95 }],
        });

        await RunPipelineAsync();

        using var connection = _dbFactory.Connection.CreateConnection();
        var logRows = connection.Query<(string Status, string? MediaType)>(
            "SELECT status, media_type FROM ingestion_log ORDER BY created_at, id;").ToList();
        var activity = connection.Query<string>(
            "SELECT action_type FROM system_activity ORDER BY id;").ToList();
        var operation = await _operationRepo.GetLatestBySourcePathAsync(filePath);

        Assert.Equal(PinnedLogRowsOfAnIngestedBook, logRows.Select(row => $"{row.Status}:{row.MediaType}").ToList());
        Assert.Equal(PinnedActivityOfAnIngestedBook, activity);
        Assert.NotNull(operation);
        Assert.Equal(PinnedOperationOfAnIngestedBook, $"{operation!.Status}:{operation.Stage}");
    }

    [Fact]
    public async Task Pin_AFileThatIsGoneBeforeItsTurn_IsClosedAsMissingAndNothingIsRegistered()
    {
        var path = Path.Combine(_watchDir, "Gone Before Its Turn.epub");
        using var debounce = new DebounceQueue(new DebounceOptions());
        using var engine = CreateEngine(debounce, CreateDeletionOptions());

        await InvokeProcessCandidateAsync(engine, path);

        using var connection = _dbFactory.Connection.CreateConnection();
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM media_assets;"));
        Assert.Equal(PinnedLogRowsOfAMissingFile, connection.Query<string>("SELECT status FROM ingestion_log ORDER BY created_at, id;").ToList());
        var operation = await _operationRepo.GetLatestBySourcePathAsync(path);
        Assert.NotNull(operation);
        Assert.Equal(PinnedOperationOfAMissingFile, $"{operation!.Status}:{operation.Stage}");
        Assert.Equal(PinnedStepsOfAMissingFile, _publisher.Published
            .Where(item => item.Payload is IngestionStartedEvent or IngestionItemProgressEvent or IngestionCompletedEvent or IngestionFailedEvent)
            .Select(item => item.EventName)
            .ToList());
    }

    [Fact]
    public async Task Pin_AStepThatThrows_IsRecordedAsAFailedFileWithAPlainActivityLine()
    {
        var filePath = CreateWatchFile("Explodes.epub");
        _processors.ThrowNext = new InvalidOperationException("The reader fell over.");

        await RunPipelineAsync();

        using var connection = _dbFactory.Connection.CreateConnection();
        Assert.Equal(PinnedLogRowsOfAFailedFile, connection.Query<string>("SELECT status FROM ingestion_log ORDER BY created_at, id;").ToList());
        var failed = Assert.Single(_publisher.Published, item => item.Payload is IngestionFailedEvent);
        var payload = Assert.IsType<IngestionFailedEvent>(failed.Payload);
        Assert.Equal(filePath, payload.FilePath);
        Assert.Equal("Ingestion failed while processing Explodes.epub: The reader fell over.", payload.Reason);
        Assert.Equal(
            "Something went wrong while reading this file. The technical log has the details.",
            connection.ExecuteScalar<string>("SELECT detail FROM system_activity WHERE action_type = 'MediaFailed';"));
        var operation = await _operationRepo.GetLatestBySourcePathAsync(filePath);
        Assert.NotNull(operation);
        Assert.Equal(PinnedOperationOfAFailedFile, $"{operation!.Status}:{operation.Stage}");
    }

    [Fact]
    public async Task Pin_APausedAndResumedWatcher_StopsAndRestartsTheFileWatcherInThatOrder()
    {
        var watcher = new CountingWatcher();
        using var debounce = new DebounceQueue(new DebounceOptions());
        using var engine = CreateEngine(debounce, CreateDeletionOptions(), watcher: watcher);
        var ingestion = (Contracts.IIngestionEngine)engine;

        await ingestion.PauseWatcherAsync();
        await ingestion.ResumeWatcherAsync();

        Assert.Equal(["stop", "start"], watcher.Calls);
    }

    private sealed class CountingWatcher : Contracts.IFileWatcher
    {
        public List<string> Calls { get; } = [];

        public event EventHandler<FileEvent>? FileDetected { add { } remove { } }

        public event EventHandler<FileWatcherErrorEvent>? WatcherError { add { } remove { } }

        public long EventCount => 0;

        public DateTimeOffset? LastEventAt => null;

        public long ErrorCount => 0;

        public DateTimeOffset? LastErrorAt => null;

        public string? LastErrorKind => null;

        public string? LastErrorMessage => null;

        public bool IsRunning => false;

        public IReadOnlyList<string> WatchedPaths => [];

        public void AddDirectory(string path, bool includeSubdirectories = true) { }

        public bool RemoveDirectory(string path) => false;

        public bool? GetIncludeSubdirectories(string path) => null;

        public void Start() => Calls.Add("start");

        public void Stop() => Calls.Add("stop");

        public void UpdateDirectory(string path, bool includeSubdirectories = true) { }

        public void Dispose() { }
    }
}
