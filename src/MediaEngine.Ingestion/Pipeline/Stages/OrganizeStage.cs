using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Capabilities;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Ingestion;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Services;
using MediaEngine.Intelligence.Models;
using MediaEngine.Processors;
using MediaEngine.Processors.Contracts;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>The fifth step: asks whether the file may be organized yet (it is not before the retail match) and raises a review when it cannot be placed.</summary>
public sealed class OrganizeStage
{
    private readonly IOrganizationGate _gate;
    private readonly ILibraryFolderResolver _libraryFolderResolver;
    private readonly ILogger<IngestionEngine> _logger;
    private readonly IngestionOptions _options;
    private readonly IFileOrganizer _organizer;
    private readonly IngestionReviewItems _reviewItems;

    public OrganizeStage(
        IOrganizationGate gate,
        ILibraryFolderResolver libraryFolderResolver,
        ILogger<IngestionEngine> logger,
        IOptions<IngestionOptions> options,
        IFileOrganizer organizer,
        IngestionReviewItems reviewItems)
    {
        _gate = gate;
        _libraryFolderResolver = libraryFolderResolver;
        _logger = logger;
        _options = options.Value;
        _organizer = organizer;
        _reviewItems = reviewItems;
    }

    internal async Task RunOrganizeStageAsync(IngestionPipelineContext context, CancellationToken ct)
    {
        var candidate = context.Candidate;
        var assetId = context.AssetId;
        var claims = context.Claims;
        var scored = context.Scored!;
        var mediaTypeNeedsReview = context.MediaTypeNeedsReview;
        var candidateList = context.MediaTypeCandidates;
        // Foreign-language metadata check removed — handled by LanguageMismatch trigger
        // in HydrationPipelineService (runs after Stage 1 with more context).

        // Step 11: gate evaluation and identity job creation.
        // Files stay in the watch folder during initial processing (staging eliminated).
        // AutoOrganizeService moves them directly to the library after Stage 1 retail match.
        bool hasUserLock = claims.Any(c => c.IsUserLocked);

        // Calculate the standard relative path once: the gate checks the category it files under ("Other" is held back),
        // and a file already at that path is left where it is.
        bool willOrganize = _options.AutoOrganize && !string.IsNullOrWhiteSpace(_options.LibraryRoot);
        string? gateRelativePath = willOrganize
            ? LibraryOrganizationPath.Calculate(_organizer, candidate, context.Library, _options.ResolveTemplate(candidate.DetectedMediaType?.ToString()))
            : null;

        var candidateCanonicals = candidate.Metadata
            ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var gateResult = _gate.Evaluate(
            scored.OverallConfidence,
            candidateCanonicals,
            hasUserLock,
            mediaTypeNeedsReview,
            willOrganize ? LibraryOrganizationPath.FilingCategory(context.Library, candidate.DetectedMediaType) : null);

        // Side-by-side-with-Plex plan §C — skip the staging move when the file
        // is already at the path Tuvima would have organised it to. This is how
        // files arriving from an existing Plex / Jellyfin / ABS tree flow through
        // the pipeline without being disturbed: they pass through hydration in
        // place and never leave their source directory.
        bool isAtTargetLocation = gateRelativePath is not null
            && candidate.Path.Replace('\\', '/').EndsWith(
                gateRelativePath.Replace('\\', '/'),
                StringComparison.OrdinalIgnoreCase);

        // Staging eliminated: files stay in the watch folder during initial processing.
        // AutoOrganizeService moves them directly to the library after Stage 1 produces
        // a resolved title. Review items are still created when the gate signals them.
        context.CurrentPath = candidate.Path;
        if (gateResult.ReviewTrigger is not null && !context.IsVault && context.Library?.BypassesExternalIdentity != true
            && !(gateResult.ReviewTrigger == ReviewTrigger.LowConfidence && !mediaTypeNeedsReview
                && (candidateCanonicals.ContainsKey("audiobook_recording_key")
                    || _libraryFolderResolver.ResolveSourceForPath(candidate.Path)?.Source.ManagementMode
                        == MediaEngine.Domain.Configuration.LibrarySourceManagementModes.ExistingLibrary)))
        {
            await _reviewItems.CreateIngestionReviewItemAsync(
                assetId, gateResult.ReviewTrigger, scored.OverallConfidence,
                gateResult.ReviewDetail!,
                ct).ConfigureAwait(false);

            _logger.LogInformation(
                "Review: asset {AssetId} queued for review — trigger={Trigger}",
                assetId, gateResult.ReviewTrigger);
        }

    }
}
