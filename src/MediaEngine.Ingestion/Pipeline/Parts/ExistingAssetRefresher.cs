using System.Text.Json;
using MediaEngine.Domain;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Capabilities;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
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
using static MediaEngine.Ingestion.Pipeline.IngestionConstants;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>Reads a file that is already in the library again and updates what is stored about it.</summary>
public sealed class ExistingAssetRefresher
{
    private readonly ICanonicalValueRepository _canonicalRepo;
    private readonly IMetadataClaimRepository _claimRepo;
    private readonly IIdentityJobRepository _identityJobRepo;
    private readonly IdentityJobStageDependencies _identityStageDependencies;
    private readonly ILibraryFolderResolver _libraryFolderResolver;
    private readonly ILogger<IngestionEngine> _logger;
    private readonly IProcessorRouter _processors;
    private readonly IScoringEngine _scorer;
    private readonly ScoringConfiguration _scoringConfig;
    private readonly IVideoLibraryReader _videoReader;
    private readonly ImportFolderRouting _importRouting;
    private readonly VideoHints _hints;
    private readonly LocalArrayFields _localArrays;
    private readonly IngestionOperations _ops;

    public ExistingAssetRefresher(
        ICanonicalValueRepository canonicalRepo,
        IMetadataClaimRepository claimRepo,
        IIdentityJobRepository identityJobRepo,
        IdentityJobStageDependencies identityStageDependencies,
        ILibraryFolderResolver libraryFolderResolver,
        ILogger<IngestionEngine> logger,
        IProcessorRouter processors,
        IScoringEngine scorer,
        ScoringConfiguration scoringConfig,
        IVideoLibraryReader videoReader,
        ImportFolderRouting importRouting,
        VideoHints hints,
        LocalArrayFields localArrays,
        IngestionOperations ops)
    {
        _canonicalRepo = canonicalRepo;
        _claimRepo = claimRepo;
        _identityJobRepo = identityJobRepo;
        _identityStageDependencies = identityStageDependencies;
        _libraryFolderResolver = libraryFolderResolver;
        _logger = logger;
        _processors = processors;
        _scorer = scorer;
        _scoringConfig = scoringConfig;
        _videoReader = videoReader;
        _importRouting = importRouting;
        _hints = hints;
        _localArrays = localArrays;
        _ops = ops;
    }

    internal async Task<bool> RefreshExistingAssetMetadataAsync(
        MediaAsset asset,
        string filePath,
        CancellationToken ct,
        bool queueIdentityRefresh = true)
    {
        try
        {
            var result = await _processors.ProcessAsync(filePath, ct).ConfigureAwait(false);
            if (_importRouting.ResolveAudiobookHintRoot(_libraryFolderResolver.ResolveForPath(filePath), filePath) is { } audiobookSource)
            {
                result = Services.AudiobookFolderHints.Apply(result, audiobookSource);
            }
            if (_importRouting.ResolveVideosRoot(_libraryFolderResolver.ResolveForPath(filePath), filePath) is { } videosRoot)
            {
                result = _videoReader.Apply(result, videosRoot);
                // A file read again that has a YouTube ID is looked up on YouTube like a newly added one, under the same gates.
                result = await _hints.MergeYoutubeLookupAsync(result, _libraryFolderResolver.ResolveForPath(filePath), ct).ConfigureAwait(false);
            }
            if (result.IsCorrupt)
            {
                _logger.LogWarning(
                    "Changed same-path file {Path} could not be refreshed because the processor marked it corrupt: {Reason}",
                    filePath,
                    result.CorruptReason);
                return false;
            }

            var claims = IngestionClaims.BuildClaims(asset.Id, result).ToList();
            if (!claims.Any(claim => claim.ClaimKey.Equals(MetadataFieldConstants.MediaTypeField, StringComparison.OrdinalIgnoreCase)))
            {
                claims.Add(new MetadataClaim
                {
                    Id = Guid.NewGuid(),
                    EntityId = asset.Id,
                    ProviderId = LocalProcessorProviderId,
                    ClaimKey = MetadataFieldConstants.MediaTypeField,
                    ClaimValue = result.DetectedType.ToString(),
                    Confidence = 1,
                    ClaimedAt = DateTimeOffset.UtcNow,
                });
            }

            var previousClaims = await _claimRepo.GetByEntityAsync(asset.Id, ct).ConfigureAwait(false);
            var refreshedKeys = previousClaims
                .Where(claim => claim.ProviderId == LocalProcessorProviderId)
                .Select(claim => claim.ClaimKey)
                .Concat(claims.Select(claim => claim.ClaimKey))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            await _claimRepo.ReplaceCurrentProviderClaimsAsync(
                asset.Id,
                LocalProcessorProviderId,
                refreshedKeys,
                claims,
                ct).ConfigureAwait(false);

            var currentClaims = await _claimRepo.GetByEntityAsync(asset.Id, ct).ConfigureAwait(false);
            var scored = await _scorer.ScoreEntityAsync(new ScoringContext
            {
                EntityId = asset.Id,
                Claims = currentClaims,
                ProviderWeights = new Dictionary<Guid, double> { [LocalProcessorProviderId] = 1 },
                Configuration = _scoringConfig,
                DetectedMediaType = result.DetectedType,
            }, ct).ConfigureAwait(false);

            var canonicals = scored.FieldScores
                .Where(field => !string.IsNullOrWhiteSpace(field.WinningValue))
                .Where(field => !MetadataFieldConstants.IsMultiValued(field.Key))
                .Select(field => new CanonicalValue
                {
                    EntityId = asset.Id,
                    Key = field.Key,
                    Value = field.WinningValue!,
                    LastScoredAt = scored.ScoredAt,
                    IsConflicted = field.IsConflicted,
                    WinningProviderId = field.WinningProviderId,
                    NeedsReview = field.IsConflicted,
                })
                .ToList();
            await _canonicalRepo.UpsertBatchAsync(canonicals, ct).ConfigureAwait(false);
            await _localArrays.PersistLocalArrayFieldsAsync(asset.Id, claims, clearWhenEmpty: true, ct).ConfigureAwait(false);

            var winningKeys = scored.FieldScores
                .Where(field => !string.IsNullOrWhiteSpace(field.WinningValue))
                .Select(field => field.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var key in refreshedKeys.Where(key => !winningKeys.Contains(key)))
            {
                await _canonicalRepo.DeleteByKeyAsync(asset.Id, key, ct).ConfigureAwait(false);
            }

            await _ops.SafeActivityLogAsync(new SystemActivityEntry
            {
                ActionType = "LocalMetadataRefreshed",
                EntityId = asset.Id,
                EntityType = "MediaAsset",
                Detail = $"Re-read {claims.Count} local metadata fields from the source file.",
                ChangesJson = JsonSerializer.Serialize(new
                {
                    file_name = Path.GetFileName(filePath),
                    media_type = result.DetectedType.ToString(),
                    claims_count = claims.Count,
                }),
            }, ct).ConfigureAwait(false);

            if (queueIdentityRefresh)
            {
                await _identityJobRepo.CreateAsync(new IdentityJob
                {
                    EntityId = asset.Id,
                    EntityType = EntityType.MediaAsset.ToString(),
                    MediaType = result.DetectedType.ToString(),
                    Pass = "Quick",
                }, ct).ConfigureAwait(false);
                _identityStageDependencies.Signal?.Signal(IdentityPipelineSignalKind.Retail);
            }
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to re-read local metadata for changed same-path file {Path}", filePath);
            return false;
        }
    }
}
