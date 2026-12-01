using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Capabilities;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Services;
using MediaEngine.Intelligence.Contracts;
using MediaEngine.Intelligence.Models;
using MediaEngine.Processors.Contracts;
using MediaEngine.Providers.Contracts;
using MediaEngine.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using static MediaEngine.Ingestion.Pipeline.IngestionConstants;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>Files a file that is already in the library again from what is known about it now, and cleans up what a removed file left behind.</summary>
public sealed class ExistingFileReorganizer
{
    private readonly IMediaAssetRepository _assetRepo;
    private readonly ICanonicalValueRepository _canonicalRepo;
    private readonly IMetadataClaimRepository _claimRepo;
    private readonly IIdentityJobRepository _identityJobRepo;
    private readonly IdentityJobStageDependencies _identityStageDependencies;
    private readonly ILibraryFolderResolver _libraryFolderResolver;
    private readonly ILogger<IngestionEngine> _logger;
    private readonly IngestionOptions _options;
    private readonly IScoringEngine _scorer;
    private readonly ScoringConfiguration _scoringConfig;
    private readonly ISourceMutationPolicyGate _sourceMutationPolicyGate;
    private readonly IngestionReviewItems _reviewItems;
    private readonly WatchedFolderSet _folders;
    private readonly IngestionOperations _ops;

    public ExistingFileReorganizer(
        IMediaAssetRepository assetRepo,
        ICanonicalValueRepository canonicalRepo,
        IMetadataClaimRepository claimRepo,
        IIdentityJobRepository identityJobRepo,
        IdentityJobStageDependencies identityStageDependencies,
        ILibraryFolderResolver libraryFolderResolver,
        ILogger<IngestionEngine> logger,
        IOptions<IngestionOptions> options,
        IScoringEngine scorer,
        ScoringConfiguration scoringConfig,
        ISourceMutationPolicyGate sourceMutationPolicyGate,
        IngestionReviewItems reviewItems,
        WatchedFolderSet folders,
        IngestionOperations ops)
    {
        _assetRepo = assetRepo;
        _canonicalRepo = canonicalRepo;
        _claimRepo = claimRepo;
        _identityJobRepo = identityJobRepo;
        _identityStageDependencies = identityStageDependencies;
        _libraryFolderResolver = libraryFolderResolver;
        _logger = logger;
        _options = options.Value;
        _scorer = scorer;
        _scoringConfig = scoringConfig;
        _sourceMutationPolicyGate = sourceMutationPolicyGate;
        _reviewItems = reviewItems;
        _folders = folders;
        _ops = ops;
    }

    /// <summary>
    /// Enumerates every file already present in the Watch Folder and synthesises
    /// a <see cref="FileEvent.Created"/> for each one, feeding them into the
    /// <see cref="DebounceQueue"/>.  This ensures files that were dropped into the
    /// folder before the Engine started are processed through the normal pipeline.
    ///
    /// Duplicates are harmless: step 5 (hash-based duplicate check) in
    /// <see cref="ProcessCandidateAsync"/> short-circuits them instantly.
    /// </summary>
    internal async Task TryReorganizeExistingAsync(
        MediaAsset existing, string currentPath, CancellationToken ct)
    {
        // Only attempt if the file is currently in one of the configured source folders.
        var sourceRoot = _folders.ResolveContainingWatchDirectory(currentPath);
        if (string.IsNullOrWhiteSpace(sourceRoot))
        {
            _logger.LogDebug(
                "Duplicate (hash={Hash}) not in a configured source folder; skipping: {Path}",
                existing.ContentHash[..12], currentPath);
            return;
        }

        if (string.IsNullOrWhiteSpace(_options.LibraryRoot))
        {
            _logger.LogInformation(
                "Cannot re-organize {Hash}: LibraryRoot is not configured. " +
                "Set a Library Folder in Server Settings.",
                existing.ContentHash[..12]);
            return;
        }

        // Load existing canonical values — these contain the resolved metadata
        // (possibly enriched by external providers since the initial scan).
        var canonicals = await _canonicalRepo.GetByEntityAsync(existing.Id, ct)
                                             .ConfigureAwait(false);
        if (canonicals.Count == 0)
        {
            _logger.LogInformation(
                "Cannot re-organize {Hash}: no canonical values found for asset {Id}.",
                existing.ContentHash[..12], existing.Id);
            return;
        }

        var metadata = canonicals.ToDictionary(
            c => c.Key, c => c.Value, StringComparer.OrdinalIgnoreCase);

        // Determine media type from canonical values or fall back to Unknown.
        var mediaType = metadata.TryGetValue(MetadataFieldConstants.MediaTypeField, out var mtStr)
            && Enum.TryParse<MediaType>(mtStr, ignoreCase: true, out var mt)
                ? mt
                : (MediaType?)null;

        // Confidence gate: only re-organize when metadata is trustworthy.
        var reorgClaims = await _claimRepo.GetByEntityAsync(existing.Id, ct).ConfigureAwait(false);
        var reorgScoringContext = new ScoringContext
        {
            EntityId = existing.Id,
            Claims = reorgClaims,
            ProviderWeights = new Dictionary<Guid, double>
            { [LocalProcessorProviderId] = 1.0 },
            Configuration = _scoringConfig,
        };
        var reorgScored = await _scorer.ScoreEntityAsync(reorgScoringContext, ct).ConfigureAwait(false);
        bool reorgHasUserLock = reorgClaims.Any(c => c.IsUserLocked);
        bool reorgHighConfidence = reorgScored.OverallConfidence >= _scoringConfig.AutoLinkThreshold;
        if (!reorgHighConfidence && !reorgHasUserLock)
        {
            _logger.LogInformation(
                "Re-organize skipped for {Hash}: confidence {Confidence:P0} below threshold ({Threshold:P0})",
                existing.ContentHash[..12], reorgScored.OverallConfidence, _scoringConfig.AutoLinkThreshold);

            // Move to staging so the file doesn't loop on every poll sweep.
            // Only fires when the file is still in the Watch Folder (MoveToStagingAsync
            // is a no-op for files already in staging or the Library).
            string lowSubcategory = reorgScored.OverallConfidence < 0.40
                ? "unidentifiable"
                : "low-confidence";
            var lowStaged = await MoveToStagingAsync(currentPath, lowSubcategory, ct, existing.Id)
                                     .ConfigureAwait(false);
            if (lowStaged is not null)
            {
                CleanEmptyWatchParents(currentPath, sourceRoot);
                await _assetRepo.UpdateFilePathAsync(existing.Id, lowStaged, ct)
                                 .ConfigureAwait(false);
                await _reviewItems.CreateIngestionReviewItemAsync(
                    existing.Id, ReviewTrigger.LowConfidence,
                    reorgScored.OverallConfidence,
                    $"Confidence {reorgScored.OverallConfidence:P0} below organization " +
                    "threshold. Staged for review.",
                    ct).ConfigureAwait(false);
            }
            return;
        }

        var reorgLibrary = _libraryFolderResolver.ResolveForPath(currentPath);
        bool filesAsOther = string.Equals(
            LibraryOrganizationPath.FilingCategory(reorgLibrary, mediaType),
            LibraryOrganizationPath.UnknownCategory,
            StringComparison.OrdinalIgnoreCase);

        // Guard: never re-organize into the "Other" category. If the media type
        // couldn't be determined from canonical values, move to staging and create
        // a review item so the user can manually classify the file.
        if (filesAsOther)
        {
            _logger.LogWarning(
                "Re-organization blocked for {Hash} — resolved category is 'Other'. " +
                "Moving to staging and creating review item.",
                existing.ContentHash[..12]);

            var otherStaged = await MoveToStagingAsync(currentPath, "low-confidence", ct, existing.Id).ConfigureAwait(false);
            if (otherStaged is not null)
            {
                CleanEmptyWatchParents(currentPath, sourceRoot);
                await _assetRepo.UpdateFilePathAsync(existing.Id, otherStaged, ct).ConfigureAwait(false);
            }

            await _reviewItems.CreateIngestionReviewItemAsync(
                existing.Id, ReviewTrigger.LowConfidence, 0.0,
                $"Re-organization would place file in 'Other' category (media type unknown). " +
                "File moved to staging for manual classification.",
                ct).ConfigureAwait(false);
            return;
        }

        // Placeholder title guard: stage as low-confidence when the title is a
        // well-known placeholder and no bridge ID confirms identity.
        string? reorgTitle = metadata.GetValueOrDefault(MetadataFieldConstants.Title);
        bool isPlaceholder = MetadataGuards.IsPlaceholderTitle(reorgTitle)
            && !MetadataGuards.HasBridgeId(metadata);

        // Staging-first: move to staging rather than directly to library.
        // AutoOrganizeService will promote to library after hydration.
        string subcategory = isPlaceholder ? "low-confidence"
            : filesAsOther ? "other"
            : "pending";

        var staged = await MoveToStagingAsync(currentPath, subcategory, ct, existing.Id)
                          .ConfigureAwait(false);
        if (staged is not null)
        {
            CleanEmptyWatchParents(currentPath, sourceRoot);
            await _assetRepo.UpdateFilePathAsync(existing.Id, staged, ct)
                            .ConfigureAwait(false);

            _logger.LogInformation(
                "Staged existing asset {Hash} ? {Dest} ({Subcategory})",
                existing.ContentHash[..12], staged, subcategory);

            // Re-enqueue hydration so AutoOrganizeService can promote after enrichment.
            await _identityJobRepo.CreateAsync(new Domain.Entities.IdentityJob
            {
                EntityId = existing.Id,
                EntityType = EntityType.MediaAsset.ToString(),
                MediaType = (mediaType ?? MediaType.Unknown).ToString(),
                Pass = "Quick",
            }, ct).ConfigureAwait(false);
            _identityStageDependencies.Signal?.Signal(IdentityPipelineSignalKind.Retail);

            if (isPlaceholder)
            {
                await _reviewItems.CreateIngestionReviewItemAsync(
                    existing.Id, ReviewTrigger.PlaceholderTitle, reorgScored.OverallConfidence,
                    $"Title \"{reorgTitle ?? "(blank)"}\" is a placeholder with no bridge IDs. Staged for review.",
                    ct).ConfigureAwait(false);
            }
        }
    }

    // =========================================================================
    // Staging
    // =========================================================================

    /// <summary>
    /// Staging eliminated (Phase 3): files stay in the watch folder during initial
    /// processing and are moved directly to the library by AutoOrganizeService after
    /// Stage 1 retail match produces a resolved title.
    /// This method is retained as a no-op so existing call sites in the re-organize
    /// path compile without change — all callers already handle the null return.
    /// </summary>
    internal static Task<string?> MoveToStagingAsync(
        string currentPath, string subcategory, CancellationToken ct,
        Guid? assetId = null)
    {
        return Task.FromResult<string?>(null);
    }

    // =========================================================================
    // Staged asset cleanup
    // =========================================================================

    /// <summary>
    /// Cleans up a staged asset whose file no longer exists on disk.
    /// Removes filesystem artifacts (cover.jpg, empty folders)
    /// and deletes all associated DB records (claims, canonical values, asset).
    /// </summary>
    internal async Task CleanStagedAssetAsync(
        MediaAsset staged, CancellationToken ct)
    {
        _logger.LogInformation(
            "Cleaning staged asset {Id} — file missing at {Path}",
            staged.Id, staged.FilePathRoot);

        // 1. Clean filesystem artifacts from the edition folder, never in a folder Library is not allowed to change.
        var editionFolder = Path.GetDirectoryName(staged.FilePathRoot);
        if (!string.IsNullOrEmpty(editionFolder) && Directory.Exists(editionFolder) && MayTidyFolder(editionFolder))
        {
            SafeDeleteFile(Path.Combine(editionFolder, "cover.jpg"));
            TryDeleteEmptyDirectory(editionFolder);
        }

        // 2. Delete DB records: claims ? canonical values ? asset.
        await _claimRepo.DeleteByEntityAsync(staged.Id, ct).ConfigureAwait(false);
        await _canonicalRepo.DeleteByEntityAsync(staged.Id, ct).ConfigureAwait(false);
        await _assetRepo.DeleteAsync(staged.Id, ct).ConfigureAwait(false);

        // 3. Log activity.
        await _ops.SafeActivityLogAsync(new Domain.Entities.SystemActivityEntry
        {
            ActionType = Domain.Constants.SystemActionType.StagedFileCleaned,
            EntityId = staged.Id,
            EntityType = "MediaAsset",
            Detail = $"Staged asset cleaned: {Path.GetFileName(staged.FilePathRoot)} (file missing)",
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// False for a folder inside a library source that Library may not change (a read-only folder): a cover or leftover
    /// folder there is never removed (spec D5). A folder outside every library is tidied as before.
    /// </summary>
    internal bool MayTidyFolder(string folder)
    {
        var resolved = _libraryFolderResolver.ResolveSourceForPath(folder);
        if (resolved is null)
        {
            return true;
        }

        return _sourceMutationPolicyGate.Evaluate(new SourceMutationRequest
        {
            Source = FileSourceMutationPolicyFactory.Create(resolved.Library, resolved.Source, allowDelete: true),
            Mutation = SourceMutationKind.Delete,
            Path = Path.Combine(folder, "cover.jpg"),
        }).Allowed;
    }

    internal static void SafeDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Best-effort: if the file is locked, skip silently.
        }
    }

    internal static void TryDeleteEmptyDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path) &&
                !Directory.EnumerateFileSystemEntries(path).Any())
            {
                Directory.Delete(path);
            }
        }
        catch (IOException)
        {
            // Best-effort: if the directory is locked, skip silently.
        }
    }

    /// <summary>
    /// Recursively deletes empty parent directories of a source file up to (but
    /// not including) the watch folder root. Prevents empty subdirectories from
    /// accumulating in the watch folder after files are moved to the library.
    /// </summary>
    internal static void CleanEmptyWatchParents(string sourceFilePath, string? watchRoot)
    {
        if (string.IsNullOrEmpty(watchRoot))
        {
            return;
        }

        try
        {
            var dir = new DirectoryInfo(Path.GetDirectoryName(sourceFilePath)!);
            var stopNorm = watchRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            while (dir is not null && dir.Exists)
            {
                var dirNorm = dir.FullName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

                // Stop when we reach the watch root — never delete it.
                if (string.Equals(dirNorm, stopNorm, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                if (dir.EnumerateFileSystemInfos().Any())
                {
                    break; // Not empty — stop climbing.
                }

                var parent = dir.Parent;
                dir.Delete();
                dir = parent;
            }
        }
        catch
        {
            // Best-effort cleanup — if the directory is locked or inaccessible, skip.
        }
    }

    // =========================================================================
    // Helpers
    // =========================================================================
}
