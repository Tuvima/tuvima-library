using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Pipeline;
using MediaEngine.Ingestion.Services;
using MediaEngine.Ingestion.Videos;
using MediaEngine.Intelligence;
using MediaEngine.Intelligence.Contracts;
using MediaEngine.Intelligence.Models;
using MediaEngine.Processors;
using MediaEngine.Processors.Contracts;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using MediaEngine.TestSupport;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MediaEngine.Ingestion.Tests.Helpers;

/// <summary>
/// Builds an <see cref="IngestionEngine"/> the way the Engine does: every service helper is present (health pass WP5). A test passes the
/// helpers it cares about by name; the rest are explicit stand-ins (<c>tests/Shared/RequiredHelperDoubles.cs</c> and the ones below)
/// that record nothing, hold nothing, find nothing and have no import folder.
/// </summary>
internal static class IngestionEngineFactory
{
    public static IngestionEngine Create(
        IFileWatcher watcher,
        DebounceQueue debounce,
        IAssetHasher hasher,
        IProcessorRouter processors,
        IScoringEngine scorer,
        IFileOrganizer organizer,
        IEnumerable<IMetadataTagger> taggers,
        IMediaAssetRepository assetRepo,
        IBackgroundWorker worker,
        IEventPublisher publisher,
        IOptions<IngestionOptions> options,
        ILogger<IngestionEngine> logger,
        IMetadataClaimRepository claimRepo,
        ICanonicalValueRepository canonicalRepo,
        IRecursiveIdentityService identity,
        IMediaEntityChainFactory chainFactory,
        IReviewQueueRepository reviewRepo,
        ISystemActivityRepository activityRepo,
        IReconciliationService reconciliation,
        IOrganizationGate gate,
        IIngestionLogRepository ingestionLog,
        ISmartLabeler smartLabeler,
        IMediaTypeAdvisor typeAdvisor,
        IEntityTimelineRepository timelineRepo,
        ScoringConfiguration scoringConfig,
        IIdentityJobRepository identityJobRepo,
        IMediaTypeResolver mediaTypeResolver,
        IDuplicateResolver duplicateResolver,
        IIngestionLogScribe ingestionLogScribe,
        HashDedupeStageDependencies hashStageDependencies,
        ScoreIdentifyStageDependencies scoreStageDependencies,
        OrganizeStageDependencies organizeStageDependencies,
        WriteBackStageDependencies writeBackStageDependencies,
        IdentityJobStageDependencies identityStageDependencies,
        IVaultIngestionHook vaultHook,
        IMediaOperationTracker? operationTracker = null,
        IMediaOperationRepository? operationRepository = null,
        ILibraryFolderResolver? libraryFolderResolver = null,
        ISourceMutationPolicyGate? sourceMutationPolicyGate = null,
        OnboardingActivationGate? onboardingGate = null,
        PlaybackInspectionWriter? playbackInspection = null,
        ICanonicalValueArrayRepository? arrayRepo = null,
        IImportFolderService? importFolders = null,
        IImportFolderFiler? importFiler = null,
        IOptionsMonitor<IngestionOptions>? optionsMonitor = null,
        MediaInspectionReviewRecorder? inspectionReviews = null,
        IExcludedSourceFileFilter? excludedFileFilter = null,
        IVideoLibraryReader? videoReader = null,
        VideoStillFrameService? videoFrames = null,
        IVideoOnlineLookup? videoLookup = null,
        IProviderAudienceGate? audienceGate = null,
        IFileMoveInProgress? moveInProgress = null,
        UnmatchedFileMarker? unmatchedMarker = null,
        IItemExtrasScanner? extrasScanner = null,
        IIdentificationSourceGate? identificationGate = null,
        IVideoVersionFileObserver? videoVersionObserver = null,
        IRestoreImportGate? restoreImportGate = null, IConnectedFiling? filing = null)
    {
        var emptyStore = EmptyDataStore.Connection;
        var monitor = optionsMonitor ?? new OptionsMonitorStub<IngestionOptions>(options.Value);
        var tempCache = Path.Combine(Path.GetTempPath(), "tuvima-ingestion-tests-frames");

        var resolver = libraryFolderResolver ?? new LibraryFolderResolver(monitor);
        var mutationGate = sourceMutationPolicyGate ?? new SourceMutationPolicyGate();
        var importFolderService = importFolders ?? new ImportFolderService(new StubConfigurationLoader(), NullLogger<ImportFolderService>.Instance);
        var filer = importFiler ?? new NothingWaitingToBeFiled();
        var extras = extrasScanner ?? new NoExtras();
        var videoLibraryReader = videoReader ?? new VideoLibraryReader(new VideoNamingConfigurationProvider(() => null));
        var guard = new ConcurrencyGuard();

        var lifetime = new IngestionLifetime(logger);
        var state = new IngestionIntakeState(logger);
        var vaultGuard = new IngestionVaultGuard(resolver, vaultHook);
        var ops = new IngestionOperations(
            operationTracker ?? new NotRecordingOperationTracker(),
            operationRepository ?? EmptyRepositories.Operations(),
            assetRepo, hashStageDependencies, vaultGuard, ingestionLogScribe, publisher, activityRepo, state, logger);
        var fileMaintenance = new IngestionFileMaintenance(
            hasher, assetRepo, hashStageDependencies, writeBackStageDependencies, moveInProgress ?? new NoFileMovesInProgress(), ops, logger, [], vaultHook);
        var importRouting = new ImportFolderRouting(resolver, importFolderService, filer, mutationGate, vaultHook, fileMaintenance, ops, logger);
        var folders = new WatchedFolderSet(watcher, importFolderService, monitor, options, state, lifetime, logger);
        var scanFilter = new IngestionScanFilter(excludedFileFilter ?? new NothingExcluded(), identificationGate ?? new NothingHeldBack(), importFolderService, logger, videoVersionObserver ?? new NoVideoVersionFileObserver());
        var eventIntake = new IngestionEventIntake(extras, options, logger, debounce, scanFilter, ops, fileMaintenance, state, lifetime, resolver);
        var scanner = new FolderScanner(
            debounce, scanFilter, importFolderService, filer, options, logger, assetRepo, guard, ops, fileMaintenance, folders, state, eventIntake, lifetime);

        var playbackStep = new PlaybackInspectionStep(
            playbackInspection ?? new PlaybackInspectionWriter(
                new NotInstalledFfmpeg(),
                new MediaEngine.Storage.Playback.PlaybackStateRepository(emptyStore),
                new HoldsNothing(),
                NullLogger<PlaybackInspectionWriter>.Instance),
            inspectionReviews ?? new MediaInspectionReviewRecorder(reviewRepo, new HoldsNothing(), NullLogger<MediaInspectionReviewRecorder>.Instance),
            vaultGuard);
        var reviewItems = new IngestionReviewItems(reviewRepo, organizeStageDependencies, vaultGuard, logger);
        var localArrays = new LocalArrayFields(arrayRepo ?? EmptyRepositories.ValueArrays());
        var hints = new VideoHints(
            audienceGate ?? new AllowingAudienceGate(),
            videoLookup ?? new FindsNothingVideoLookup(),
            videoLibraryReader,
            unmatchedMarker ?? new UnmatchedFileMarker(new UnmatchedAssetRepository(emptyStore), new StubConfigurationLoader(), NullLogger<UnmatchedFileMarker>.Instance),
            importRouting);

        var refresher = new ExistingAssetRefresher(
            canonicalRepo, claimRepo, identityJobRepo, identityStageDependencies, resolver, logger, processors, scorer, scoringConfig,
            videoLibraryReader, importRouting, hints, localArrays, ops);
        var reorganizer = new ExistingFileReorganizer(
            assetRepo, canonicalRepo, claimRepo, identityJobRepo, identityStageDependencies, resolver, logger, options, scorer, scoringConfig,
            mutationGate, reviewItems, folders, ops);
        var duplicates = new DuplicateFileHandler(
            duplicateResolver, assetRepo, resolver, logger, options, mutationGate, ingestionLog, importFolderService, importRouting,
            fileMaintenance, ops, state);
        var lockProbe = new LockProbeRetries(options, debounce, lifetime, ops, logger);

        var cover = new CoverSelectionStep(
            vaultHook,
            videoFrames ?? new VideoStillFrameService(new NotInstalledFfmpeg(), tempCache, NullLogger<VideoStillFrameService>.Instance),
            importRouting);
        var registration = new AssetRegistrationStep(
            canonicalRepo, localArrays, reviewItems, chainFactory, guard, assetRepo, vaultHook, videoLibraryReader, scoreStageDependencies,
            ingestionLog, ops, logger, playbackStep, []);
        var stages = new IngestionStages(
            new SettleDetectStage(ops, ingestionLogScribe, options, logger, vaultGuard, fileMaintenance, lockProbe),
            new HashDedupeStage(assetRepo, identityJobRepo, ingestionLog, ingestionLogScribe, logger, guard, ops, fileMaintenance, refresher, playbackStep, reorganizer, duplicates, lockProbe),
            new ProcessStage(processors, ingestionLog, logger, smartLabeler, extras, ops, filing ?? new MediaEngine.Ingestion.Services.OfflineFiling()),
            new ScoreIdentifyStage(
                scorer, scoringConfig, claimRepo, timelineRepo, ingestionLog, mediaTypeResolver, importFolderService, logger, ops, importRouting, hints, cover, registration),
            new OrganizeStage(gate, resolver, logger, options, organizer, reviewItems),
            new WriteBackStage(canonicalRepo, guard, resolver, logger, options, mutationGate, writeBackStageDependencies, ops),
            new IdentityJobStage(assetRepo, identityJobRepo, identityStageDependencies, ingestionLog, logger, ops, hints));
        var pipeline = new IngestionCandidatePipeline(
            logger, resolver, importFolderService, importRouting, vaultHook, vaultGuard, extras, ops, fileMaintenance, guard, state, stages, identificationGate ?? new NothingHeldBack());
        var rereader = new AssetMetadataRereader(assetRepo, fileMaintenance, playbackStep, refresher);

        var engine = new IngestionEngine(
            watcher,
            debounce,
            worker,
            logger,
            onboardingGate ?? FinishedSetup.Gate(),
            reconciliation,
            lifetime,
            ops,
            folders,
            scanner,
            eventIntake,
            pipeline,
            rereader,
            restoreImportGate ?? new NoRestoreWaiting());
        Parts.Add(engine, new EngineParts(lifetime, ops, folders, scanner, eventIntake, pipeline, stages, lockProbe, state, fileMaintenance));
        return engine;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IngestionEngine, EngineParts> Parts = new();

    /// <summary>The parts an engine built by <see cref="Create"/> was put together from, for the tests that drive one part directly.</summary>
    public static EngineParts PartsOf(IngestionEngine engine) => Parts.TryGetValue(engine, out var parts)
        ? parts
        : throw new InvalidOperationException("The engine was not built by IngestionEngineFactory.");

    internal sealed record EngineParts(
        IngestionLifetime Lifetime,
        IngestionOperations Ops,
        WatchedFolderSet Folders,
        FolderScanner Scanner,
        IngestionEventIntake EventIntake,
        IngestionCandidatePipeline Pipeline,
        IngestionStages Stages,
        LockProbeRetries LockProbe,
        IngestionIntakeState State,
        IngestionFileMaintenance FileMaintenance);

    /// <summary>No file is held waiting for a media tool, and none is recorded as held.</summary>
    private sealed class HoldsNothing : IMediaInspectionHoldRepository
    {
        public Task UpsertAsync(Guid assetId, string toolId, DateTimeOffset heldAt, CancellationToken ct = default) => Task.CompletedTask;

        public Task DeleteAsync(Guid assetId, CancellationToken ct = default) => Task.CompletedTask;

        public Task<IReadOnlyList<Guid>> ListAssetIdsByToolAsync(string toolId, int limit, int skip = 0, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task<int> CountByToolAsync(string toolId, CancellationToken ct = default) => Task.FromResult(0);

        public Task<bool> ExistsAsync(Guid assetId, CancellationToken ct = default) => Task.FromResult(false);
    }

    /// <summary>The Import folder has nothing waiting to be filed.</summary>
    private sealed class NothingWaitingToBeFiled : IImportFolderFiler
    {
        public Task<int> FilePendingAsync(CancellationToken ct = default) => Task.FromResult(0);

        public Task<int> RecoverInterruptedFilingsAsync(CancellationToken ct = default) => Task.FromResult(0);

        public Task<string?> FileDuplicateCopyAsync(string copyPath, Guid heldAssetId, string contentHash, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);
    }

    /// <summary>No file has been removed from the library by hand, so every file may be scanned.</summary>
    private sealed class NothingExcluded : IExcludedSourceFileFilter
    {
        public Task<bool> ShouldSkipAsync(string fullPath, CancellationToken ct = default) => Task.FromResult(false);

        public void Invalidate()
        {
        }
    }

    /// <summary>Every source that can identify a file is working, so no file waits for one.</summary>
    private sealed class NothingHeldBack : IIdentificationSourceGate
    {
        public bool IsHeld(string fullPath) => false;
    }

    /// <summary>No file is an Extra of a title and nothing is placed by hand.</summary>
    private sealed class NoExtras : IItemExtrasScanner
    {
        public Task<bool> ClaimsFileAsync(string filePath, LibraryFolderEntry? library, CancellationToken ct = default) => Task.FromResult(false);

        public void NoteFile(string filePath)
        {
        }

        public Task<int> SyncQueuedAsync(CancellationToken ct = default) => Task.FromResult(0);

        public Task<int> SyncAllAsync(CancellationToken ct = default) => Task.FromResult(0);

        public Task<bool> SyncItemFolderAsync(string itemFolder, CancellationToken ct = default) => Task.FromResult(false);

        public Task<ItemExtra?> DescribeAsync(string filePath, string origin, int? targetSeason, int? targetEpisode, CancellationToken ct = default) =>
            Task.FromResult<ItemExtra?>(null);

        public Task<ItemExtra?> DescribeAsync(string filePath, string origin, ExtraDecision decision, CancellationToken ct = default) =>
            Task.FromResult<ItemExtra?>(null);

        public Task<ExtraTitleFolder?> ResolveTitleFolderAsync(string titleFilePath, CancellationToken ct = default) =>
            Task.FromResult<ExtraTitleFolder?>(null);

        public Task<string?> ResolveScopeFolderAsync(string itemFolder, ExtraScope scope, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);

        public Task<IReadOnlyList<ExtraScope>> ListPlacesAsync(string itemFolder, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ExtraScope>>([]);

        public Task<ExtraEpisodePlacement?> GetEpisodePlacementAsync(string filePath, CancellationToken ct = default) =>
            Task.FromResult<ExtraEpisodePlacement?>(null);
    }
}
