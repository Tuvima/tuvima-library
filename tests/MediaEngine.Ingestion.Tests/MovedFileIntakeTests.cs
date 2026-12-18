using Dapper;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Pipeline;
using MediaEngine.Ingestion.Services;
using MediaEngine.Ingestion.Tests.Helpers;
using MediaEngine.Ingestion.Videos;
using MediaEngine.Intelligence;
using MediaEngine.Intelligence.Models;
using MediaEngine.Processors.Models;
using MediaEngine.Providers.Helpers;
using MediaEngine.Providers.Services;
using MediaEngine.Storage;
using MediaEngine.Storage.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MediaEngine.Ingestion.Tests;

/// <summary>
/// Spec "Safe intake and recovery" D3 and D4: a file that moved between two watched folders keeps its record, and a record whose
/// folder cannot be reached is left exactly as it is while a copy elsewhere waits.
/// </summary>
public sealed class MovedFileIntakeTests : IDisposable
{
    private const string LibraryId = "cccccccc-0000-4000-8000-0000000000aa";
    private readonly ImportFolderHarness _h = new();
    private readonly StubEventPublisher _publisher = new();
    private readonly LibrarySourceConfig _sourceA;
    private readonly LibrarySourceConfig _sourceB;

    public MovedFileIntakeTests()
    {
        var a = Path.Combine(_h.Root, "files", "A");
        var b = Path.Combine(_h.Root, "files", "B");
        Directory.CreateDirectory(a);
        Directory.CreateDirectory(b);
        _sourceA = ImportFolderHarness.AsIs("files-a", a);
        _sourceB = ImportFolderHarness.AsIs("files-b", b);
        _h.SetLibrary(new LibraryFolderConfig
        {
            Id = LibraryId,
            Name = "Files",
            Kind = LibraryKinds.Catalogued,
            KindKey = "other_reading",
            Area = LibraryAreas.Read,
            MetadataPolicy = LibraryMetadataPolicies.Enriched,
            MediaTypes = ["Books"],
            Sources = [_sourceA, _sourceB],
        });
        _h.Options.LibraryFolders = _h.Config.Libraries.Libraries.Select(LibraryFolderEntryFactory.Create).ToList();
        _h.Options.WatchDirectories = [a, b];
        _h.Options.AutoOrganize = false;
    }

    public void Dispose() => _h.Dispose();

    private async Task<Guid> RegisterInAsync(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, "bytes of " + name);
        var id = await _h.RegisterAsync(path, MediaType.Books, "My edited title", null, LibraryId);
        return id;
    }

    [Fact]
    public async Task AFileMovedBetweenWatchedFolders_KeepsItsRecordAndEdits()
    {
        var id = await RegisterInAsync(_sourceA.Path, "Notes.epub");
        var from = Path.Combine(_sourceA.Path, "Notes.epub");
        var to = Path.Combine(_sourceB.Path, "Notes.epub");
        File.Move(from, to);

        await RunAsync(1, MediaType.Books);

        var asset = await _h.Assets.FindByIdAsync(id);
        Assert.NotNull(asset);
        Assert.Equal(to, asset!.FilePathRoot);
        Assert.Equal(1, await AssetCountAsync());
        var values = await _h.Canonicals.GetByEntityAsync(id);
        Assert.Contains(values, value => value.Key == "title" && value.Value == "My edited title");
    }

    [Fact]
    public async Task ACopyThatTurnsUpWhileTheOriginalsFolderIsAway_LeavesTheOriginalRecordUnchanged()
    {
        var id = await RegisterInAsync(_sourceA.Path, "Notes.epub");
        var original = Path.Combine(_sourceA.Path, "Notes.epub");
        var bytes = File.ReadAllBytes(original);
        Directory.Delete(_sourceA.Path, recursive: true); // the drive is away
        File.WriteAllBytes(Path.Combine(_sourceB.Path, "Notes.epub"), bytes);

        await RunAsync(1, MediaType.Books);

        var asset = await _h.Assets.FindByIdAsync(id);
        Assert.Equal(original, asset!.FilePathRoot);
        Assert.Equal(1, await AssetCountAsync());

        // The drive comes back: the copy is now an ordinary duplicate and the original keeps its record.
        Directory.CreateDirectory(_sourceA.Path);
        File.WriteAllBytes(original, bytes);
        await RunAsync(1, MediaType.Books);

        Assert.Equal(original, (await _h.Assets.FindByIdAsync(id))!.FilePathRoot);
        Assert.Equal(1, await AssetCountAsync());
    }

    private async Task RunAsync(int expectedAssets, MediaType detectedType, bool followMovedFiles = true)
    {
        var db = _h.Db.Connection;
        var publisher = _publisher;
        var workRepo = new WorkRepository(db);
        var operationRepo = new MediaOperationRepository(db, new WorkSignal());
        var tracker = new MediaOperationTracker(operationRepo, new MediaOperationEventRepository(db), publisher, NullLogger<MediaOperationTracker>.Instance, new VaultLibraryRepository(db));
        var options = _h.Options;
        using var debounce = new DebounceQueue(new DebounceOptions
        {
            SettleDelay = TimeSpan.FromMilliseconds(1),
            ProbeInterval = TimeSpan.FromMilliseconds(20),
            MaxProbeAttempts = 2,
            MaxProbeDelay = TimeSpan.FromMilliseconds(50),
        });
        var monitor = new OptionsMonitorStub<IngestionOptions>(options);
        var processors = new TestProcessorLibraryItem();
        foreach (var file in Directory.Exists(_sourceA.Path) ? Directory.EnumerateFiles(_sourceA.Path, "*", SearchOption.AllDirectories).Concat(Directory.EnumerateFiles(_sourceB.Path, "*", SearchOption.AllDirectories)) : Directory.EnumerateFiles(_sourceB.Path, "*", SearchOption.AllDirectories))
        {
            processors.SetResultForPath(file, new ProcessorResult
            {
                FilePath = file,
                DetectedType = detectedType,
                Claims = [new ExtractedClaim { Key = "title", Value = Path.GetFileNameWithoutExtension(file), Confidence = 0.5 }],
            });
        }

        var reader = new VideoLibraryReader(
            new VideoNamingConfigurationProvider(() => null), workRepo, _h.Canonicals);
        using var engine = IngestionEngineFactory.Create(
            new StubFileWatcher(), debounce, new TestAssetHasher(), processors,
            new PriorityCascadeEngine(new StubConfigurationLoader(), NullLogger<PriorityCascadeEngine>.Instance),
            new StubFileOrganizer(), Enumerable.Empty<IMetadataTagger>(), _h.Assets, new InlineBackgroundWorker(), publisher,
            Microsoft.Extensions.Options.Options.Create(options), NullLogger<IngestionEngine>.Instance,
            new MetadataClaimRepository(db), _h.Canonicals, new StubRecursiveIdentity(),
            new MediaEntityChainFactory(db, new HierarchyResolver(workRepo, null, new BookFormatSiblingFinder(db))),
            _h.Reviews, _h.Activity, new StubReconciliation(), new OrganizationGate(new ScoringConfiguration()),
            new IngestionLogRepository(db), new StubSmartLabeler(), new StubMediaTypeAdvisor(), new StubEntityTimelineRepository(),
            new ScoringConfiguration(), _h.Jobs,
            new MediaTypeResolver(monitor, new LibraryFolderResolver(monitor), new StubMediaTypeAdvisor(),
                new MediaTypeExtensionCatalog(new StubConfigurationLoader()), NullLogger<MediaTypeResolver>.Instance, new OfflineFiling()),
            new DuplicateResolver(_h.Assets, followMovedFiles ? new AssetMissingFileGuard(new LibraryFolderResolver(monitor)) : null),
            new IngestionLogScribe(new IngestionLogRepository(db), publisher, NullLogger<IngestionLogScribe>.Instance),
            new HashDedupeStageDependencies(null), new ScoreIdentifyStageDependencies(null), new OrganizeStageDependencies(null),
            new WriteBackStageDependencies(new EntityAssetRepository(db), new AssetPathService(_h.LibraryRoot), workRepo, null),
            new IdentityJobStageDependencies(new IdentityPipelineSignal()),
            new NoVaultIngestionHook(),
            operationTracker: tracker, operationRepository: operationRepo,
            libraryFolderResolver: new LibraryFolderResolver(monitor),
            sourceMutationPolicyGate: new SourceMutationPolicyGate(),
            videoReader: reader,
            videoLookup: null,
            audienceGate: new AllowingGate());

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await engine.StartAsync(cts.Token);
            while (!cts.IsCancellationRequested && await AssetCountAsync() < expectedAssets)
            {
                await Task.Delay(100, cts.Token);
            }

            // Placement is recorded just after registration; give it a moment to finish.
            await Task.Delay(500, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // The assertions say whether the wait ran out.
        }
        finally
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                await engine.StopAsync(stop.Token);
            }
            catch (OperationCanceledException)
            {
                // A slow stop is acceptable in a test.
            }
        }
    }

    private sealed class AllowingGate : IProviderAudienceGate
    {
        public Task<bool> MayAskAboutItemAsync(string providerName, Guid assetOrWorkId, CancellationToken ct = default) => Task.FromResult(true);

        public Task<bool> MayAskAboutLibraryAsync(string providerName, string? libraryId, CancellationToken ct = default) => Task.FromResult(true);
    }

    private async Task<int> AssetCountAsync()
    {
        using var conn = _h.Db.Connection.CreateConnection();
        return await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM media_assets;");
    }
}
