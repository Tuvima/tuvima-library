using Dapper;
using MediaEngine.Api.Services;
using MediaEngine.Api.Services.FileWrites;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Ingestion;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Organise;
using MediaEngine.Ingestion.Services;
using MediaEngine.Intelligence.Models;
using MediaEngine.Storage;
using MediaEngine.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MediaEngine.Api.Tests;

/// <summary>
/// The disk side of a library move over real temp folders: a library with a Managed folder, an As-is folder and a read-only Managed
/// folder; the real organiser (naming policy, shared mutation policy with the real merge ledger, file mover, companion files and
/// stored path); and the real durable file queue drained by the real dispatcher. Only the tag writer is a spy.
/// </summary>
internal sealed class MoveFileWorld : IDisposable
{
    public MoveFileWorld(DatabaseConnection database, string root)
    {
        Database = database;
        Managed = Directory.CreateDirectory(Path.Combine(root, "managed")).FullName;
        AsIs = Directory.CreateDirectory(Path.Combine(root, "as-is")).FullName;
        ReadOnly = Directory.CreateDirectory(Path.Combine(root, "read-only")).FullName;
        Options = new IngestionOptions
        {
            LibraryFolders = BuildFolders(),
            // The naming templates the Engine ships in config/core.json.
            OrganizationTemplates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["default"] = "{Category}/{Title} ({Year})/{Title}{Ext}",
                ["Audiobooks"] = "Audiobooks/{Author}/{BookTitle} ({Year})/{TrackNumber?} {TrackTitle}{Ext}",
                ["TV"] = "TV/{Series} ({Year})/Season {Season}/{Series} - {EpisodeCode?} - {EpisodeTitle}{Ext}",
                ["Music"] = "Music/{AlbumArtist}/{Album} ({Year})/{TrackNumber?} - {Title}{Ext}",
            },
        };
        MergeLedger = new FolderOrganiseLogRepository(database);
        Activity = new SystemActivityRepository(database);
        HashCache = new FileHashCacheRepository(database);
        Organizer = CreateOrganizer(new FileOrganizer(NullLogger<FileOrganizer>.Instance, HashCache));
        Intents = new MediaFileWriteIntentRepository(database);
        FilingOrganizer = CreateFilingOrganizer();
        WriteBack = new SpyWriteBack();
        Configuration = new ConfigurationDirectoryLoader(Path.Combine(root, "config"));
        Scheduler = CreateScheduler(Organizer);
    }

    public DatabaseConnection Database { get; }
    public string Managed { get; }
    public string AsIs { get; }
    public string ReadOnly { get; }
    public IngestionOptions Options { get; }
    public FolderOrganiseLogRepository MergeLedger { get; }
    public SystemActivityRepository Activity { get; }
    public FileHashCacheRepository HashCache { get; }
    public AutoOrganizeService Organizer { get; }

    /// <summary>
    /// The organiser as the Engine runs it: Library's own filing is recorded on the durable list and waits for the next run, instead of
    /// moving the file at once (Library setup D62).
    /// </summary>
    public AutoOrganizeService FilingOrganizer { get; }
    public MediaFileWriteIntentRepository Intents { get; }
    public SpyWriteBack WriteBack { get; }
    public ConfigurationDirectoryLoader Configuration { get; }
    public FileWriteScheduler Scheduler { get; }

    public void Dispose() => Configuration.Dispose();

    /// <summary>The real scheduler over the real queue, with a tag writer that only records what it is asked to write.</summary>
    public FileWriteScheduler CreateScheduler(IAutoOrganizeService organizer) => new(
        Intents,
        [new SpyMediaAssetWriter(WriteBack)],
        CreateMover(organizer),
        Configuration,
        TimeProvider.System,
        NullLogger<FileWriteScheduler>.Instance);

    /// <summary>The crash-safe mover of the move lane over the given organiser.</summary>
    public LibraryMoveRunner CreateMover(IAutoOrganizeService organizer) => new(
        Intents, organizer, new MediaAssetRepository(Database), new AssetHasher(), Configuration, NullLogger<LibraryMoveRunner>.Instance,
        new LibraryFolderResolver(new StaticMonitor(Options)));

    /// <summary>The real organiser over a file organiser of the test's choosing (one that fails a move, say).</summary>
    public AutoOrganizeService CreateFilingOrganizer(IFilingHold? hold = null) =>
        CreateOrganizer(new FileOrganizer(NullLogger<FileOrganizer>.Instance, HashCache), Intents, hold);

    public AutoOrganizeService CreateOrganizer(IFileOrganizer fileOrganizer, IFilingQueue? filingQueue = null, IFilingHold? filingHold = null) => AutoOrganizeFactory.Create(
        new MediaAssetRepository(Database),
        new CanonicalValueRepository(Database),
        fileOrganizer,
        Activity,
        new ReviewQueueRepository(Database),
        new NoEvents(),
        new OrganizationGate(new ScoringConfiguration()),
        Microsoft.Extensions.Options.Options.Create(Options),
        NullLogger<AutoOrganizeService>.Instance,
        workRepo: new WorkRepository(Database),
        libraryResolver: new LibraryFolderResolver(new StaticMonitor(Options)),
        sourceMutationGate: new SourceMutationPolicyGate(MergeLedger),
        sidecars: new SidecarMover(new SystemOrganiseFileMover(), NullLogger<SidecarMover>.Instance),
        filingQueue: filingQueue,
        filingHold: filingHold);

    /// <summary>Writes a real file (and its folders) and returns its full path.</summary>
    public static string WriteFile(string folder, string relativePath, string content = "audio bytes")
    {
        var path = Path.GetFullPath(Path.Combine(folder, relativePath));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>Lists the file as the original of a folder merge, so the shared policy protects it.</summary>
    public async Task MarkMergeOriginalAsync(string path) =>
        await MergeLedger.UpsertAsync(new FolderOrganiseLogEntry(
            Guid.NewGuid(), Guid.NewGuid(), path, path + ".copy", FolderOrganiseOutcomes.Copied, DateTimeOffset.UtcNow));

    /// <summary>
    /// Does everything waiting on the durable file list: the move lane first (library moves do not wait for the schedule), then one
    /// write run, as Write now would. Returns whether anything was done.
    /// </summary>
    public async Task<bool> DrainQueueAsync(FileWriteScheduler? scheduler = null)
    {
        scheduler ??= Scheduler;
        var moved = await scheduler.RunMoveLaneAsync(CancellationToken.None);
        var written = await scheduler.RunBatchAsync();
        return moved || written;
    }

    public string StoredPath(Guid assetId)
    {
        using var connection = Database.CreateConnection();
        return connection.QuerySingle<string>("SELECT file_path_root FROM media_assets WHERE id = @assetId;", new { assetId });
    }

    public void Execute(string sql, object? args = null)
    {
        using var connection = Database.CreateConnection();
        connection.Execute(sql, args);
    }

    public T Scalar<T>(string sql, object? args = null)
    {
        using var connection = Database.CreateConnection();
        return connection.ExecuteScalar<T>(sql, args)!;
    }

    public long AssetCount()
    {
        using var connection = Database.CreateConnection();
        return connection.ExecuteScalar<long>("SELECT COUNT(*) FROM media_assets;");
    }

    public (string Status, string Trigger, string? Error) Intent(Guid assetId)
    {
        using var connection = Database.CreateConnection();
        return connection.QuerySingle<(string, string, string?)>(
            "SELECT status AS Status, trigger AS Trigger, last_error AS Error FROM media_file_write_intents WHERE asset_id = @assetId;",
            new { assetId });
    }

    public IntentRow Row(Guid assetId)
    {
        using var connection = Database.CreateConnection();
        return connection.QuerySingle<IntentRow>(
            """
            SELECT move_step AS MoveStep, status AS Status, attempts AS Attempts, last_error AS LastError
            FROM media_file_write_intents WHERE asset_id = @assetId;
            """,
            new { assetId });
    }

    public sealed record IntentRow(string? MoveStep, string Status, long Attempts, string? LastError);

    public IReadOnlyList<string> ActivityDetails(Guid assetId)
    {
        using var connection = Database.CreateConnection();
        return [.. connection.Query<string>(
            "SELECT detail FROM system_activity WHERE entity_id = @assetId AND action_type = 'PathUpdated' ORDER BY id;",
            new { assetId })];
    }

    private IReadOnlyList<LibraryFolderEntry> BuildFolders() =>
    [
        new LibraryFolderEntry
        {
            Id = "music",
            Name = "Music",
            PrimaryDestinationSourceId = "managed",
            Sources =
            [
                Source("managed", Managed, LibrarySourceManagementModes.ManagedByTuvima, LibrarySourceAccessModes.Writable),
                Source("as-is", AsIs, LibrarySourceManagementModes.ExistingLibrary, LibrarySourceAccessModes.ReadOnly),
                Source("read-only", ReadOnly, LibrarySourceManagementModes.ManagedByTuvima, LibrarySourceAccessModes.ReadOnly),
            ],
        },
    ];

    private static LibrarySourceEntry Source(string id, string path, string management, string access) =>
        new() { Id = id, Path = path, ManagementMode = management, AccessMode = access };

    /// <summary>What the preview says in a world that only records files: nothing happens to any file.</summary>
    internal sealed class NoFilesOrganizer : IAutoOrganizeService
    {
        public Task TryAutoOrganizeAsync(Guid assetId, CancellationToken ct = default) => Task.CompletedTask;

        public Task<AssetRefilePlan> PlanRefileAsync(Guid assetId, AssetRefilePlacement? placement, CancellationToken ct = default) =>
            Task.FromResult(AssetRefilePlan.Of(AssetRefileDisposition.AlreadyFits, string.Empty));

        public Task<AssetRefileOutcome> RefileAsync(Guid assetId, CancellationToken ct = default) =>
            Task.FromResult(new AssetRefileOutcome(AssetRefileOutcomeKind.AlreadyFits, AssetRefileDisposition.AlreadyFits, string.Empty, null));
    }

    /// <summary>The media-file writer of the scheduler, over the recording tag writer.</summary>
    internal sealed class SpyMediaAssetWriter(SpyWriteBack writeBack) : IFileWriteTargetWriter
    {
        public string TargetKind => MediaFileWriteIntentRepository.MediaAssetKind;

        public async Task<IReadOnlyList<FileWriteResult>> WriteBatchAsync(IReadOnlyList<MediaFileWriteIntent> intents, CancellationToken ct)
        {
            var results = new List<FileWriteResult>();
            foreach (var intent in intents)
            {
                results.Add(new FileWriteResult(
                    intent.Id, await writeBack.WriteMetadataWithOutcomeAsync(intent.AssetId, intent.Trigger, ct)));
            }

            return results;
        }
    }

    /// <summary>Records every tag write the queue asks for and says it was verified.</summary>
    internal sealed class SpyWriteBack : IWriteBackOutcomeService
    {
        public List<(Guid AssetId, string Trigger, string PathAtTheTime)> Calls { get; } = [];

        public Func<Guid, string>? PathOf { get; set; }

        public Task WriteMetadataAsync(Guid assetId, string trigger, CancellationToken ct = default) =>
            WriteMetadataWithOutcomeAsync(assetId, trigger, ct);

        public Task<WriteBackOutcome> WriteMetadataWithOutcomeAsync(Guid assetId, string trigger, CancellationToken ct = default)
        {
            Calls.Add((assetId, trigger, PathOf?.Invoke(assetId) ?? string.Empty));
            return Task.FromResult(WriteBackOutcome.Verified());
        }
    }

    /// <summary>A file organiser whose first moves fail (a file in use), then behaves like the real one.</summary>
    internal sealed class FlakyFileOrganizer(IFileOrganizer inner, int failures) : IFileOrganizer
    {
        public int Attempts { get; private set; }

        public string CalculatePath(IngestionCandidate candidate, string template) => inner.CalculatePath(candidate, template);

        public string? ValidateTemplate(string template, out string? error) => inner.ValidateTemplate(template, out error);

        public Task<string?> ExecuteMoveAsync(string sourcePath, string destinationPath, CancellationToken ct = default)
        {
            Attempts++;
            return Attempts <= failures ? Task.FromResult<string?>(null) : inner.ExecuteMoveAsync(sourcePath, destinationPath, ct);
        }
    }

    private sealed class NoEvents : IEventPublisher
    {
        public Task PublishAsync<TPayload>(string eventName, TPayload payload, CancellationToken ct = default)
            where TPayload : notnull => Task.CompletedTask;
    }

    private sealed class StaticMonitor(IngestionOptions value) : IOptionsMonitor<IngestionOptions>
    {
        public IngestionOptions CurrentValue => value;

        public IngestionOptions Get(string? name) => value;

        public IDisposable? OnChange(Action<IngestionOptions, string?> listener) => null;
    }
}
