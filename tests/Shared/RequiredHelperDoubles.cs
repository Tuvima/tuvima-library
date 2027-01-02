// Linked into the Api, Ingestion and Providers test projects (see each .csproj).
// Explicit stand-ins for the service helpers that the pipeline blueprints now require (health pass WP5). Each one says what it
// does: nothing is recorded, nothing is blocked, nothing is held. A test that needs real behaviour passes its own instead.
using Dapper;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.TestSupport;

internal sealed class NoSpeechAnalysis : ISubtitleSpeechAnalysis
{
    public Task<SubtitleFit?> AnalyzeAsync(string path, double? durationSeconds, string normalizedWebVtt, CancellationToken ct) =>
        Task.FromResult<SubtitleFit?>(null);
}

/// <summary>A data store nothing has been written to: repositories built over it answer "nothing there" like an empty library.</summary>
internal static class EmptyDataStore
{
    private static readonly Lazy<DatabaseConnection> Shared = new(Create, LazyThreadSafetyMode.ExecutionAndPublication);

    internal static IDatabaseConnection Connection => Shared.Value;

    private static DatabaseConnection Create()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tuvima_required_helpers_{Guid.NewGuid():N}.db");
        var db = new DatabaseConnection(path);
        db.InitializeSchema();
        db.RunStartupChecks();
        using (var connection = db.CreateConnection())
        {
            // First-run setup counts as finished, so a gate over this store lets the Engine start at once.
            connection.Execute("UPDATE onboarding_workflows SET state = 'complete';");
        }

        return db;
    }
}

/// <summary>Live updates go nowhere: a save or a sweep under test announces itself to nobody.</summary>
internal sealed class SilentLiveUpdates : IEventPublisher
{
    public Task PublishAsync<TPayload>(string eventName, TPayload payload, CancellationToken ct = default) where TPayload : notnull =>
        Task.CompletedTask;
}

/// <summary>FFmpeg is not installed: nothing can be probed or run.</summary>
internal sealed class NotInstalledFfmpeg : IFFmpegService
{
    public string? FfmpegPath => null;

    public string? FfprobePath => null;

    public bool IsAvailable => false;

    public HardwareCapabilities HardwareCapabilities => new();

    public Task<MediaProbeResult?> ProbeAsync(string filePath, CancellationToken ct = default) => Task.FromResult<MediaProbeResult?>(null);

    public Task<(int ExitCode, string Output, string Error)> RunAsync(string arguments, CancellationToken ct = default) =>
        Task.FromResult((1, string.Empty, "FFmpeg is not installed."));
}

/// <summary>First-run setup is finished, so nothing waits for it.</summary>
internal static class FinishedSetup
{
    internal static OnboardingActivationGate Gate() => new(new OnboardingRepository(EmptyDataStore.Connection));
}

/// <summary>Allows every library and every item: outside lookup is never blocked.</summary>
internal sealed class AllowingExternalLookupGuard : IExternalLookupGuard
{
    public bool BlocksLibrary(string? libraryId) => false;

    public IReadOnlyCollection<string> GetBlockedLibraryIds() => [];

    public Task<bool> BlocksEntityAsync(Guid entityId, CancellationToken ct = default) => Task.FromResult(false);
}

/// <summary>Nothing is pinned, so every job is free to be matched.</summary>
internal sealed class NothingPinnedMatchGuard : IPinnedMatchGuard
{
    public Task<bool> IsPinnedAsync(Guid entityId, CancellationToken ct = default) => Task.FromResult(false);
}

/// <summary>No restore is being imported, so the first scan has nothing to wait for.</summary>
internal sealed class NoRestoreWaiting : IRestoreImportGate
{
    public bool IsOpen => true;

    public Task WaitUntilOpenAsync(CancellationToken ct = default) => Task.CompletedTask;
}

/// <summary>No file is being moved by the library right now.</summary>
internal sealed class NoFileMovesInProgress : IFileMoveInProgress
{
    public Task<IReadOnlySet<string>> GetPathsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.OrdinalIgnoreCase));

    public Task<bool> HasMoveForAssetAsync(Guid assetId, CancellationToken ct = default) => Task.FromResult(false);
}

/// <summary>The online video lookup finds nothing.</summary>
internal sealed class FindsNothingVideoLookup : IVideoOnlineLookup
{
    public Task<VideoOnlineInfo?> LookupAsync(string youtubeVideoId, CancellationToken ct = default) => Task.FromResult<VideoOnlineInfo?>(null);
}

/// <summary>Every provider may be asked about every library and item.</summary>
internal sealed class AllowingAudienceGate : IProviderAudienceGate
{
    public Task<bool> MayAskAboutItemAsync(string providerName, Guid assetOrWorkId, CancellationToken ct = default) => Task.FromResult(true);

    public Task<bool> MayAskAboutLibraryAsync(string providerName, string? libraryId, CancellationToken ct = default) => Task.FromResult(true);
}

/// <summary>There are no duplicate work identities to merge or align.</summary>
internal sealed class NothingToReconcileWorkIdentities : IWorkIdentityReconciliationService
{
    public Task<int> MergeDuplicateReadWorksByQidAsync(CancellationToken ct = default) => Task.FromResult(0);

    public Task<int> AlignAudiobookAuthorsWithBooksByQidAsync(CancellationToken ct = default) => Task.FromResult(0);
}

/// <summary>Durable operation rows are not written; each call hands back what it was given or does nothing.</summary>
internal sealed class NotRecordingOperationTracker : IMediaOperationTracker
{
    public Task<MediaOperation> EnsureQueuedAsync(MediaOperation operation, CancellationToken ct = default) => Task.FromResult(operation);

    public Task UpdateStageAsync(Guid operationId, string stage, int? progressPercent = null, string? message = null, object? detail = null, CancellationToken ct = default) => Task.CompletedTask;

    public Task MarkSucceededAsync(Guid operationId, string? resultSummary = null, object? detail = null, CancellationToken ct = default) => Task.CompletedTask;

    public Task MarkNoResultAsync(Guid operationId, string? reason = null, object? detail = null, CancellationToken ct = default) => Task.CompletedTask;

    public Task MarkMissingConfirmedAsync(Guid operationId, string? reason = null, object? detail = null, CancellationToken ct = default) => Task.CompletedTask;

    public Task MarkBlockedAsync(Guid operationId, string reason, object? detail = null, CancellationToken ct = default) => Task.CompletedTask;

    public Task MarkFailedAsync(Guid operationId, Exception exception, bool terminal, CancellationToken ct = default) => Task.CompletedTask;

    public Task ReportProgressAsync(Guid operationId, int itemsTotal, int itemsCompleted, int itemsFailed, int progressPercent, TimeSpan? extendLease = null, CancellationToken ct = default) => Task.CompletedTask;
}

/// <summary>Reads the configuration fresh on every ask, the way a worker with no snapshot provider used to.</summary>
internal sealed class LoaderBackedSnapshotProvider(IConfigurationLoader loader) : IPipelineExecutionSnapshotProvider
{
    public PipelineExecutionSnapshot Current => new(
        0,
        DateTimeOffset.UtcNow,
        loader.LoadCore(),
        loader.LoadHydration(),
        loader.LoadPipelines(),
        loader.LoadAllProviders());
}

/// <summary>Scores every candidate as no match at all.</summary>
internal sealed class NoMatchRetailScoring : IRetailMatchScoringService
{
    public FieldMatchScores ScoreCandidate(
        IReadOnlyDictionary<string, string> fileHints,
        string? candidateTitle,
        string? candidateAuthor,
        string? candidateYear,
        MediaType mediaType,
        MatchTierConfig? matchTiers = null,
        CandidateExtendedMetadata? extendedMetadata = null,
        double structuralBonus = 0.0) => new();
}

/// <summary>Artwork export is not run: nothing is written next to the media.</summary>
internal sealed class NotExportingAssetExportService : IAssetExportService
{
    public Task ReconcileArtworkAsync(string entityId, string entityType, string assetType, CancellationToken ct = default, bool replaceExistingFile = false) => Task.CompletedTask;

    public Task ClearArtworkExportAsync(string entityId, string entityType, string assetType, CancellationToken ct = default) => Task.CompletedTask;
}

/// <summary>The image lookup finds no extra pictures.</summary>
internal sealed class FindsNoImagesEnrichment : IImageEnrichmentService
{
    public Task<ImageEnrichmentResult> EnrichWorkImagesAsync(Guid assetId, string? workQid, CancellationToken ct = default) =>
        Task.FromResult(new ImageEnrichmentResult());
}

/// <summary>Real repositories over <see cref="EmptyDataStore"/>, for the helpers a test does not care about.</summary>
internal static class EmptyRepositories
{
    internal static IEntityAssetRepository EntityAssets() => new EntityAssetRepository(EmptyDataStore.Connection);

    internal static IImageCacheRepository ImageCache() => new ImageCacheRepository(EmptyDataStore.Connection);

    internal static ICanonicalValueArrayRepository ValueArrays() => new CanonicalValueArrayRepository(EmptyDataStore.Connection);

    internal static ITvEpisodeCreditRepository EpisodeCredits() => new TvEpisodeCreditRepository(EmptyDataStore.Connection);

    internal static IMediaAssetCoverageRepository Coverage() => new MediaAssetCoverageRepository(EmptyDataStore.Connection);

    internal static IMediaOperationRepository Operations() => new MediaOperationRepository(EmptyDataStore.Connection, new WorkSignal());

    internal static IEntityCapabilityStateRepository CapabilityStates() => new EntityCapabilityStateRepository(EmptyDataStore.Connection);

    internal static IItemCanonicalRepository ItemCanonical() =>
        new ItemCanonicalRepository(EmptyDataStore.Connection, NullLogger<ItemCanonicalRepository>.Instance);
}
