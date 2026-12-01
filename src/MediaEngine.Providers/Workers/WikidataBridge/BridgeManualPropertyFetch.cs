using MediaEngine.Domain;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Providers.Adapters;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Models;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Providers.Workers.WikidataBridge;

/// <summary>Fetches the full Wikidata properties of a Wikidata ID a person chose, outside the normal lookup.</summary>
public sealed class BridgeManualPropertyFetch
{
    private readonly IEnumerable<IExternalMetadataProvider> _providers;
    private readonly ICanonicalValueRepository _canonicalRepo;
    private readonly IWorkRepository _workRepo;
    private readonly BridgeClaimWriter _claimWriter;
    private readonly BridgeStructuredDiscovery _structuredDiscovery;
    private readonly ILogger<WikidataBridgeWorker> _logger;

    public BridgeManualPropertyFetch(
        IEnumerable<IExternalMetadataProvider> providers,
        ICanonicalValueRepository canonicalRepo,
        IWorkRepository workRepo,
        BridgeClaimWriter claimWriter,
        BridgeStructuredDiscovery structuredDiscovery,
        ILogger<WikidataBridgeWorker> logger)
    {
        _providers = providers;
        _canonicalRepo = canonicalRepo;
        _workRepo = workRepo;
        _claimWriter = claimWriter;
        _structuredDiscovery = structuredDiscovery;
        _logger = logger;
    }

    /// <summary>
    /// Fetches full Wikidata properties for an already-resolved QID and persists
    /// claims + canonical values. Called by the synchronous pipeline when the
    /// user manually selects a QID (bypassing normal Stage 2 resolution).
    /// </summary>
    internal async Task FetchAndPersistPropertiesAsync(
        Guid entityId, string qid, string mediaTypeStr, CancellationToken ct)
    {
        if (!Enum.TryParse<MediaType>(mediaTypeStr, true, out var mediaType))
        {
            mediaType = MediaType.Unknown;
        }

        var reconAdapter = _providers
            .OfType<ReconciliationAdapter>()
            .FirstOrDefault();

        if (reconAdapter is null)
        {
            _logger.LogWarning("No ReconciliationAdapter available — cannot fetch properties for QID {Qid}", qid);
            return;
        }

        var canonicals = await _canonicalRepo.GetByEntityAsync(entityId, ct);
        var titleHint = canonicals
            .FirstOrDefault(c => string.Equals(c.Key, MetadataFieldConstants.Title,
                StringComparison.OrdinalIgnoreCase))?.Value;
        var languageHint = canonicals
            .FirstOrDefault(c => string.Equals(c.Key, MetadataFieldConstants.Language,
                StringComparison.OrdinalIgnoreCase))?.Value;

        try
        {
            var fullClaims = await reconAdapter.FetchAsync(
                new ProviderLookupRequest
                {
                    EntityId = entityId,
                    EntityType = EntityType.MediaAsset,
                    MediaType = mediaType,
                    Title = titleHint,
                    PreResolvedQid = qid,
                    FileLanguage = languageHint,
                    HydrationPass = HydrationPass.Universe,
                }, ct);

            WorkLineage? lineage = null;
            if (fullClaims.Count > 0)
            {
                // Phase 3c: lineage-aware persist for the manual-QID flow.
                try { lineage = await _workRepo.GetLineageByAssetAsync(entityId, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogDebug(ex,
                        "Phase 3c: lineage lookup failed for asset {EntityId} (manual QID {Qid}) — parent mirror skipped",
                        entityId, qid);
                }

                await _claimWriter.PersistAndScoreWithLineageAsync(
                    entityId, fullClaims, reconAdapter.ProviderId, lineage, ct);
            }

            await _structuredDiscovery.MarkStructuredDiscoveryObservedAsync(entityId, lineage, mediaType, fullClaims, ct)
                .ConfigureAwait(false);

            _logger.LogInformation(
                "Fetched {Count} Wikidata properties for QID {Qid} (entity {EntityId})",
                fullClaims.Count, qid, entityId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "Full property fetch failed for QID {Qid} (entity {EntityId})",
                qid, entityId);
        }
    }
}
