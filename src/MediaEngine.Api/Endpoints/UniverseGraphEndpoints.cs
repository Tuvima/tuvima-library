using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Artwork;
using MediaEngine.Api.Services.Display;
using MediaEngine.Api.Services.EditSession;
using MediaEngine.Api.Services.ReadServices;
using MediaEngine.Application.Artwork;
using MediaEngine.Application.ReadServices;
using MediaEngine.Contracts.Universe;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;
using static MediaEngine.Application.ReadServices.UniverseConnectionsReadService;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// Universe graph API endpoints — serves Cytoscape.js-ready JSON for the
/// fictional universe relationship graph.
///
/// <list type="bullet">
/// <item><c>GET /universes</c> — list all known narrative roots</item>
/// <item><c>GET /universe/{qid}</c> — universe detail with entity counts</item>
/// <item><c>GET /universe/{qid}/graph</c> — full graph: nodes + edges</item>
/// </list>
/// </summary>
public static class UniverseGraphEndpoints
{
    public static IEndpointRouteBuilder MapUniverseGraphEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/")
                       .WithTags("Universe Graph");

        // GET /universes — list all known narrative roots.
        group.MapGet("/universes", async (
            INarrativeRootRepository rootRepo,
            IFictionalEntityRepository entityRepo,
            IEntityRelationshipRepository relRepo,
            UniverseConnectionsReadService connections,
            IProfileRepository profiles,
            HttpContext httpContext,
            CatalogueResourceAuthorizationService resourceAuthorization,
            CancellationToken ct) =>
        {
            var roots = await rootRepo.ListAllAsync(ct);
            var visibleWorkQids = await connections.LoadVisibleWorkQidsAsync(ct);
            var viewer = await ActiveProfileResolver.ResolveActiveProfileAsync(httpContext, profiles, ct);
            var results = new List<UniverseListItemDto>();
            foreach (var root in roots)
            {
                if (await resourceAuthorization.EvaluateQidAsync(
                        httpContext,
                        root.Qid,
                        ApplicationPermissionIds.LibraryRead,
                        ct) != CatalogueResourceAccess.Allowed)
                {
                    continue;
                }

                var scope = await LoadVisibleUniverseScopeAsync(
                    root.Qid, entityRepo, visibleWorkQids, ct);
                var entities = scope.Entities;
                // A character the profile has not reached is not counted.
                var listVisibility = await connections.EvaluateCharactersAsync(scope, viewer, ct);
                var entityQids = entities.Select(e => e.WikidataQid).ToHashSet(StringComparer.OrdinalIgnoreCase);
                IReadOnlyList<MediaEngine.Domain.Entities.EntityRelationship> relationships =
                    entityQids.Count == 0
                        ? []
                        : await relRepo.GetByUniverseAsync(entityQids, ct);

                results.Add(new UniverseListItemDto(
                    qid: root.Qid,
                    label: root.Label,
                    level: root.Level,
                    parent_qid: root.ParentQid,
                    entity_count: entities.Count,
                    character_count: entities.Count(e => e.EntitySubType == "Character" && !IsHidden(listVisibility, e)),
                    location_count: entities.Count(e => e.EntitySubType == "Location"),
                    organization_count: entities.Count(e => e.EntitySubType == "Organization"),
                    event_count: entities.Count(e => e.EntitySubType == "Event"),
                    relationship_count: relationships.Count,
                    has_graph: entities.Count > 0 && relationships.Count > 0,
                    enrichment_status: entities.Count == 0
                        ? "Enrichment pending"
                        : relationships.Count == 0
                            ? "Partial"
                            : "Live"));
            }

            return Results.Ok(results);
        })
        .Produces<List<UniverseListItemDto>>(StatusCodes.Status200OK)
        .RequireClientScope(ApplicationPermissionIds.LibraryRead.Value);

        // GET /universe/{qid} — universe detail with entity counts.
        group.MapGet("/universe/{qid}", async (
            string qid,
            INarrativeRootRepository rootRepo,
            IFictionalEntityRepository entityRepo,
            IEntityRelationshipRepository relRepo,
            UniverseConnectionsReadService connections,
            HttpContext http,
            IProfileRepository profiles,
            CancellationToken ct) =>
        {
            var root = await rootRepo.FindByQidAsync(qid, ct);
            if (root is null)
            {
                return ApiErrors.NotFound($"Narrative root '{qid}' not found.");
            }

            var visibleWorkQids = await connections.LoadVisibleWorkQidsAsync(ct);
            var detailScope = await LoadVisibleUniverseScopeAsync(qid, entityRepo, visibleWorkQids, ct);
            var entities = detailScope.Entities;
            // A character the profile has not reached is not counted.
            var detailVisibility = await connections.EvaluateCharactersAsync(
                detailScope, await ActiveProfileResolver.ResolveActiveProfileAsync(http, profiles, ct), ct);
            var entityQids = entities.Select(e => e.WikidataQid).ToHashSet();
            var relationships = await relRepo.GetByUniverseAsync(entityQids, ct);

            return Results.Ok(new UniverseDetailResponse(
                universe: new UniverseDetailRef(qid: root.Qid, label: root.Label, level: root.Level),
                entity_count: entities.Count,
                character_count: entities.Count(e => e.EntitySubType == "Character" && !IsHidden(detailVisibility, e)),
                location_count: entities.Count(e => e.EntitySubType == "Location"),
                organization_count: entities.Count(e => e.EntitySubType == "Organization"),
                relationship_count: relationships.Count));
        })
        .Produces<UniverseDetailResponse>(StatusCodes.Status200OK)
        .RequireClientScope(ApplicationPermissionIds.LibraryRead.Value)
        .RequireCatalogueQidAccess(ApplicationPermissionIds.LibraryRead);

        // GET /universe/{qid}/overview — the one read behind the Dashboard's Universe page.
        group.MapGet("/universe/{qid}/overview", async (
            string qid,
            HttpContext http,
            IProfileRepository profiles,
            UniversePageReadService pages,
            CancellationToken ct) =>
        {
            var profile = await ActiveProfileResolver.ResolveActiveProfileAsync(http, profiles, ct);
            var page = await pages.LoadAsync(qid, profile, ct);
            return page is null
                ? ApiErrors.NotFound(CollectionClientEndpoints.NotFoundDetail)
                : Results.Ok(page);
        })
        .WithName("GetUniverseOverview")
        .WithSummary("Returns one Universe's page: shelves, standalone works, missing entries, enrichment state and graph size, limited to what the active profile may see.")
        .Produces<UniversePageDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ApplicationPermissionIds.LibraryRead.Value)
        .RequireCatalogueQidAccess(ApplicationPermissionIds.LibraryRead);

        // GET /universe/{qid}/things/{id} — one thing of a Universe on its own page (Universe contents spec 4.2).
        group.MapGet("/universe/{qid}/things/{id:guid}", async (
            string qid,
            Guid id,
            HttpContext http,
            IProfileRepository profiles,
            UniverseClientReadService universes,
            UniverseContentsReadService contents,
            CancellationToken ct) =>
        {
            var profile = await ActiveProfileResolver.ResolveActiveProfileAsync(http, profiles, ct);
            var visibleWorkQids = await universes.LoadVisibleWorkQidsAsync(ct);
            var thing = await contents.BuildThingAsync(qid, id, visibleWorkQids, profile, ct);
            return thing is null
                ? ApiErrors.NotFound(CollectionClientEndpoints.NotFoundDetail)
                : Results.Ok(thing);
        })
        .WithName("GetUniverseThing")
        .WithSummary("Returns one thing of a Universe (a character, faction, place, event, object, species or concept) with its pictures, where it appears and what it is connected to, limited to what the active profile may see.")
        .Produces<UniverseThingDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ApplicationPermissionIds.LibraryRead.Value)
        .RequireCatalogueQidAccess(ApplicationPermissionIds.LibraryRead);

        // GET /universe/{qid}/lore-delta — check for Wikidata revision changes.
        group.MapGet("/universe/{qid}/lore-delta", async (
            string qid,
            ILoreDeltaService loreDeltaService,
            CancellationToken ct) =>
        {
            var results = await loreDeltaService.CheckForUpdatesAsync(qid, ct);
            return Results.Ok(results.Select(MapLoreDelta).ToList());
        })
        .Produces<IReadOnlyList<UniverseLoreDeltaResponse>>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataEnrichmentRead)
        .RequireCatalogueQidAccess(ApplicationPermissionIds.MetadataEnrichmentRead);

        // GET /universe/{qid}/graph — Cytoscape.js-ready JSON: { universe, nodes[], edges[] }
        group.MapGet("/universe/{qid}/graph", async (
            string qid,
            string? types,
            string? work,
            string? center,
            int? depth,
            int? timeline_year,
            bool? include_supplemental_lore,
            HttpContext http,
            IProfileRepository profiles,
            UniverseConnectionsReadService connections,
            INarrativeRootRepository rootRepo,
            IFictionalEntityRepository entityRepo,
            IEntityRelationshipRepository relRepo,
            IPluginLoreRepository pluginLoreRepo,
            IEraActorResolverService eraActorResolver,
            ICollectionRepository collections,
            CollectionDisplayOverrideRepository displayOverrides,
            CancellationToken ct) =>
        {
            var root = await rootRepo.FindByQidAsync(qid, ct);
            if (root is null)
            {
                return ApiErrors.NotFound($"Narrative root '{qid}' not found.");
            }

            // Load all entities in this universe.
            var visibleWorkQids = await connections.LoadVisibleWorkQidsAsync(ct);
            var visibleScope = await LoadVisibleUniverseScopeAsync(
                qid, entityRepo, visibleWorkQids, ct);
            // Characters the profile has not reached are left out of the graph, the same rule as every other list of characters.
            var profile = await ActiveProfileResolver.ResolveActiveProfileAsync(http, profiles, ct);
            var spoilerView = await connections.LoadSpoilerViewAsync(profile, ct);
            var visibility = UniverseConnectionsReadService.EvaluateCharacters(spoilerView, visibleScope);
            var allEntities = visibleScope.Entities
                .Where(entity => !IsHidden(visibility, entity))
                .ToList();

            // Apply type filter if specified (e.g. ?types=Character,Location).
            if (!string.IsNullOrWhiteSpace(types))
            {
                var typeSet = new HashSet<string>(
                    types.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
                    StringComparer.OrdinalIgnoreCase);
                allEntities = allEntities.Where(e => typeSet.Contains(e.EntitySubType)).ToList();
            }

            var workLinksByEntity = visibleScope.WorkLinks;

            // Apply work filter if specified (e.g. ?work=Q190192).
            if (!string.IsNullOrWhiteSpace(work))
            {
                allEntities = allEntities
                    .Where(entity => workLinksByEntity[entity.Id]
                        .Any(link => link.WorkQid.Equals(work, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
            }

            var entityQids = allEntities.Select(e => e.WikidataQid).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var hiddenQids = visibleScope.Entities
                .Where(entity => IsHidden(visibility, entity))
                .Select(entity => entity.WikidataQid)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var relationships = (await relRepo.GetByUniverseAsync(entityQids, ct))
                .Where(edge => !hiddenQids.Contains(edge.SubjectQid) && !hiddenQids.Contains(edge.ObjectQid))
                .ToList();

            // Apply ego-network filter (e.g. ?center=Q937618&depth=1).
            if (!string.IsNullOrWhiteSpace(center) && entityQids.Contains(center))
            {
                var maxDepth = depth ?? 1;
                var egoNetwork = BuildEgoNetwork(center, maxDepth, entityQids, relationships);

                allEntities = allEntities.Where(e => egoNetwork.Contains(e.WikidataQid)).ToList();
                entityQids = allEntities.Select(e => e.WikidataQid).ToHashSet(StringComparer.OrdinalIgnoreCase);
                relationships = relationships
                    .Where(edge => entityQids.Contains(edge.SubjectQid)
                        && entityQids.Contains(edge.ObjectQid))
                    .ToList();
            }

            // Apply timeline year filter — exclude edges that started after the given year.
            if (timeline_year.HasValue)
            {
                relationships = relationships.Where(r =>
                {
                    if (string.IsNullOrWhiteSpace(r.StartTime))
                    {
                        return true;
                    }
                    // Handle Wikidata "+YYYY..." prefix by skipping the leading '+'.
                    var span = r.StartTime.AsSpan();
                    if (span.Length > 0 && span[0] == '+')
                    {
                        span = span[1..];
                    }

                    if (int.TryParse(span[..Math.Min(4, span.Length)], out var startYear))
                    {
                        return startYear <= timeline_year.Value;
                    }

                    return true;
                }).ToList();
            }

            // Build nodes with work links.
            IReadOnlyDictionary<string, ActorResolution> actorResolutions =
                new Dictionary<string, ActorResolution>(StringComparer.OrdinalIgnoreCase);
            if (timeline_year.HasValue)
            {
                actorResolutions = await eraActorResolver.ResolveActorsForEraAsync(
                    allEntities
                        .Where(entity => string.Equals(
                            entity.EntitySubType, "Character", StringComparison.OrdinalIgnoreCase))
                        .Select(entity => entity.WikidataQid),
                    timeline_year.Value,
                    ct);
            }

            var nodes = new List<UniverseGraphNodeDto>(allEntities.Count);
            foreach (var entity in allEntities)
            {
                // Resolve era-specific actor image for character nodes.
                string? image = null;
                if (timeline_year.HasValue
                    && string.Equals(entity.EntitySubType, "Character", StringComparison.OrdinalIgnoreCase)
                    && actorResolutions.TryGetValue(entity.WikidataQid, out var resolution)
                    && resolution.ActorPersonId.HasValue)
                {
                    image = ApiImageUrls.BuildPersonHeadshotUrl(
                        resolution.ActorPersonId.Value,
                        resolution.LocalHeadshotPath,
                        resolution.HeadshotUrl);
                }

                nodes.Add(new UniverseGraphNodeDto(
                    id: entity.WikidataQid,
                    label: entity.Label,
                    type: entity.EntitySubType,
                    // "No plot details" names the character and nothing else.
                    description: visibility.GetValueOrDefault(entity.Id) == CharacterVisibility.NoPlotDetails ? null : entity.Description,
                    image: image,
                    // Appearances marked as a spoiler are dropped the same way every other list drops them.
                    works: spoilerView.VisibleAppearances(
                            workLinksByEntity[entity.Id].Where(link => visibleWorkQids.Contains(link.WorkQid)).ToList(),
                            string.Equals(entity.EntitySubType, "Character", StringComparison.OrdinalIgnoreCase))
                        .Select(link => new UniverseGraphWorkLinkDto(
                            qid: link.WorkQid,
                            label: link.WorkLabel,
                            link_type: link.LinkType,
                            appearance_role: link.AppearanceRole,
                            work_context: link.WorkContext,
                            anchor_kind: link.AnchorKind,
                            anchor_value: link.AnchorValue,
                            narrative_time_index: link.NarrativeTimeIndex,
                            start_time: link.StartTime,
                            end_time: link.EndTime,
                            spoiler_for_work_qid: link.SpoilerForWorkQid,
                            source_provider: link.SourceProvider,
                            provenance: link.Provenance,
                            supplemental: link.IsSupplemental,
                            confidence: link.Confidence,
                            appearance_key: link.AppearanceKey)),
                    supplemental: false,
                    provenance: "wikidata",
                    source_plugin: (string?)null,
                    source_url: (string?)null));
            }

            // Build edges.
            var edges = relationships.Select(r => new UniverseGraphEdgeDto(
                source: r.SubjectQid,
                target: r.ObjectQid,
                type: r.RelationshipTypeValue,
                label: FormatEdgeLabel(r.RelationshipTypeValue),
                confidence: r.Confidence,
                context_work: r.ContextWorkQid,
                start_time: r.StartTime,
                end_time: r.EndTime,
                supplemental: r.IsSupplemental,
                provenance: r.Provenance,
                source_plugin: (string?)null,
                source_url: (string?)null,
                statement_key: r.StatementKey,
                qualifiers: r.Qualifiers.Select(qualifier => new UniverseGraphQualifierDto(
                    type: qualifier.QualifierType,
                    value: qualifier.Value,
                    value_kind: qualifier.ValueKind,
                    provenance: qualifier.Provenance,
                    supplemental: qualifier.IsSupplemental,
                    source_provider: qualifier.SourceProvider,
                    confidence: qualifier.Confidence)).ToList(),
                source_provider: r.SourceProvider)).ToList();

            if (include_supplemental_lore == true
                && string.IsNullOrWhiteSpace(work)
                && string.IsNullOrWhiteSpace(center))
            {
                await AppendSupplementalLoreAsync(
                    qid,
                    types,
                    pluginLoreRepo,
                    entityQids,
                    hiddenQids,
                    nodes,
                    edges,
                    ct).ConfigureAwait(false);
            }

            return Results.Ok(new UniverseGraphResponse(
                universe: new UniverseGraphRef(qid: root.Qid, label: await UniverseLabelAsync(root, collections, displayOverrides, ct)),
                nodes: nodes,
                edges: edges));
        })
        .Produces<UniverseGraphResponse>(StatusCodes.Status200OK)
        .RequireClientScope(ApplicationPermissionIds.LibraryRead.Value)
        .RequireCatalogueQidAccess(ApplicationPermissionIds.LibraryRead);

        // GET /universe/{qid}/paths?from=Q1&to=Q2&maxHops=4 — find paths between entities.
        group.MapGet("/universe/{qid}/paths", async (
            string qid,
            string from,
            string to,
            int? maxHops,
            HttpContext http,
            IProfileRepository profiles,
            UniverseConnectionsReadService connections,
            IUniverseGraphQueryService graphQuery,
            IFictionalEntityRepository entityRepo,
            CancellationToken ct) =>
        {
            var (visibleQids, _) = await LoadVisibleEntityQidsAsync(
                qid, entityRepo, connections,
                await ActiveProfileResolver.ResolveActiveProfileAsync(http, profiles, ct), ct);
            var paths = await graphQuery.FindPathsAsync(qid, from, to, maxHops ?? 4, ct);
            paths = paths.Where(path => path.All(visibleQids.Contains)).ToList();
            return Results.Ok(new UniversePathsResponse(universe_qid: qid, from_qid: from, to_qid: to, paths: paths));
        })
        .Produces<UniversePathsResponse>(StatusCodes.Status200OK)
        .RequireClientScope(ApplicationPermissionIds.LibraryRead.Value)
        .RequireCatalogueQidAccess(ApplicationPermissionIds.LibraryRead);

        // GET /universe/{qid}/family-tree?character=Q1&generations=3 — character family tree.
        group.MapGet("/universe/{qid}/family-tree", async (
            string qid,
            string character,
            int? generations,
            HttpContext http,
            IProfileRepository profiles,
            UniverseConnectionsReadService connections,
            IUniverseGraphQueryService graphQuery,
            IFictionalEntityRepository entityRepo,
            CancellationToken ct) =>
        {
            var (visibleQids, hiddenQids) = await LoadVisibleEntityQidsAsync(
                qid, entityRepo, connections,
                await ActiveProfileResolver.ResolveActiveProfileAsync(http, profiles, ct), ct);
            // A character the profile has not reached is not found, so the tree cannot confirm they exist.
            if (hiddenQids.Contains(character))
            {
                return ApiErrors.NotFound($"Character '{character}' not found.");
            }

            var tree = await graphQuery.GetFamilyTreeAsync(qid, character, generations ?? 3, ct);
            return Results.Ok(new UniverseFamilyTreeResponse(
                universe_qid: qid,
                character_qid: character,
                generations: tree.ToDictionary(
                    kvp => kvp.Key.ToString(),
                    kvp => (IReadOnlyList<string>)kvp.Value.Where(visibleQids.Contains).ToList())));
        })
        .Produces<UniverseFamilyTreeResponse>(StatusCodes.Status200OK)
        .RequireClientScope(ApplicationPermissionIds.LibraryRead.Value)
        .RequireCatalogueQidAccess(ApplicationPermissionIds.LibraryRead);

        // GET /universe/{qid}/cast — characters with their real-world performers.
        group.MapGet("/universe/{qid}/cast", async (
            string qid,
            HttpContext http,
            IProfileRepository profiles,
            UniverseConnectionsReadService connections,
            CancellationToken ct) =>
            Results.Ok(await connections.GetCastAsync(
                qid,
                await ActiveProfileResolver.ResolveActiveProfileAsync(http, profiles, ct),
                ct)))
        .Produces<UniverseCastResponse>(StatusCodes.Status200OK)
        .RequireClientScope(ApplicationPermissionIds.LibraryRead.Value)
        .RequireCatalogueQidAccess(ApplicationPermissionIds.LibraryRead);

        // GET /universe/{qid}/adaptations — adaptation chain (based_on/derivative_work).
        group.MapGet("/universe/{qid}/adaptations", async (
            string qid,
            UniverseConnectionsReadService connections,
            CancellationToken ct) =>
        {
            var tree = await connections.GetAdaptationTreeAsync(qid, ct);
            return tree is null
                ? ApiErrors.NotFound($"Narrative root '{qid}' not found.")
                : Results.Ok(tree);
        })
        .Produces<UniverseAdaptationTreeResponse>(StatusCodes.Status200OK)
        .RequireClientScope(ApplicationPermissionIds.LibraryRead.Value)
        .RequireCatalogueQidAccess(ApplicationPermissionIds.LibraryRead);

        return app;
    }

    // The Universe editor saves a local name on the Universe's collection; the explorer shows that name when there is one.
    private static async Task<string> UniverseLabelAsync(
        NarrativeRoot root,
        ICollectionRepository collections,
        CollectionDisplayOverrideRepository displayOverrides,
        CancellationToken ct)
    {
        var universe = await collections.FindUniverseByQidAsync(root.Qid, ct);
        if (universe is null)
        {
            return root.Label;
        }

        var local = await displayOverrides.LoadAsync(universe.Id, ct);
        return local is not null && local.TryGetValue(GroupingEditSubject.TitleKey, out var title) && !string.IsNullOrWhiteSpace(title)
            ? title
            : root.Label;
    }

    private static async Task<(HashSet<string> Visible, HashSet<string> Hidden)> LoadVisibleEntityQidsAsync(
        string universeQid,
        IFictionalEntityRepository entityRepo,
        UniverseConnectionsReadService connections,
        Profile? profile,
        CancellationToken ct)
    {
        var scope = await LoadVisibleUniverseScopeAsync(
            universeQid,
            entityRepo,
            await connections.LoadVisibleWorkQidsAsync(ct),
            ct);
        var visibility = await connections.EvaluateCharactersAsync(scope, profile, ct);
        return (
            scope.Entities
                .Where(entity => !IsHidden(visibility, entity))
                .Select(entity => entity.WikidataQid)
                .ToHashSet(StringComparer.OrdinalIgnoreCase),
            scope.Entities
                .Where(entity => IsHidden(visibility, entity))
                .Select(entity => entity.WikidataQid)
                .ToHashSet(StringComparer.OrdinalIgnoreCase));
    }

    private static bool IsHidden(IReadOnlyDictionary<Guid, CharacterVisibility> visibility, FictionalEntity entity) =>
        visibility.TryGetValue(entity.Id, out var value) && value == CharacterVisibility.Hidden;

    private static async Task AppendSupplementalLoreAsync(
        string universeQid,
        string? types,
        IPluginLoreRepository pluginLoreRepo,
        IReadOnlySet<string> existingQids,
        IReadOnlySet<string> hiddenQids,
        List<UniverseGraphNodeDto> nodes,
        List<UniverseGraphEdgeDto> edges,
        CancellationToken ct)
    {
        var typeSet = string.IsNullOrWhiteSpace(types)
            ? null
            : new HashSet<string>(
                types.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
                StringComparer.OrdinalIgnoreCase);

        var supplementalEntities = await pluginLoreRepo.GetEntitiesAsync(universeQid, approvedOnly: true, ct).ConfigureAwait(false);
        if (typeSet is not null)
        {
            supplementalEntities = supplementalEntities.Where(entity => typeSet.Contains(entity.EntityType)).ToList();
        }

        var nodeIdsByExternalKey = new Dictionary<(Guid SourceId, string ExternalKey), string>();
        var nodeIds = existingQids.ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var entity in supplementalEntities)
        {
            // A character the profile has not reached stays out even when a lore source also holds it.
            if (!string.IsNullOrWhiteSpace(entity.WikidataQid) && hiddenQids.Contains(entity.WikidataQid))
            {
                continue;
            }

            var nodeId = !string.IsNullOrWhiteSpace(entity.WikidataQid)
                ? entity.WikidataQid
                : BuildSupplementalNodeId(entity.SourceId, entity.ExternalKey);

            nodeIdsByExternalKey[(entity.SourceId, entity.ExternalKey)] = nodeId;

            if (!nodeIds.Add(nodeId))
            {
                continue;
            }

            nodes.Add(new UniverseGraphNodeDto(
                id: nodeId,
                label: entity.Label,
                type: entity.EntityType,
                description: entity.Description,
                image: (string?)null,
                works: Array.Empty<UniverseGraphWorkLinkDto>(),
                supplemental: true,
                provenance: "plugin",
                source_plugin: entity.PluginId,
                source_url: entity.SourceUrl));
        }

        var supplementalRelationships = await pluginLoreRepo.GetRelationshipsAsync(universeQid, approvedOnly: true, ct).ConfigureAwait(false);
        foreach (var relationship in supplementalRelationships)
        {
            var sourceId = !string.IsNullOrWhiteSpace(relationship.SubjectQid)
                ? relationship.SubjectQid
                : nodeIdsByExternalKey.GetValueOrDefault((relationship.SourceId, relationship.SubjectExternalKey));
            var targetId = !string.IsNullOrWhiteSpace(relationship.ObjectQid)
                ? relationship.ObjectQid
                : nodeIdsByExternalKey.GetValueOrDefault((relationship.SourceId, relationship.ObjectExternalKey));

            if (string.IsNullOrWhiteSpace(sourceId) || string.IsNullOrWhiteSpace(targetId))
            {
                continue;
            }

            if (!nodeIds.Contains(sourceId) || !nodeIds.Contains(targetId))
            {
                continue;
            }

            edges.Add(new UniverseGraphEdgeDto(
                source: sourceId,
                target: targetId,
                type: relationship.RelationshipType,
                label: FormatEdgeLabel(relationship.RelationshipType),
                confidence: relationship.Confidence,
                context_work: (string?)null,
                start_time: (string?)null,
                end_time: (string?)null,
                supplemental: true,
                provenance: "plugin",
                source_plugin: relationship.PluginId,
                source_url: relationship.SourceUrl));
        }
    }

    internal static HashSet<string> BuildEgoNetwork(
        string center,
        int maxDepth,
        IReadOnlySet<string> entityQids,
        IReadOnlyList<MediaEngine.Domain.Entities.EntityRelationship> relationships)
    {
        var egoNetwork = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { center };
        var frontier = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { center };

        for (var currentDepth = 0; currentDepth < maxDepth; currentDepth++)
        {
            var nextFrontier = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var edge in relationships)
            {
                if (!frontier.Contains(edge.SubjectQid) && !frontier.Contains(edge.ObjectQid))
                {
                    continue;
                }

                if (entityQids.Contains(edge.SubjectQid) && egoNetwork.Add(edge.SubjectQid))
                {
                    nextFrontier.Add(edge.SubjectQid);
                }

                if (entityQids.Contains(edge.ObjectQid) && egoNetwork.Add(edge.ObjectQid))
                {
                    nextFrontier.Add(edge.ObjectQid);
                }
            }

            frontier = nextFrontier;
            if (frontier.Count == 0)
            {
                break;
            }
        }

        return egoNetwork;
    }

    private static string BuildSupplementalNodeId(Guid sourceId, string externalKey) =>
        $"plugin:{sourceId:N}:{Uri.EscapeDataString(externalKey)}";

    internal static UniverseLoreDeltaResponse MapLoreDelta(LoreDeltaResult result) => new(
        entity_qid: result.EntityQid,
        label: result.Label,
        cached_revision: result.CachedRevision,
        current_revision: result.CurrentRevision,
        has_changed: result.HasChanged);
}
