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
        IIdentificationSourceGate? identificationGate = null)
    {
        var emptyStore = EmptyDataStore.Connection;
        var monitor = optionsMonitor ?? new OptionsMonitorStub<IngestionOptions>(options.Value);
        var tempCache = Path.Combine(Path.GetTempPath(), "tuvima-ingestion-tests-frames");
        return new IngestionEngine(
            watcher,
            debounce,
            hasher,
            processors,
            scorer,
            organizer,
            taggers,
            assetRepo,
            worker,
            publisher,
            options,
            logger,
            claimRepo,
            canonicalRepo,
            identity,
            chainFactory,
            reviewRepo,
            activityRepo,
            reconciliation,
            gate,
            ingestionLog,
            smartLabeler,
            typeAdvisor,
            timelineRepo,
            scoringConfig,
            identityJobRepo,
            mediaTypeResolver,
            duplicateResolver,
            ingestionLogScribe,
            hashStageDependencies,
            scoreStageDependencies,
            organizeStageDependencies,
            writeBackStageDependencies,
            identityStageDependencies,
            vaultHook,
            operationTracker ?? new NotRecordingOperationTracker(),
            operationRepository ?? EmptyRepositories.Operations(),
            libraryFolderResolver ?? new LibraryFolderResolver(monitor),
            sourceMutationPolicyGate ?? new SourceMutationPolicyGate(),
            onboardingGate ?? FinishedSetup.Gate(),
            playbackInspection ?? new PlaybackInspectionWriter(
                new NotInstalledFfmpeg(),
                new MediaEngine.Storage.Playback.PlaybackStateRepository(emptyStore),
                new HoldsNothing(),
                NullLogger<PlaybackInspectionWriter>.Instance),
            arrayRepo ?? EmptyRepositories.ValueArrays(),
            importFolders ?? new ImportFolderService(new StubConfigurationLoader(), NullLogger<ImportFolderService>.Instance),
            importFiler ?? new NothingWaitingToBeFiled(),
            inspectionReviews ?? new MediaInspectionReviewRecorder(reviewRepo, new HoldsNothing(), NullLogger<MediaInspectionReviewRecorder>.Instance),
            excludedFileFilter ?? new NothingExcluded(),
            videoReader ?? new VideoLibraryReader(new VideoNamingConfigurationProvider(() => null)),
            videoFrames ?? new VideoStillFrameService(new NotInstalledFfmpeg(), tempCache, NullLogger<VideoStillFrameService>.Instance),
            videoLookup ?? new FindsNothingVideoLookup(),
            audienceGate ?? new AllowingAudienceGate(),
            moveInProgress ?? new NoFileMovesInProgress(),
            unmatchedMarker ?? new UnmatchedFileMarker(new UnmatchedAssetRepository(emptyStore), new StubConfigurationLoader(), NullLogger<UnmatchedFileMarker>.Instance),
            extrasScanner ?? new NoExtras(),
            identificationGate ?? new NothingHeldBack(),
            monitor);
    }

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
