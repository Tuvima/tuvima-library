using MediaEngine.Domain.Contracts;
using MediaEngine.Intelligence.Contracts;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Services;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Providers.Workers.WikidataBridge;

/// <summary>The one place the matcher writes and scores the claims Wikidata gives back.</summary>
public sealed class BridgeClaimWriter
{
    private readonly IMetadataClaimRepository _claimRepo;
    private readonly ICanonicalValueRepository _canonicalRepo;
    private readonly IScoringEngine _scoringEngine;
    private readonly IConfigurationLoader _configLoader;
    private readonly IEnumerable<IExternalMetadataProvider> _providers;
    private readonly ICanonicalValueArrayRepository _arrayRepo;
    private readonly ILogger<WikidataBridgeWorker> _logger;

    public BridgeClaimWriter(
        IMetadataClaimRepository claimRepo,
        ICanonicalValueRepository canonicalRepo,
        IScoringEngine scoringEngine,
        IConfigurationLoader configLoader,
        IEnumerable<IExternalMetadataProvider> providers,
        ICanonicalValueArrayRepository arrayRepo,
        ILogger<WikidataBridgeWorker> logger)
    {
        _claimRepo = claimRepo;
        _canonicalRepo = canonicalRepo;
        _scoringEngine = scoringEngine;
        _configLoader = configLoader;
        _providers = providers;
        _arrayRepo = arrayRepo;
        _logger = logger;
    }

    /// <summary>Writes the claims as the item's own and, through its lineage, the parent Work's, and scores them.</summary>
    internal Task PersistAndScoreWithLineageAsync(
        Guid entityId,
        IReadOnlyList<ProviderClaim> claims,
        Guid providerId,
        WorkLineage? lineage,
        CancellationToken ct) =>
        ScoringHelper.PersistAndScoreWithLineageAsync(
            entityId, claims, providerId, lineage,
            _claimRepo, _canonicalRepo, _scoringEngine, _configLoader, _providers, ct,
            arrayRepo: _arrayRepo, logger: _logger);
}
