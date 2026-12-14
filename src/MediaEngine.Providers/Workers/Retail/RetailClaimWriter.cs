using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MediaEngine.Contracts.Review;
using MediaEngine.Domain;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Jobs;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Intelligence.Contracts;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using static MediaEngine.Providers.Workers.Retail.RetailAttemptRules;
using static MediaEngine.Providers.Workers.Retail.RetailCandidateRules;

namespace MediaEngine.Providers.Workers.Retail;

/// <summary>
/// Writes what a retail provider reported: the claims and their scores, the bridge ids, the Work identifiers and the identity-provider record, under the shared parent lock where siblings report the same parent.
/// </summary>
public sealed class RetailClaimWriter
{
    private readonly IMetadataClaimRepository _claimRepo;
    private readonly ICanonicalValueRepository _canonicalRepo;
    private readonly ICanonicalValueArrayRepository _arrayRepo;
    private readonly IScoringEngine _scoringEngine;
    private readonly IConfigurationLoader _configLoader;
    private readonly IEnumerable<IExternalMetadataProvider> _providers;
    private readonly IBridgeIdRepository _bridgeIdRepo;
    private readonly WorkClaimRouter _claimRouter;
    private readonly IWorkRepository _workRepo;
    private readonly ILogger<RetailMatchWorker> _logger;

    public RetailClaimWriter(
        IMetadataClaimRepository claimRepo,
        ICanonicalValueRepository canonicalRepo,
        ICanonicalValueArrayRepository arrayRepo,
        IScoringEngine scoringEngine,
        IConfigurationLoader configLoader,
        IEnumerable<IExternalMetadataProvider> providers,
        IBridgeIdRepository bridgeIdRepo,
        WorkClaimRouter claimRouter,
        IWorkRepository workRepo,
        ILogger<RetailMatchWorker> logger)
    {
        _claimRepo = claimRepo;
        _canonicalRepo = canonicalRepo;
        _arrayRepo = arrayRepo;
        _scoringEngine = scoringEngine;
        _configLoader = configLoader;
        _providers = providers;
        _bridgeIdRepo = bridgeIdRepo;
        _claimRouter = claimRouter;
        _workRepo = workRepo;
        _logger = logger;
    }

    /// <summary>
    /// Writes one provider attempt's claims, bridge ids and Work identifiers for a single item. Siblings (an album's tracks) report their
    /// shared parent's identity in parallel jobs: comparing with the stored reports and writing claims, bridge ids and external identifiers
    /// happen under one per-parent lock, so the agreed identity is what lands. Returns the claims as written. When
    /// <paramref name="sequentialBridgeIds"/> is given, the written bridge ids are added to it for the next provider, still under the lock.
    /// </summary>
    internal async Task<IReadOnlyList<ProviderClaim>> PersistAttemptClaimsAsync(
        IdentityJob job,
        IReadOnlyList<ProviderClaim> claims,
        IExternalMetadataProvider provider,
        WorkLineage? lineage,
        Dictionary<string, string>? sequentialBridgeIds,
        CancellationToken ct)
    {
        using var parentLock = await SharedParentIdentity.AcquireForLineageAsync(lineage, ct).ConfigureAwait(false);

        // Preserve the original provider order only when separate credits on this file
        // independently name exactly the same people. Never split a band or pen name on '&'.
        if (provider.ProviderId == WellKnownProviders.AppleApi && job.MediaType == nameof(MediaType.Books)
            && claims.Any(c => c.Key == MetadataFieldConstants.Author && c.Value.Contains(" & ", StringComparison.Ordinal)))
        {
            var authors = await _arrayRepo.GetValuesAsync(job.EntityId, MetadataFieldConstants.Author, ct);
            claims = SeparateAuthors(claims, authors);
        }

        // Phase 3c: pass lineage so parent-scope claims mirror
        // onto the parent Work (book series → series Work,
        // audiobook series → series Work, etc.).
        var written = await ScoringHelper.PersistAndScoreWithLineageDetailedAsync(
            job.EntityId, claims, provider.ProviderId, lineage,
            _claimRepo, _canonicalRepo, _scoringEngine, _configLoader, _providers, ct,
            arrayRepo: _arrayRepo, logger: _logger);
        claims = written.Claims;

        // Extract bridge IDs for Stage 2
        var bridgeEntries = claims
            .Where(c => BridgeIdHelper.IsBridgeId(c.Key) && !string.IsNullOrWhiteSpace(c.Value))
            .Select(c => new BridgeIdEntry
            {
                EntityId = ResolveBridgeIdEntityId(lineage, job.EntityId, c.Key),
                IdType = c.Key,
                IdValue = c.Value,
                ProviderId = provider.ProviderId.ToString(),
            }).ToList();

        if (bridgeEntries.Count > 0)
        {
            await _bridgeIdRepo.UpsertBatchAsync(bridgeEntries, ct);
        }

        // Phase 3b: also write provider bridge IDs to the appropriate
        // Work's external_identifiers JSON. Track-level IDs land on
        // the asset's own Work; album/show/series-level IDs land on
        // the parent. WriteExternalIdentifiersAsync is no-overwrite,
        // so re-running this for sibling tracks of the same album
        // is harmless; a report that replaced the parent's identity
        // overwrites the parent's ids with its own.
        if (lineage is not null && bridgeEntries.Count > 0)
        {
            var bridgeDict = bridgeEntries
                .GroupBy(b => b.IdType, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().IdValue,
                    StringComparer.OrdinalIgnoreCase);

            var (forParent, forSelf) = _claimRouter.SplitBridgeIds(lineage, bridgeDict);

            if (forParent.Count > 0)
            {
                await _workRepo.WriteExternalIdentifiersAsync(
                    lineage.TargetForParentScope, forParent, ct, overwrite: written.ParentIdentityReplaced);
            }

            if (forSelf.Count > 0)
            {
                await _workRepo.WriteExternalIdentifiersAsync(
                    lineage.TargetForSelfScope, forSelf, ct);
            }
        }

        // Sequential: accumulate bridge IDs for next provider
        if (sequentialBridgeIds is not null)
        {
            foreach (var c in claims.Where(c => BridgeIdHelper.IsBridgeId(c.Key)))
            {
                sequentialBridgeIds.TryAdd(c.Key, c.Value);
            }
        }

        return claims;
    }

    /// <summary>
    /// Writes one provider report and its bridge ids for a grouped (album, season) match. Siblings report their
    /// shared parent in parallel groups, so the write and the bridge ids happen under the parent's lock and use
    /// the claims as written (<see cref="SharedParentIdentity"/>), keeping the parent's bridge row on its agreed
    /// identity.
    /// </summary>
    internal async Task PersistClaimsAndBridgeIdsAsync(
        Guid entityId,
        IReadOnlyList<ProviderClaim> claims,
        Guid providerId,
        WorkLineage? lineage,
        CancellationToken ct)
    {
        using var parentLock = await SharedParentIdentity.AcquireForLineageAsync(lineage, ct).ConfigureAwait(false);

        var written = await ScoringHelper.PersistAndScoreWithLineageDetailedAsync(
            entityId, claims, providerId, lineage,
            _claimRepo, _canonicalRepo, _scoringEngine, _configLoader, _providers, ct,
            arrayRepo: _arrayRepo, logger: _logger).ConfigureAwait(false);

        var bridgeEntries = written.Claims
            .Where(c => BridgeIdHelper.IsBridgeId(c.Key) && !string.IsNullOrWhiteSpace(c.Value))
            .Select(c => new BridgeIdEntry
            {
                EntityId = ResolveBridgeIdEntityId(lineage, entityId, c.Key),
                IdType = c.Key,
                IdValue = c.Value,
                ProviderId = providerId.ToString(),
            }).ToList();

        if (bridgeEntries.Count > 0)
        {
            await _bridgeIdRepo.UpsertBatchAsync(bridgeEntries, ct).ConfigureAwait(false);
        }
    }

    private static Guid ResolveBridgeIdEntityId(WorkLineage? lineage, Guid assetId, string key)
    {
        if (lineage is null)
        {
            return assetId;
        }

        return ClaimScopeCatalog.IsParentScoped(key, lineage.MediaType)
            ? lineage.TargetForParentScope
            : lineage.TargetForSelfScope;
    }

    internal static IReadOnlyList<ProviderClaim> SeparateAuthors(IReadOnlyList<ProviderClaim> claims,
        IReadOnlyList<CanonicalArrayEntry> authors)
    {
        var credits = claims.Where(c => c.Key == MetadataFieldConstants.Author).ToArray();
        if (credits.Length != 1 || authors.Count < 2)
        {
            return claims;
        }

        var parts = credits[0].Value.Split(" & ", StringSplitOptions.TrimEntries);
        if (parts.Length != authors.Count || parts.Distinct(StringComparer.OrdinalIgnoreCase).Count() != parts.Length
            || !parts.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(authors.Select(a => a.Value.Trim())))
        {
            return claims;
        }

        return claims.Where(c => c.Key != MetadataFieldConstants.Author)
            .Concat(parts.Select(name => credits[0] with { Value = name })).ToList();
    }

    internal async Task PersistProviderProvenanceAsync(
        Guid entityId,
        string identityProvider,
        IReadOnlyCollection<string> enrichmentProviders,
        CancellationToken ct)
    {
        await _canonicalRepo.UpsertBatchAsync(
        [
            new CanonicalValue
            {
                EntityId = entityId,
                Key = MetadataFieldConstants.IdentityProvider,
                Value = identityProvider,
                LastScoredAt = DateTimeOffset.UtcNow,
            },
        ], ct).ConfigureAwait(false);

        var entries = enrichmentProviders
            .OrderBy(provider => provider, StringComparer.OrdinalIgnoreCase)
            .Select((provider, ordinal) => new CanonicalArrayEntry
            {
                Ordinal = ordinal,
                Value = provider,
            })
            .ToList();
        await _arrayRepo.SetValuesAsync(
            entityId,
            MetadataFieldConstants.EnrichmentProviders,
            entries,
            ct).ConfigureAwait(false);
    }
}
