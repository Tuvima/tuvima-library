using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediaEngine.Domain;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Providers.Models;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Providers.Services;

/// <summary>
/// Assigns works to ContentGroup collections based on stable shelf identities.
/// QIDs are preferred when Stage 2 has resolved them; provider-backed keys such
/// as TMDB movie collections and TV show IDs keep shelves stable before Wikidata
/// catches up. Broader franchise/universe relationships remain rollup inputs.
///
/// Which Series a work belongs to is decided by one rule, <see cref="SeriesPlacementRule"/>, from the work's
/// hydrated Wikidata manifests and its retail identity. A Series is its Wikidata Series QID plus its media type, so a
/// book and audiobook with the same series QID share a shelf. The rule is applied the same way every
/// time: a work moves only when the rule's shelf differs from its current one.
///
/// Uses the Series lookup and rule-hash lookups to avoid duplicates and
/// <see cref="ICollectionRepository.AssignWorkToCollectionAsync"/> to set the FK.
/// </summary>
public sealed class CollectionAssignmentService
{
    private readonly ICollectionRepository _collectionRepo;
    private readonly ICanonicalValueRepository _canonicalRepo;
    private readonly ICanonicalValueArrayRepository? _arrayRepo;
    private readonly IWorkRepository _workRepo;
    private readonly ILogger<CollectionAssignmentService> _logger;
    private readonly ISeriesManifestRepository? _manifestRepo;
    private readonly SeriesAmbiguityReviewer? _ambiguityReviewer;
    private readonly ISeriesPlacementRepository? _placementRepo;
    private readonly IVaultLibraryRepository? _vaultLibraries;

    // Per-shelf semaphores serialise concurrent find-or-create calls so two
    // workers cannot race past lookup and both UpsertAsync the same ContentGroup
    // collection. The service is a singleton, so entries are process-lifetime.
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> ShelfLocks = new();

    public CollectionAssignmentService(
        ICollectionRepository collectionRepo,
        ICanonicalValueRepository canonicalRepo,
        IWorkRepository workRepo,
        ILogger<CollectionAssignmentService> logger,
        ICanonicalValueArrayRepository? arrayRepo = null,
        ISeriesManifestRepository? manifestRepo = null,
        SeriesAmbiguityReviewer? ambiguityReviewer = null,
        ISeriesPlacementRepository? placementRepo = null,
        IVaultLibraryRepository? vaultLibraries = null)
    {
        _collectionRepo = collectionRepo;
        _canonicalRepo = canonicalRepo;
        _arrayRepo = arrayRepo;
        _workRepo = workRepo;
        _logger = logger;
        _manifestRepo = manifestRepo;
        _ambiguityReviewer = ambiguityReviewer;
        _placementRepo = placementRepo;
        _vaultLibraries = vaultLibraries;
    }

    /// <summary>
    /// Finds or creates a ContentGroup collection for the work's parent entity
    /// (album, series, show) and assigns the work to it via collection_id FK.
    /// </summary>
    public async Task<CollectionAssignmentResult> AssignAsync(Guid entityId, CancellationToken ct = default)
    {
        var lineage = await _workRepo.GetLineageByAssetAsync(entityId, ct);

        Guid? workId = lineage?.WorkId;
        if (workId is null)
        {
            workId = await _collectionRepo.GetWorkIdByMediaAssetAsync(entityId, ct);
        }

        if (workId is null)
        {
            _logger.LogDebug("CollectionAssignment: no work found for entity {EntityId}", entityId);
            return new CollectionAssignmentResult(
                CollectionAssignmentOutcome.SkippedNoWork,
                entityId,
                Message: "No work found for entity.");
        }

        // A Vault work never joins a shared Series or Universe (Vault sections D35): it is stopped here, before any Series is looked up
        // or created, so nothing about it is written to a shelf other profiles can see.
        if (_vaultLibraries is not null
            && (await _vaultLibraries.IsInVaultAsync(entityId, ct).ConfigureAwait(false)
                || await _vaultLibraries.IsInVaultAsync(workId.Value, ct).ConfigureAwait(false)))
        {
            return new CollectionAssignmentResult(
                CollectionAssignmentOutcome.SkippedNoShelfIdentity,
                entityId,
                workId,
                Message: "Vault items are not placed in shared Series.");
        }

        var existingCollectionId = await _collectionRepo.GetCollectionIdByWorkIdAsync(workId.Value, ct);

        // Stage 3 hierarchy claims are parent-scoped, so TV/music/book items need
        // the root work's canonicals instead of the file asset's canonicals.
        var canonicalEntityId = lineage?.TargetForParentScope ?? workId.Value;
        var canonicals = await _canonicalRepo.GetByEntityAsync(canonicalEntityId, ct);
        var lookup = canonicals.ToDictionary(v => v.Key, v => v.Value, StringComparer.OrdinalIgnoreCase);
        if (canonicalEntityId != entityId)
        {
            var assetCanonicals = await _canonicalRepo.GetByEntityAsync(entityId, ct);
            foreach (var value in assetCanonicals)
            {
                lookup.TryAdd(value.Key, value.Value);
            }
        }

        // The Series the work's claims name: the lineage root first, then every file of the work in file-id order. This is the
        // same set, in the same order, that manifest linking reads, so both paths give the same shelf. (The retail identity
        // above still comes from the one file being assigned.)
        var claimValues = await LoadClaimValuesAsync(canonicalEntityId, entityId, workId.Value, ct).ConfigureAwait(false);

        var mediaType = lineage?.MediaType ?? ResolveMediaType(lookup);
        await MergeArrayBackedRelationshipHintsAsync(lookup, canonicalEntityId, entityId, ct).ConfigureAwait(false);

        // The one placement rule decides the Series: hydrated Wikidata manifests first (with the scope the manifest
        // gives the work), then a retail provider's manifest, then the retail identity from the work's claims.
        // Broader franchise/universe values are relationships on the shelf and become Collections only when
        // multiple shelves share them.
        var retail = ResolveShelfIdentity(lookup, mediaType);
        if (mediaType is MediaType.Books or MediaType.Audiobooks
            && retail?.ProviderKey is { } provisional && provisional.StartsWith("local:", StringComparison.Ordinal))
        {
            // An unverified local series must not cross authors or be used to infer a Wikidata link.
            var author = ValueOrNull(lookup, MetadataFieldConstants.Author);
            var scope = author is null ? $"work:{workId.Value:N}" : $"author:{NormalizeKey(author)}";
            retail = retail with { ProviderKey = $"{provisional}:{scope}" };
            if (_manifestRepo is not null && lookup.ContainsKey(MetadataFieldConstants.SeriesPosition))
            {
                await _manifestRepo.LinkIncomingBookAsync(workId.Value, ct).ConfigureAwait(false);
            }
        }
        var memberships = _manifestRepo is null
            ? []
            : await _manifestRepo.GetMembershipsForWorkAsync(workId.Value, ct).ConfigureAwait(false);
        // A person's locked choice comes first, and the tie-break Series comes from the one shared reader, so the manifest
        // linking pass reads the same value for the same work.
        var held = _placementRepo is null
            ? null
            : await _placementRepo.GetLockAsync(workId.Value, ct).ConfigureAwait(false);
        var decision = SeriesPlacementRule.Decide(new SeriesPlacementInput(
            mediaType.ToString(),
            memberships,
            retail?.ToIdentity(),
            ClaimedSeriesQid: ClaimedSeriesQidReader.Resolve(mediaType.ToString(), claimValues),
            Lock: held));

        if (decision.Basis == SeriesPlacementBasis.PersonChoice)
        {
            // The person already put this work where they want it; nothing automatic moves, clears or re-places it.
            await ResolveAmbiguityAsync(workId.Value, ct).ConfigureAwait(false);
            _logger.LogDebug("CollectionAssignment: work {WorkId} keeps the Series a person chose", workId);
            return decision.ShelfCollectionId is { } chosen
                ? new CollectionAssignmentResult(
                    CollectionAssignmentOutcome.AlreadyAssigned,
                    entityId,
                    workId.Value,
                    chosen,
                    Message: "A person chose this Series.")
                : new CollectionAssignmentResult(
                    CollectionAssignmentOutcome.SkippedNoShelfIdentity,
                    entityId,
                    workId.Value,
                    Message: "A person chose that this work is not in a Series.");
        }

        if (decision.Kind != SeriesPlacementKind.Ambiguous)
        {
            // Placed or unplaced without a tie: any earlier "which Series?" question about this work is answered.
            await ResolveAmbiguityAsync(workId.Value, ct).ConfigureAwait(false);
        }

        if (decision.Kind == SeriesPlacementKind.Ambiguous)
        {
            return await LeaveAmbiguousWorkUnplacedAsync(entityId, workId.Value, existingCollectionId, decision, ct)
                .ConfigureAwait(false);
        }

        if (decision.Kind == SeriesPlacementKind.Unplaced)
        {
            _logger.LogDebug("CollectionAssignment: no shelf identity for work {WorkId}; standalone", workId);
            return new CollectionAssignmentResult(
                CollectionAssignmentOutcome.SkippedNoShelfIdentity,
                entityId,
                workId.Value,
                Message: "No shelf identity found.");
        }

        // The retail identity describes this shelf only when the rule chose it (or chose a manifest of the same Series).
        // A work placed in a Series that its own claims do not name (a collected-content novella listed under the
        // Series through a parent collection) must not write its claims onto that shelf.
        Collection? target = null;
        if (decision.ShelfCollectionId is { } manifestShelfId)
        {
            target = await _collectionRepo.GetByIdAsync(manifestShelfId, ct).ConfigureAwait(false);
        }

        if (target is not null)
        {
            var retailAligned = retail is not null
                && (string.IsNullOrWhiteSpace(retail.Qid)
                    || string.Equals(retail.Qid, target.WikidataQid, StringComparison.OrdinalIgnoreCase));
            var applyRetail = retailAligned
                && string.Equals(decision.Scope, SeriesMembershipScopeNames.MainSequence, StringComparison.OrdinalIgnoreCase);

            return await PlaceOnShelfAsync(
                entityId, workId.Value, existingCollectionId, target, retailAligned ? retail : null,
                mediaType, lookup, decision, applyRetail, createdCollection: false, ct).ConfigureAwait(false);
        }

        if (retail is null)
        {
            _logger.LogDebug("CollectionAssignment: no shelf identity for work {WorkId}; standalone", workId);
            return new CollectionAssignmentResult(
                CollectionAssignmentOutcome.SkippedNoShelfIdentity,
                entityId,
                workId.Value,
                Message: "No shelf identity found.");
        }

        // Find or create the shelf for the retail identity. Serialise on the Series key so two workers cannot race
        // past the lookup and both Upsert a duplicate collection for the same album/show/series.
        var gate = ShelfLocks.GetOrAdd(retail.LockKey, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        Collection collection;
        var createdCollection = false;
        try
        {
            var isBook = mediaType is MediaType.Books or MediaType.Audiobooks;
            var existing = isBook ? null : await FindShelfCollectionAsync(retail, ct);
            if (existing is not null)
            {
                collection = existing;
            }
            else
            {
                // Sanitize the label — fall back to QID if label is just a QID or empty
                var displayName = SanitizeShelfLabel(retail.Label, retail.Qid, retail.ProviderKey);

                collection = new Collection
                {
                    Id = Guid.NewGuid(),
                    DisplayName = displayName,
                    WikidataQid = retail.Qid,
                    RuleHash = retail.ProviderKey,
                    GroupByField = GetGroupByField(retail.MediaType),
                    MediaType = SeriesMediaFamily.Normalize(retail.MediaType.ToString()),
                    CreatedAt = DateTimeOffset.UtcNow,
                };
                collection.RestoreDefinition(
                    CollectionType.ContentGroup,
                    CollectionScope.Library,
                    CollectionResolution.Materialized,
                    CollectionMatchMode.All,
                    CollectionSortDirection.Desc,
                    CollectionUniverseStatus.Unknown);

                if (isBook)
                {
                    (collection, createdCollection) = await _collectionRepo.EnsureBookShelfAsync(collection, workId, ct);
                }
                else
                {
                    await _collectionRepo.UpsertAsync(collection, ct);
                    createdCollection = true;
                }
                if (createdCollection)
                {
                    _logger.LogInformation(
                        "CollectionAssignment: created ContentGroup collection '{Name}' ({Identity}, {MediaType}) for work {WorkId}",
                        collection.DisplayName, retail.Qid ?? retail.ProviderKey, retail.MediaType, workId);
                }
            }

            return await PlaceOnShelfAsync(
                entityId, workId.Value, existingCollectionId, collection, retail,
                mediaType, lookup, decision, applyRetail: true, createdCollection, ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Puts the work on <paramref name="collection"/> (moving it only when that is not already its shelf) and writes
    /// the shelf facts the work's own claims support.
    /// </summary>
    /// <param name="retail">The retail identity to write onto the shelf, or null when the work's claims do not name this shelf.</param>
    /// <param name="applyRetail">Whether the work's sequence totals and provider manifest describe this shelf (main sequence on its own Series).</param>
    private async Task<CollectionAssignmentResult> PlaceOnShelfAsync(
        Guid entityId,
        Guid workId,
        Guid? existingCollectionId,
        Collection collection,
        ShelfIdentity? retail,
        MediaType mediaType,
        Dictionary<string, string> lookup,
        SeriesPlacementDecision decision,
        bool applyRetail,
        bool createdCollection,
        CancellationToken ct)
    {
        await UpgradeCollectionIdentityAsync(collection, retail, mediaType, ct);
        var relationshipsAdded = await EnsureCollectionRelationshipsAsync(collection.Id, lookup, collection.WikidataQid, ct);
        if (applyRetail)
        {
            await EnsureSequenceFactsAsync(collection.Id, mediaType, lookup, ct);
        }

        var identityKey = collection.WikidataQid ?? collection.RuleHash;
        if (existingCollectionId == collection.Id)
        {
            if (applyRetail)
            {
                await UpsertProviderSequenceManifestAsync(collection.Id, lookup, ct);
            }

            _logger.LogDebug(
                "CollectionAssignment: work {WorkId} already assigned to collection {CollectionId}",
                workId,
                collection.Id);
            return new CollectionAssignmentResult(
                CollectionAssignmentOutcome.AlreadyAssigned,
                entityId,
                workId,
                collection.Id,
                RelationshipsAdded: relationshipsAdded,
                IdentityKey: identityKey);
        }

        if (existingCollectionId is not null)
        {
            var from = await _collectionRepo.GetByIdAsync(existingCollectionId.Value, ct);
            _logger.LogInformation(
                "CollectionAssignment: moving work {WorkId} from '{From}' ({FromQid}) to '{To}' ({ToIdentity}): {Reason}",
                workId,
                from?.DisplayName,
                from?.WikidataQid,
                collection.DisplayName,
                identityKey,
                decision.Reason);
        }

        await _collectionRepo.AssignWorkToCollectionAsync(workId, collection.Id, ct);
        if (applyRetail)
        {
            await UpsertProviderSequenceManifestAsync(collection.Id, lookup, ct);
        }

        _logger.LogInformation(
            "CollectionAssignment: assigned work {WorkId} to collection '{CollectionName}' ({Identity}) as {Scope}",
            workId, collection.DisplayName, identityKey, decision.Scope);

        return new CollectionAssignmentResult(
            CollectionAssignmentOutcome.Assigned,
            entityId,
            workId,
            collection.Id,
            CreatedCollection: createdCollection,
            RelationshipsAdded: relationshipsAdded,
            IdentityKey: identityKey);
    }

    /// <summary>
    /// Two Series claim the work equally and nothing separates them: take it off any shelf and ask a person, instead
    /// of guessing.
    /// </summary>
    private async Task<CollectionAssignmentResult> LeaveAmbiguousWorkUnplacedAsync(
        Guid entityId,
        Guid workId,
        Guid? existingCollectionId,
        SeriesPlacementDecision decision,
        CancellationToken ct)
    {
        if (existingCollectionId is not null)
        {
            await _collectionRepo.ClearWorkCollectionAsync(workId, ct).ConfigureAwait(false);
        }

        var detail = _ambiguityReviewer is null
            ? $"Wikidata lists this work in the main sequence of {decision.Candidates.Count} Series and nothing says which one it belongs to."
            : await _ambiguityReviewer.RaiseAsync(workId, decision.Candidates, entityId, ct).ConfigureAwait(false);

        _logger.LogWarning(
            "CollectionAssignment: work {WorkId} is ambiguous between Series {Series}; leaving it unplaced",
            workId,
            string.Join(", ", decision.Candidates.Select(c => c.SeriesQid)));

        return new CollectionAssignmentResult(
            CollectionAssignmentOutcome.SkippedAmbiguousSeries,
            entityId,
            workId,
            Message: detail);
    }

    private async Task<Dictionary<string, string>> LoadClaimValuesAsync(
        Guid rootEntityId,
        Guid assignedFileId,
        Guid workId,
        CancellationToken ct)
    {
        // One query for the work's file list and one batched read of every canonical value: the lineage root first, then the
        // files in file-id order, the same order manifest linking reads. A blank value is no claim (as in linking).
        var fileIds = _placementRepo is null
            ? [assignedFileId]
            : await _placementRepo.GetFileIdsAsync(workId, ct).ConfigureAwait(false);
        var ordered = new[] { rootEntityId }.Concat(fileIds).Distinct().ToList();
        var byEntity = await _canonicalRepo.GetByEntitiesAsync(ordered, ct).ConfigureAwait(false);
        var entities = ordered.Select(id => byEntity.TryGetValue(id, out var values)
            ? values
                .Where(v => !string.IsNullOrWhiteSpace(v.Value)
                    && ClaimedSeriesQidReader.Keys.Contains(v.Key, StringComparer.OrdinalIgnoreCase))
                .Select(v => new KeyValuePair<string, string>(v.Key, v.Value))
            : []);

        return ClaimedSeriesQidReader.Merge(entities);
    }

    private Task ResolveAmbiguityAsync(Guid workId, CancellationToken ct)
        => _ambiguityReviewer is null ? Task.CompletedTask : _ambiguityReviewer.ResolveAsync(workId, ct);

    private async Task<Collection?> FindShelfCollectionAsync(ShelfIdentity shelf, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(shelf.Qid))
        {
            // A Series is its QID plus its media type family: books and audiobooks share one, other media types never do.
            var bySeries = await _collectionRepo.FindSeriesShelfAsync(shelf.Qid, shelf.MediaType.ToString(), ct);
            if (bySeries is not null)
            {
                return bySeries;
            }
        }

        return string.IsNullOrWhiteSpace(shelf.ProviderKey)
            ? null
            : await _collectionRepo.FindByRuleHashAsync(shelf.ProviderKey, ct);
    }

    private async Task UpgradeCollectionIdentityAsync(
        Collection collection,
        ShelfIdentity? shelf,
        MediaType mediaType,
        CancellationToken ct)
    {
        var changed = false;

        if (string.IsNullOrWhiteSpace(collection.MediaType) && mediaType != MediaType.Unknown)
        {
            collection.MediaType = SeriesMediaFamily.Normalize(mediaType.ToString());
            changed = true;
        }

        if (shelf is not null)
        {
            if (!string.IsNullOrWhiteSpace(shelf.Qid)
                && !string.Equals(collection.WikidataQid, shelf.Qid, StringComparison.OrdinalIgnoreCase))
            {
                collection.WikidataQid = shelf.Qid;
                changed = true;
            }

            if (!string.IsNullOrWhiteSpace(shelf.ProviderKey)
                && !(shelf.ProviderKey.StartsWith("local:", StringComparison.Ordinal) && collection.WikidataQid is not null)
                && !string.Equals(collection.RuleHash, shelf.ProviderKey, StringComparison.OrdinalIgnoreCase))
            {
                collection.RuleHash = shelf.ProviderKey;
                changed = true;
            }

            if (string.IsNullOrWhiteSpace(collection.DisplayName) || IsQidLike(collection.DisplayName))
            {
                collection.DisplayName = SanitizeShelfLabel(shelf.Label, shelf.Qid, shelf.ProviderKey);
                changed = true;
            }

            if (string.IsNullOrWhiteSpace(collection.GroupByField))
            {
                collection.GroupByField = GetGroupByField(shelf.MediaType);
                changed = true;
            }
        }

        if (changed)
        {
            await _collectionRepo.UpsertAsync(collection, ct);
        }
    }

    private async Task EnsureSequenceFactsAsync(
        Guid collectionId,
        MediaType mediaType,
        Dictionary<string, string> lookup,
        CancellationToken ct)
    {
        var total = StringHelpers.FirstNonBlank(
            ValueOrNull(lookup, MetadataFieldConstants.SequenceTotal),
            mediaType switch
            {
                MediaType.Music => ValueOrNull(lookup, MetadataFieldConstants.TrackCount),
                MediaType.TV => ValueOrNull(lookup, MetadataFieldConstants.EpisodeCount),
                MediaType.Comics => ValueOrNull(lookup, MetadataFieldConstants.IssueCount),
                _ => null
            })?.Trim();

        if (string.IsNullOrWhiteSpace(total) || !int.TryParse(total, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) || parsed <= 0)
        {
            return;
        }

        var scope = StringHelpers.FirstNonBlank(
            ValueOrNull(lookup, MetadataFieldConstants.SequenceTotalScope),
            SequenceCountScope.MainSequence.ToString())!.Trim();

        var providerId = mediaType switch
        {
            MediaType.Music => WellKnownProviders.AppleApi,
            MediaType.TV when IsTmdbShow(lookup) => WellKnownProviders.Tmdb,
            MediaType.TV => WellKnownProviders.Tvdb,
            MediaType.Movies => WellKnownProviders.Tmdb,
            MediaType.Comics => WellKnownProviders.ComicVine,
            _ => (Guid?)null
        };

        var now = DateTimeOffset.UtcNow;
        await _canonicalRepo.UpsertBatchAsync(
            [
                new CanonicalValue
                {
                    EntityId = collectionId,
                    Key = MetadataFieldConstants.SequenceTotal,
                    Value = parsed.ToString(CultureInfo.InvariantCulture),
                    LastScoredAt = now,
                    WinningProviderId = providerId
                },
                new CanonicalValue
                {
                    EntityId = collectionId,
                    Key = MetadataFieldConstants.SequenceTotalScope,
                    Value = scope,
                    LastScoredAt = now,
                    WinningProviderId = providerId
                }
            ],
            ct);
    }

    private async Task UpsertProviderSequenceManifestAsync(
        Guid collectionId,
        Dictionary<string, string> lookup,
        CancellationToken ct)
    {
        if (_manifestRepo is null
            || !TryGetValue(lookup, MetadataFieldConstants.SequenceManifestJson, out var rawManifest))
        {
            return;
        }

        ProviderSequenceManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<ProviderSequenceManifest>(rawManifest);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "CollectionAssignment: invalid provider sequence manifest for collection {CollectionId}", collectionId);
            return;
        }

        if (manifest is null
            || string.IsNullOrWhiteSpace(manifest.Provider)
            || string.IsNullOrWhiteSpace(manifest.ContainerId)
            || string.IsNullOrWhiteSpace(manifest.ExternalIdKey)
            || manifest.Items.Count == 0)
        {
            return;
        }

        var externalIds = manifest.Items
            .Select(item => item.ExternalId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var ownedByExternalId = await _manifestRepo.FindWorkIdsByExternalIdsAsync(
            manifest.ExternalIdKey,
            externalIds,
            ct).ConfigureAwait(false);

        var now = DateTimeOffset.UtcNow;
        var rows = manifest.Items
            .Where(item => !string.IsNullOrWhiteSpace(item.ExternalId) && !string.IsNullOrWhiteSpace(item.Title))
            .Select((item, index) =>
            {
                var linkedWorkId = ownedByExternalId.TryGetValue(item.ExternalId, out var workIds)
                    ? workIds.FirstOrDefault()
                    : (Guid?)null;
                var parsedOrdinal = double.TryParse(item.Ordinal, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                    ? parsed
                    : (double?)null;

                return new SeriesManifestItemRecord
                {
                    Id = Guid.NewGuid(),
                    CollectionId = collectionId,
                    SeriesQid = manifest.ContainerId,
                    ItemQid = $"{manifest.Provider}:{manifest.ExternalIdKey}:{item.ExternalId}",
                    ItemLabel = item.Title,
                    ItemDescription = item.Description,
                    MediaType = manifest.MediaType,
                    MediaKind = ResolveProviderManifestMediaKind(manifest.MediaType),
                    RawOrdinal = item.Ordinal,
                    ParsedOrdinal = parsedOrdinal,
                    OrdinalScopeQid = manifest.ContainerId,
                    SortOrder = parsedOrdinal ?? index + 1,
                    PublicationDate = item.ReleaseDate,
                    Duration = item.Duration,
                    MembershipScope = ResolveProviderMembershipScope(item.MembershipScope),
                    SourcePropertiesJson = JsonSerializer.Serialize(new[] { $"{manifest.Provider}:sequence-manifest" }),
                    RelationshipsJson = "[]",
                    OrderSource = "ProviderOrdinal",
                    OwnershipState = linkedWorkId.HasValue ? "Owned" : "Missing",
                    LinkedWorkId = linkedWorkId,
                    LastHydratedAt = now,
                    CreatedAt = now,
                    UpdatedAt = now,
                };
            })
            .ToList();

        if (rows.Count == 0)
        {
            return;
        }

        var manifestHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Join('|', rows.Select(row => $"{row.ItemQid}:{row.RawOrdinal}"))))).ToLowerInvariant();
        var hydration = new SeriesManifestHydration
        {
            SeriesQid = manifest.ContainerId,
            CollectionId = collectionId,
            SeriesLabel = manifest.ContainerLabel,
            ManifestSource = manifest.Provider,
            ManifestVersion = "1",
            ManifestHash = manifestHash,
            KnownItemQidsHash = manifestHash,
            WarningsJson = "[]",
            ApiMetadataJson = JsonSerializer.Serialize(new
            {
                containerKind = manifest.ContainerKind ?? "OrderedSeries",
                completeness = manifest.IsAuthoritative ? "Complete" : "Partial",
                expectedTotal = manifest.ExpectedTotal ?? rows.Count,
                expectedTotalKind = manifest.ExpectedTotalKind ?? "manifest_items",
                expectedTotalSource = $"{manifest.Provider}-sequence-manifest",
                expectedTotalConfidence = manifest.IsAuthoritative ? 1.0 : 0.7,
            }),
            LastHydratedAt = now,
            CreatedAt = now,
            UpdatedAt = now,
        };

        await _manifestRepo.UpsertManifestAsync(hydration, rows, ct).ConfigureAwait(false);
        var linked = await _manifestRepo.LinkOwnedWorksWithOutcomeAsync(collectionId, rows, ct).ConfigureAwait(false);
        if (_ambiguityReviewer is not null)
        {
            foreach (var work in linked.Ambiguous)
            {
                await _ambiguityReviewer.RaiseAsync(work.WorkId, work.Candidates, work.WorkId, ct).ConfigureAwait(false);
            }

            // Every other work the linking decided (including works reached through a parent collection) is answered.
            await _ambiguityReviewer.ResolveManyAsync(linked.DecidedWorkIds.ToList(), ct).ConfigureAwait(false);
        }
    }

    /// <summary>The scope the provider's manifest gives an item; main sequence when it gives none.</summary>
    private static string ResolveProviderMembershipScope(string? scope)
        => scope switch
        {
            SeriesMembershipScopeNames.Supplementary => SeriesMembershipScopeNames.Supplementary,
            SeriesMembershipScopeNames.CollectedContent => SeriesMembershipScopeNames.CollectedContent,
            SeriesMembershipScopeNames.BroaderContext => SeriesMembershipScopeNames.BroaderContext,
            SeriesMembershipScopeNames.Unpositioned => SeriesMembershipScopeNames.Unpositioned,
            _ => SeriesMembershipScopeNames.MainSequence,
        };

    private static string ResolveProviderManifestMediaKind(string mediaType)
        => Enum.TryParse<MediaType>(mediaType, true, out var parsed)
            ? parsed switch
            {
                MediaType.Books => "LiteraryWork",
                MediaType.Audiobooks => "Audiobook",
                MediaType.Movies => "Film",
                MediaType.TV => "Television",
                MediaType.Comics => "Comic",
                MediaType.Music => "Music",
                _ => "Unknown",
            }
            : "Unknown";

    private static ShelfIdentity? ResolveShelfIdentity(
        Dictionary<string, string> lookup,
        MediaType mediaType)
    {
        var relationshipKeys = BuildRelationshipKeys(lookup);

        if (mediaType is MediaType.Movies)
        {
            var movieProviderKey = ResolveProviderKey(lookup, mediaType);
            var movieProviderLabel = ResolveProviderLabel(lookup, mediaType);
            if (!string.IsNullOrWhiteSpace(movieProviderKey) && !string.IsNullOrWhiteSpace(movieProviderLabel))
            {
                return new ShelfIdentity(mediaType, movieProviderLabel, null, movieProviderKey, relationshipKeys);
            }
        }

        if (TryGetQid(lookup, "series", out var qid, out var label))
        {
            return new ShelfIdentity(
                mediaType,
                label,
                qid,
                ResolveProviderKey(lookup, mediaType),
                relationshipKeys);
        }

        if (mediaType is MediaType.Comics
            && TryGetValue(lookup, "wikidata_qid", out var rawComicSeriesQid)
            && IsQidLike(RetailHints.NormalizeQid(rawComicSeriesQid)))
        {
            var comicSeriesQid = RetailHints.NormalizeQid(rawComicSeriesQid);
            var comicSeriesLabel = StringHelpers.FirstNonBlank(
                ValueOrNull(lookup, MetadataFieldConstants.Series),
                ValueOrNull(lookup, MetadataFieldConstants.Title),
                comicSeriesQid)?.Trim();

            return new ShelfIdentity(
                mediaType,
                comicSeriesLabel!,
                comicSeriesQid,
                ResolveProviderKey(lookup, mediaType),
                relationshipKeys);
        }

        var providerKey = ResolveProviderKey(lookup, mediaType);
        var providerLabel = ResolveProviderLabel(lookup, mediaType);
        if (!string.IsNullOrWhiteSpace(providerKey) && !string.IsNullOrWhiteSpace(providerLabel))
        {
            return new ShelfIdentity(mediaType, providerLabel, null, providerKey, relationshipKeys);
        }

        var localLabel = ResolveLocalShelfLabel(lookup, mediaType);
        if (string.IsNullOrWhiteSpace(localLabel))
        {
            return null;
        }

        var localKey = $"local:{SeriesMediaFamily.Normalize(mediaType.ToString()).ToLowerInvariant()}:{NormalizeKey(localLabel)}";
        return new ShelfIdentity(mediaType, localLabel, null, localKey, relationshipKeys);
    }

    // A show may have cross-references to both catalogues. Prefer its verified source.
    private static bool IsTmdbShow(Dictionary<string, string> lookup) =>
        TryGetValue(lookup, BridgeIdKeys.TmdbId, out _)
        && (string.Equals(ValueOrNull(lookup, MetadataFieldConstants.IdentityProvider), "tmdb", StringComparison.OrdinalIgnoreCase)
            || (!TryGetValue(lookup, BridgeIdKeys.TvdbId, out _)
                && TryGetValue(lookup, BridgeIdKeys.TmdbEpisodeId, out _)));

    private static string? ResolveProviderKey(Dictionary<string, string> lookup, MediaType mediaType)
    {
        return mediaType switch
        {
            MediaType.Movies when TryGetValue(lookup, "tmdb_collection_id", out var tmdbCollectionId)
                => $"tmdb:collection:{tmdbCollectionId}",
            MediaType.TV when IsTmdbShow(lookup) && TryGetValue(lookup, BridgeIdKeys.TmdbId, out var tmdbTvId)
                => $"tmdb:tv:{tmdbTvId}",
            MediaType.TV when TryGetValue(lookup, BridgeIdKeys.TvdbId, out var tvdbId)
                => $"tvdb:tv:{tvdbId}",
            MediaType.Music when TryGetValue(lookup, BridgeIdKeys.AppleMusicCollectionId, out var appleCollectionId)
                => $"applemusic:album:{appleCollectionId}",
            MediaType.Music when TryGetValue(lookup, BridgeIdKeys.MusicBrainzReleaseGroupId, out var releaseGroupId)
                => $"musicbrainz:release-group:{releaseGroupId}",
            MediaType.Comics when TryGetValue(lookup, BridgeIdKeys.ComicVineVolumeId, out var comicVineVolumeId)
                => $"comicvine:volume:{comicVineVolumeId}",
            _ => null,
        };
    }

    private static string? ResolveProviderLabel(Dictionary<string, string> lookup, MediaType mediaType)
    {
        return mediaType switch
        {
            MediaType.Movies => StringHelpers.FirstNonBlank(
                ValueOrNull(lookup, "tmdb_collection_name"),
                ValueOrNull(lookup, MetadataFieldConstants.Series))?.Trim(),
            MediaType.TV => StringHelpers.FirstNonBlank(
                ValueOrNull(lookup, MetadataFieldConstants.ShowName),
                ValueOrNull(lookup, MetadataFieldConstants.Title),
                ValueOrNull(lookup, MetadataFieldConstants.Series))?.Trim(),
            MediaType.Music => StringHelpers.FirstNonBlank(
                ValueOrNull(lookup, MetadataFieldConstants.Album),
                ValueOrNull(lookup, MetadataFieldConstants.Title))?.Trim(),
            MediaType.Comics => ValueOrNull(lookup, MetadataFieldConstants.Series),
            _ => null,
        };
    }

    private static string? ResolveLocalShelfLabel(Dictionary<string, string> lookup, MediaType mediaType)
    {
        return mediaType switch
        {
            MediaType.TV => StringHelpers.FirstNonBlank(
                ValueOrNull(lookup, MetadataFieldConstants.ShowName),
                ValueOrNull(lookup, MetadataFieldConstants.Series))?.Trim(),
            MediaType.Music => StringHelpers.FirstNonBlank(
                ValueOrNull(lookup, MetadataFieldConstants.Album),
                ValueOrNull(lookup, MetadataFieldConstants.Title))?.Trim(),
            MediaType.Books or MediaType.Audiobooks or MediaType.Comics => ValueOrNull(lookup, MetadataFieldConstants.Series),
            _ => null,
        };
    }

    private static IReadOnlyList<string> BuildRelationshipKeys(Dictionary<string, string> lookup)
    {
        var keys = new List<string>();
        foreach (var claimKey in new[] { "series", "franchise", "fictional_universe", "based_on" })
        {
            if (TryGetQid(lookup, claimKey, out var qid, out _))
            {
                keys.Add($"{claimKey}:{qid}");
            }
        }

        return keys;
    }

    private static MediaType ResolveMediaType(Dictionary<string, string> lookup)
        => Enum.TryParse<MediaType>(ValueOrNull(lookup, MetadataFieldConstants.MediaTypeField), ignoreCase: true, out var mediaType)
            ? mediaType
            : MediaType.Unknown;

    private static string SanitizeShelfLabel(string label, string? qid, string? providerKey)
        => string.IsNullOrWhiteSpace(label) || IsQidLike(label)
            ? StringHelpers.FirstNonBlank(qid, providerKey, "Untitled shelf")!.Trim()
            : label.Trim();

    private static string? GetGroupByField(MediaType mediaType) => mediaType switch
    {
        MediaType.TV => MetadataFieldConstants.ShowName,
        MediaType.Music => MetadataFieldConstants.Album,
        MediaType.Books or MediaType.Audiobooks or MediaType.Comics or MediaType.Movies => MetadataFieldConstants.Series,
        _ => null,
    };

    private static bool TryGetValue(Dictionary<string, string> lookup, string key, out string value)
    {
        value = string.Empty;
        if (!lookup.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        value = raw.Trim();
        return true;
    }

    private static string? ValueOrNull(Dictionary<string, string> lookup, string key)
        => TryGetValue(lookup, key, out var value) ? value : null;

    private static bool IsQidLike(string? value)
        => !string.IsNullOrWhiteSpace(value)
           && value.Length > 1
           && value[0] is 'Q'
           && char.IsDigit(value[1]);

    private static string NormalizeKey(string value)
    {
        var decomposed = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        var previousWasSeparator = false;

        foreach (var ch in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (category == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(ch))
            {
                builder.Append(char.ToLowerInvariant(ch));
                previousWasSeparator = false;
            }
            else if (!previousWasSeparator && builder.Length > 0)
            {
                builder.Append('-');
                previousWasSeparator = true;
            }
        }

        return builder.ToString().Trim('-');
    }

    /// <summary>
    /// Extracts a clean QID and label from canonical values for a given claim key.
    /// Handles URI prefixes and :: suffixes.
    /// </summary>
    private static bool TryGetQid(
        Dictionary<string, string> lookup,
        string claimKey,
        out string qid,
        out string label)
    {
        qid = string.Empty;
        label = string.Empty;

        if (!lookup.TryGetValue($"{claimKey}_qid", out var rawQid) ||
            string.IsNullOrWhiteSpace(rawQid))
        {
            return false;
        }

        // Strip entity URI prefix
        qid = rawQid.Contains('/') ? rawQid.Split('/')[^1] : rawQid;

        // Strip ::Label suffix
        if (qid.Contains("::"))
        {
            qid = qid.Split("::", 2)[0];
        }

        if (string.IsNullOrWhiteSpace(qid))
        {
            return false;
        }

        // Get the label
        if (lookup.TryGetValue(claimKey, out var rawLabel) && !string.IsNullOrWhiteSpace(rawLabel))
        {
            label = rawLabel.Contains("::") ? rawLabel.Split("::", 2)[^1].Trim() : rawLabel.Trim();
        }
        else
        {
            label = qid;
        }

        return true;
    }

    private async Task<int> EnsureCollectionRelationshipsAsync(
        Guid collectionId,
        Dictionary<string, string> lookup,
        string? shelfQid,
        CancellationToken ct)
    {
        var desiredRelationships = BuildCollectionRelationships(collectionId, lookup, shelfQid);
        if (desiredRelationships.Count == 0)
        {
            return 0;
        }

        var existingRelationships = await _collectionRepo.GetRelationshipsAsync(collectionId, ct);
        var missingRelationships = desiredRelationships
            .Where(candidate => !existingRelationships.Any(existing =>
                string.Equals(existing.RelType, candidate.RelType, StringComparison.OrdinalIgnoreCase)
                && string.Equals(existing.RelQid, candidate.RelQid, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (missingRelationships.Count == 0)
        {
            return 0;
        }

        await _collectionRepo.InsertRelationshipsAsync(missingRelationships, ct);

        _logger.LogInformation(
            "CollectionAssignment: added {Count} relationship(s) to collection {CollectionId}",
            missingRelationships.Count,
            collectionId);

        return missingRelationships.Count;
    }

    private static IReadOnlyList<CollectionRelationship> BuildCollectionRelationships(
        Guid collectionId,
        Dictionary<string, string> lookup,
        string? shelfQid)
    {
        var relationships = new List<CollectionRelationship>();
        foreach (var claimKey in new[] { "series", "franchise", "fictional_universe", "based_on" })
        {
            if (!TryGetQid(lookup, claimKey, out var qid, out var label))
            {
                continue;
            }

            // A work listed in a Series through its manifest can carry a different Series claim (a parent collection
            // such as Memory's Legion). That claim is not this shelf's Series, so it is not recorded on it.
            if (claimKey == "series"
                && !string.IsNullOrWhiteSpace(shelfQid)
                && !string.Equals(qid, shelfQid, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            relationships.Add(new CollectionRelationship
            {
                Id = Guid.NewGuid(),
                CollectionId = collectionId,
                RelType = claimKey,
                RelQid = qid,
                RelLabel = label,
                Confidence = 1.0,
                DiscoveredAt = DateTimeOffset.UtcNow,
            });
        }

        return relationships;
    }

    private async Task MergeArrayBackedRelationshipHintsAsync(
        Dictionary<string, string> lookup,
        Guid canonicalEntityId,
        Guid sourceEntityId,
        CancellationToken ct)
    {
        if (_arrayRepo is null)
        {
            return;
        }

        var arraysByEntity = new List<IReadOnlyDictionary<string, IReadOnlyList<CanonicalArrayEntry>>>
        {
            await _arrayRepo.GetAllByEntityAsync(canonicalEntityId, ct).ConfigureAwait(false),
        };
        if (sourceEntityId != canonicalEntityId)
        {
            arraysByEntity.Add(await _arrayRepo.GetAllByEntityAsync(sourceEntityId, ct).ConfigureAwait(false));
        }

        // Ordered P179 facts can be array-only. A single scoped position identifies its own
        // container even when the scalar series label came from the file. Never pick a first
        // QID arbitrarily when the same ordinal belongs to two different sequences.
        if (!TryGetQid(lookup, "series", out _, out _)
            && TryGetValue(lookup, MetadataFieldConstants.SeriesPosition, out var rawPosition)
            && decimal.TryParse(rawPosition, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var position))
        {
            var matches = arraysByEntity.SelectMany(values => values.GetValueOrDefault(MetadataFieldConstants.SeriesPlacement) ?? [])
                .Where(pair => decimal.TryParse(pair.Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)
                    && number == position)
                .Select(pair => UniverseIdentityRule.NormaliseQid(pair.ValueQid)).OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
            if (matches.Length == 1)
            {
                lookup[ClaimedSeriesQidReader.SeriesQidKey] = matches[0];
            }
        }

        // A "fictional universe" or "franchise" value that is one of the work's own characters, places, events or objects
        // is not a Universe. The Work-level narrative root applies the same guard (UniverseIdentityRule), so the shelf and
        // the graph never pick different Universes for the same works.
        var fictionalMembers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var arrays in arraysByEntity)
        {
            foreach (var key in FictionalMemberKeys)
            {
                if (!arrays.TryGetValue(key, out var entries))
                {
                    continue;
                }

                foreach (var qid in entries.Select(entry => UniverseIdentityRule.NormaliseQid(entry.ValueQid)).OfType<string>())
                {
                    fictionalMembers.Add(qid);
                }
            }
        }

        foreach (var arrays in arraysByEntity)
        {
            if (arrays.TryGetValue(MetadataFieldConstants.Author, out var authors) && authors.FirstOrDefault() is { } author)
            {
                lookup.TryAdd(MetadataFieldConstants.Author, author.Value);
            }

            MergeArrayBackedRelationshipHintsForEntity(lookup, arrays, fictionalMembers);
        }

        if (TryGetQid(lookup, "franchise", out var franchiseQid, out _) && fictionalMembers.Contains(franchiseQid))
        {
            lookup.Remove("franchise");
            lookup.Remove("franchise_qid");
        }
    }

    private static readonly string[] FictionalMemberKeys =
    [
        MetadataFieldConstants.Characters,
        MetadataFieldConstants.NarrativeLocation,
        MetadataFieldConstants.NarrativeEvent,
        MetadataFieldConstants.NarrativeObject,
    ];

    private static void MergeArrayBackedRelationshipHintsForEntity(
        Dictionary<string, string> lookup,
        IReadOnlyDictionary<string, IReadOnlyList<CanonicalArrayEntry>> arrays,
        HashSet<string> fictionalMembers)
    {
        // Fictional universe (P1434) is multi-valued, so it lives only in the arrays. The shelf records the same value the
        // Universe rule would choose: the lowest QID that is not one of the work's own fictional members.
        if (arrays.TryGetValue("fictional_universe", out var universeEntries))
        {
            var universe = universeEntries
                .Where(entry => UniverseIdentityRule.NormaliseQid(entry.ValueQid) is { } qid && !fictionalMembers.Contains(qid))
                .OrderBy(entry => UniverseIdentityRule.NormaliseQid(entry.ValueQid)!, Comparer<string>.Create(UniverseIdentityRule.CompareQids))
                .FirstOrDefault();
            if (universe is not null)
            {
                AddArrayHint(lookup, "fictional_universe", universe);
            }
        }

        if (arrays.TryGetValue("based_on", out var basedOnEntries))
        {
            // The lowest QID, as the Universe rule picks among several "based on" values.
            var basedOn = basedOnEntries
                .Where(entry => UniverseIdentityRule.NormaliseQid(entry.ValueQid) is not null)
                .OrderBy(entry => UniverseIdentityRule.NormaliseQid(entry.ValueQid)!, Comparer<string>.Create(UniverseIdentityRule.CompareQids))
                .FirstOrDefault();
            if (basedOn is not null)
            {
                AddArrayHint(lookup, "based_on", basedOn);
            }
        }

        if (arrays.TryGetValue(MetadataFieldConstants.Characters, out var characterEntries))
        {
            var shelfLabel = StringHelpers.FirstNonBlank(
                ValueOrNull(lookup, MetadataFieldConstants.Series),
                ValueOrNull(lookup, MetadataFieldConstants.ShowName),
                ValueOrNull(lookup, MetadataFieldConstants.Title))?.Trim();

            if (!string.IsNullOrWhiteSpace(shelfLabel))
            {
                var matchingShelfCharacter = characterEntries.FirstOrDefault(entry =>
                    !string.IsNullOrWhiteSpace(entry.ValueQid)
                    && string.Equals(NormalizeKey(entry.Value), NormalizeKey(shelfLabel), StringComparison.OrdinalIgnoreCase));

                if (matchingShelfCharacter is not null)
                {
                    AddArrayHint(lookup, "based_on", matchingShelfCharacter);
                }
            }
        }
    }

    private static void AddArrayHint(
        Dictionary<string, string> lookup,
        string claimKey,
        CanonicalArrayEntry entry)
    {
        // The label and the QID always come from the same value: an earlier source wins only when it supplied both.
        if (string.IsNullOrWhiteSpace(entry.ValueQid) || lookup.ContainsKey($"{claimKey}_qid"))
        {
            return;
        }

        lookup[claimKey] = entry.Value;
        lookup.TryAdd($"{claimKey}_qid", entry.ValueQid);
    }
}
