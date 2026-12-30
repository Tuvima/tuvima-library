using MediaEngine.Domain;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Models;
using MediaEngine.Providers.Services;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Providers.Workers;

/// <summary>
/// Resolves narrative root, extracts fictional-entity QIDs from canonicals,
/// and dispatches to <see cref="IRecursiveFictionalEntityService"/> for enrichment.
///
/// Extracted from <c>HydrationPipelineService.RunFictionalEntityEnrichmentAsync</c>.
/// </summary>
public sealed class FictionalEntityWorker
{
    private readonly INarrativeRootResolver _narrativeRootResolver;
    private readonly IRecursiveFictionalEntityService _fictionalEntityService;
    private readonly ICanonicalValueRepository _canonicalRepo;
    private readonly ICanonicalValueArrayRepository _canonicalArrayRepo;
    private readonly IWorkRepository _workRepo;
    private readonly ILogger<FictionalEntityWorker> _logger;
    private readonly IExternalLookupGuard? _lookupGuard;
    private readonly IVaultLibraryRepository? _vault;

    public FictionalEntityWorker(
        INarrativeRootResolver narrativeRootResolver,
        IRecursiveFictionalEntityService fictionalEntityService,
        ICanonicalValueRepository canonicalRepo,
        ICanonicalValueArrayRepository canonicalArrayRepo,
        IWorkRepository workRepo,
        ILogger<FictionalEntityWorker> logger,
        IExternalLookupGuard? lookupGuard = null,
        IVaultLibraryRepository? vault = null)
    {
        _lookupGuard = lookupGuard;
        _vault = vault;
        _narrativeRootResolver = narrativeRootResolver;
        _fictionalEntityService = fictionalEntityService;
        _canonicalRepo = canonicalRepo;
        _canonicalArrayRepo = canonicalArrayRepo;
        _workRepo = workRepo;
        _logger = logger;
    }

    /// <summary>
    /// Resolves the narrative root for the entity, extracts fictional entity
    /// references (characters, locations, events, and objects) from canonicals,
    /// and enriches them.
    /// </summary>
    public async Task EnrichAsync(Guid entityId, string workQid, CancellationToken ct)
    {
        if (await _lookupGuard.RefusesAsync(entityId, _logger, "Fictional entity lookup", ct).ConfigureAwait(false))
        {
            return;
        }

        var lineage = await _workRepo.GetLineageByAssetAsync(entityId, ct);
        // A series cast is not an appearance in each child. Read the individual title's
        // claims, even when its shelf supplies the narrative root.
        var canonicalEntityId = lineage?.MediaType == MediaEngine.Domain.Enums.MediaType.TV
            ? lineage.TargetForParentScope : lineage?.WorkId ?? entityId;
        if (_vault is not null && await _vault.IsInVaultAsync(canonicalEntityId, ct))
        {
            return;
        }
        var canonicals = await _canonicalRepo.GetByEntityAsync(canonicalEntityId, ct);
        if (lineage is not null && canonicalEntityId != lineage.WorkId)
        {
            var showQid = canonicals.FirstOrDefault(c => c.Key == "wikidata_qid")?.Value;
            if (string.IsNullOrWhiteSpace(showQid))
            {
                return;
            }
            workQid = showQid;
        }
        var canonicalArrays = await _canonicalArrayRepo.GetAllByEntityAsync(canonicalEntityId, ct);

        // 1. Resolve narrative root
        var narrativeRoot = await _narrativeRootResolver.ResolveAsync(canonicalEntityId, ct);
        if (narrativeRoot is null && lineage is not null && lineage.RootParentWorkId != canonicalEntityId)
        {
            narrativeRoot = await _narrativeRootResolver.ResolveAsync(lineage.RootParentWorkId, ct);
        }

        // 2. Extract fictional entity references from canonicals
        var entityRefs = ExtractFictionalEntityReferences(canonicals, canonicalArrays);
        if (narrativeRoot is null)
        {
            // A setting or character can belong directly to a standalone title.
            // Never use the title, a character or a place as a substitute universe.
            if (lineage is null || canonicalEntityId != lineage.WorkId
                || lineage.MatchedTitleQid != workQid || !IsItem(workQid))
            {
                return;
            }
            var file = await _canonicalRepo.GetByEntityAsync(entityId, ct);
            if (!file.Any(c => c.Key == "wikidata_qid" && c.Value == workQid && !c.IsConflicted && !c.NeedsReview)
                || file.Concat(canonicals).Any(c => c.Key == "wikidata_qid_scope" &&
                    !string.Equals(c.Value, "work", StringComparison.OrdinalIgnoreCase)
                    || c.Key == "edition_qid" && c.Value == workQid))
            {
                return;
            }
            entityRefs = entityRefs.Where(r => IsItem(r.WikidataQid) && r.WikidataQid != workQid).ToArray();
        }
        if (entityRefs.Count == 0)
        {
            _logger.LogDebug("No fictional entity references found for entity {Id}", entityId);
            return;
        }

        // 3. Enrich
        var workLabel = canonicals
            .FirstOrDefault(c => string.Equals(c.Key, MetadataFieldConstants.Title,
                StringComparison.OrdinalIgnoreCase))?.Value;

        _logger.LogInformation(
            "Fictional entity enrichment: {Count} entities for work '{Title}' (QID={Qid}) " +
            "in universe '{Universe}'",
            entityRefs.Count, workLabel ?? "(unknown)", workQid,
            narrativeRoot?.Label ?? "(title only)");

        await _fictionalEntityService.EnrichAsync(
            workQid, workLabel,
            narrativeRoot?.Qid, narrativeRoot?.Label,
            entityRefs, ct);
    }

    private static bool IsItem(string id) =>
        id.Length > 1 && id[0] == 'Q' && id[1] != '0' && id.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0;

    public static bool HasTitleReferences(string workQid, IReadOnlyList<CanonicalValue> values,
        IReadOnlyDictionary<string, IReadOnlyList<CanonicalArrayEntry>> arrays) =>
        IsItem(workQid) && ExtractFictionalEntityReferences(values, arrays)
            .Any(r => IsItem(r.WikidataQid) && r.WikidataQid != workQid);

    private static IReadOnlyList<FictionalEntityReference> ExtractFictionalEntityReferences(
        IReadOnlyList<CanonicalValue> canonicals,
        IReadOnlyDictionary<string, IReadOnlyList<CanonicalArrayEntry>> canonicalArrays)
    {
        var refs = new List<FictionalEntityReference>();
        AddArrayReferences(
            refs,
            canonicalArrays,
            MetadataFieldConstants.Characters,
            "Character");
        AddArrayReferences(
            refs,
            canonicalArrays,
            MetadataFieldConstants.NarrativeLocation,
            "Location");
        AddArrayReferences(refs, canonicalArrays, MetadataFieldConstants.NarrativeEvent, FictionalEntityType.Event);
        AddArrayReferences(refs, canonicalArrays, MetadataFieldConstants.NarrativeObject, FictionalEntityType.Object);

        var entityKeys = new Dictionary<string, (string LabelKey, string EntitySubType)>(
            StringComparer.OrdinalIgnoreCase)
        {
            ["characters_qid"] = ("characters", "Character"),
            ["narrative_location_qid"] = ("narrative_location", "Location"),
            [$"{MetadataFieldConstants.NarrativeEvent}_qid"] = (MetadataFieldConstants.NarrativeEvent, FictionalEntityType.Event),
            [$"{MetadataFieldConstants.NarrativeObject}_qid"] = (MetadataFieldConstants.NarrativeObject, FictionalEntityType.Object),
        };

        foreach (var (qidKey, (labelKey, entitySubType)) in entityKeys)
        {
            var qidValue = canonicals
                .FirstOrDefault(c => !c.IsConflicted && !c.NeedsReview &&
                    string.Equals(c.Key, qidKey, StringComparison.OrdinalIgnoreCase))
                ?.Value;

            if (string.IsNullOrWhiteSpace(qidValue))
            {
                continue;
            }

            var qidParts = qidValue.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var labelParts = canonicals
                .FirstOrDefault(c => string.Equals(c.Key, labelKey, StringComparison.OrdinalIgnoreCase))
                ?.Value
                ?.Split(';', StringSplitOptions.TrimEntries) ?? [];

            for (var i = 0; i < qidParts.Length; i++)
            {
                var qidPart = qidParts[i].Trim();
                var segments = qidPart.Split("::", 2);
                var qid = segments[0];

                if (!qid.StartsWith('Q'))
                {
                    continue;
                }

                var label = segments.Length > 1 && !string.IsNullOrWhiteSpace(segments[1])
                    ? segments[1].Trim()
                    : labelParts.Length == qidParts.Length ? labelParts[i] : string.Empty;

                refs.Add(new FictionalEntityReference(qid, label, entitySubType));
            }
        }

        return refs;
    }

    private static void AddArrayReferences(
        List<FictionalEntityReference> refs,
        IReadOnlyDictionary<string, IReadOnlyList<CanonicalArrayEntry>> canonicalArrays,
        string key,
        string entitySubType)
    {
        if (!canonicalArrays.TryGetValue(key, out var entries))
        {
            return;
        }

        foreach (var entry in entries)
        {
            var qid = entry.ValueQid;
            if (string.IsNullOrWhiteSpace(qid) || !qid.StartsWith('Q'))
            {
                continue;
            }

            refs.Add(new FictionalEntityReference(qid, entry.Value, entitySubType));
        }
    }
}
