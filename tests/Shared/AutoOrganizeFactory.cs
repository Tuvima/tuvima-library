// Linked into the Api and Ingestion test projects (see each .csproj).
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Organise;
using MediaEngine.Ingestion.Services;
using MediaEngine.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MediaEngine.TestSupport;

/// <summary>
/// Builds an <see cref="AutoOrganizeService"/> the way the Engine does: every service helper is present (health pass WP5). A test passes
/// the helpers it cares about by name; the rest are explicit stand-ins (no Import folder, no artwork or coverage rows, no filing hold).
/// The filing queue stays optional by design: without one a move happens at once, with one it waits for the next run.
/// </summary>
internal static class AutoOrganizeFactory
{
    public static AutoOrganizeService Create(
        IMediaAssetRepository assetRepo,
        ICanonicalValueRepository canonicalRepo,
        IFileOrganizer organizer,
        ISystemActivityRepository activityRepo,
        IReviewQueueRepository reviewRepo,
        IEventPublisher publisher,
        IOrganizationGate gate,
        IOptions<IngestionOptions> options,
        ILogger<AutoOrganizeService> logger,
        IEntityAssetRepository? entityAssetRepo = null,
        IWorkRepository? workRepo = null,
        AssetPathService? assetPathService = null,
        ILibraryFolderResolver? libraryResolver = null,
        ISourceMutationPolicyGate? sourceMutationGate = null,
        IMediaAssetCoverageRepository? coverageRepo = null,
        IImportFolderService? importFolders = null,
        ImportFileMover? importMover = null,
        ImportFilingJournal? importJournal = null,
        SidecarMover? sidecars = null,
        IFilingQueue? filingQueue = null,
        IFilingHold? filingHold = null)
    {
        var folders = importFolders ?? new NoImportFolder();
        return new AutoOrganizeService(
            assetRepo,
            canonicalRepo,
            organizer,
            activityRepo,
            reviewRepo,
            publisher,
            gate,
            options,
            logger,
            entityAssetRepo ?? EmptyRepositories.EntityAssets(),
            workRepo ?? new WorkRepository(EmptyDataStore.Connection),
            assetPathService ?? new AssetPathService(Path.Combine(Path.GetTempPath(), "tuvima-organise-tests")),
            libraryResolver ?? new LibraryFolderResolver(new FixedOptionsMonitor(options.Value)),
            sourceMutationGate ?? new SourceMutationPolicyGate(),
            coverageRepo ?? EmptyRepositories.Coverage(),
            folders,
            importMover ?? new ImportFileMover(new AssetHasher(), NullLogger<ImportFileMover>.Instance),
            importJournal ?? new ImportFilingJournal(folders, NullLogger<ImportFilingJournal>.Instance),
            sidecars ?? new SidecarMover(new SystemOrganiseFileMover(), NullLogger<SidecarMover>.Instance),
            filingHold ?? new NoFilingHold(),
            filingQueue);
    }

    /// <summary>No Import folder is set up: nothing is in one, and nothing is filed out of one.</summary>
    internal sealed class NoImportFolder : IImportFolderService
    {
        public string? GetImportPath() => null;

        public bool IsInImportFolder(string path) => false;

        public bool IsWorkingPath(string path) => false;

        public MediaType? ResolveTypePrior(string path) => null;

        public string? ResolveTypeFolder(string path) => null;

        public LibraryFolderEntry? ResolveLibraryForType(MediaType mediaType) => null;

        public ImportDestination ResolveDestination(MediaType mediaType, long requiredBytes = 0) =>
            new(mediaType.ToString(), ImportDestinationState.NoManagedFolder);

        public string DuplicatePolicy => MediaEngine.Domain.Configuration.LibraryDuplicatePolicies.KeepOne;

        public string ResolveDuplicatePolicy(string heldCopyPath) => DuplicatePolicy;

        public FileSourceMutationPolicy? CreateImportPolicy(bool allowDelete = false) => null;

        public IReadOnlyList<string> EnsureSubfolders(bool createImportFolder = false) => [];

        public void RemoveEmptyFolders(string startFolder)
        {
        }
    }

    private sealed class FixedOptionsMonitor(IngestionOptions value) : IOptionsMonitor<IngestionOptions>
    {
        public IngestionOptions CurrentValue => value;

        public IngestionOptions Get(string? name) => value;

        public IDisposable? OnChange(Action<IngestionOptions, string?> listener) => null;
    }
}
