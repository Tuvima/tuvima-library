using MediaEngine.Domain.Entities;

namespace MediaEngine.Domain.Contracts;

/// <summary>
/// A first-class appearance of a fictional entity in a work. It retains work-local
/// anchors, narrative context, spoiler boundaries, and provenance instead of
/// reducing an appearance to a bare entity/work pair.
/// </summary>
public sealed record FictionalEntityWorkLink(
    Guid FictionalEntityId,
    string WorkQid,
    string? WorkLabel,
    string LinkType,
    string? AppearanceRole = null,
    string? WorkContext = null,
    string? AnchorKind = null,
    string? AnchorValue = null,
    string? NarrativeTimeIndex = null,
    string? StartTime = null,
    string? EndTime = null,
    string? SpoilerForWorkQid = null,
    string? SourceProvider = null,
    string Provenance = "Wikidata",
    bool IsSupplemental = false,
    double? Confidence = null,
    string? AppearanceKey = null);

/// <summary>
/// A person's own links for a Universe thing, layered over the provider's facts: extra names, the thing it belongs to
/// (a character to a faction, a faction to a place) and whether it is hidden.
/// </summary>
public sealed record FictionalEntityUserLinks(IReadOnlyList<string> Aliases, Guid? BelongsToEntityId, bool IsHidden, bool HideProviderArtwork = false);

/// <summary>Database-paged fictional-entity selector result.</summary>
public sealed record FictionalEntitySearchPage(IReadOnlyList<FictionalEntity> Items, int Total);

/// <summary>
/// CRUD operations for <see cref="FictionalEntity"/> records and their
/// work-link junction table.
/// </summary>
public interface IFictionalEntityRepository
{
    /// <summary>Find a fictional entity by its Wikidata QID.</summary>
    Task<FictionalEntity?> FindByQidAsync(string qid, CancellationToken ct = default);

    /// <summary>Find fictional entities by Wikidata QID in bounded batches.</summary>
    Task<IReadOnlyList<FictionalEntity>> FindByQidsAsync(
        IEnumerable<string> qids,
        CancellationToken ct = default);

    /// <summary>Find a fictional entity by its database ID.</summary>
    Task<FictionalEntity?> FindByIdAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// Return all fictional entities belonging to a given narrative universe.
    /// </summary>
    Task<IReadOnlyList<FictionalEntity>> GetByUniverseAsync(
        string universeQid, CancellationToken ct = default);

    /// <summary>
    /// Return all fictional entities of a given sub-type within a universe.
    /// </summary>
    Task<IReadOnlyList<FictionalEntity>> GetByUniverseAndTypeAsync(
        string universeQid, string entitySubType, CancellationToken ct = default);

    /// <summary>
    /// Search only entities that have appearance provenance in the supplied visible owned works.
    /// Paging and the filtered total are performed in SQLite, never after loading a universe graph.
    /// </summary>
    Task<FictionalEntitySearchPage> SearchVisibleByUniverseAsync(
        string universeQid,
        IReadOnlyCollection<string> visibleWorkQids,
        string? entitySubType,
        string? search,
        int offset,
        int limit,
        CancellationToken ct = default);

    /// <summary>
    /// Persist user-owned details separately from provider enrichment values. A null label or description means that field has
    /// no local override, so the provider's value keeps showing and keeps updating.
    /// </summary>
    Task UpdateUserDetailsAsync(Guid entityId, string? label, string? description, CancellationToken ct = default);

    /// <summary>The local label and description overrides as stored (null where a field has none), or null when the entity has no override row.</summary>
    Task<(string? Label, string? Description)?> GetUserDetailsAsync(Guid entityId, CancellationToken ct = default);

    /// <summary>
    /// Returns all fictional entities linked to a given work QID
    /// via the <c>fictional_entity_work_links</c> junction table.
    /// </summary>
    Task<IReadOnlyList<FictionalEntity>> GetByWorkQidAsync(
        string workQid, CancellationToken ct = default);

    /// <summary>Create a new fictional entity record.</summary>
    Task CreateAsync(FictionalEntity entity, CancellationToken ct = default);

    /// <summary>Fill an unresolved provider name without marking the node enriched or replacing edits.</summary>
    Task FillMissingLabelAsync(Guid entityId, string label, CancellationToken ct = default);

    /// <summary>
    /// Update enrichment data (description, image, enriched timestamp) after
    /// a successful SPARQL deep-hydration query.
    /// </summary>
    Task UpdateEnrichmentAsync(
        Guid entityId,
        string? label,
        string? description,
        string? imageUrl,
        DateTimeOffset enrichedAt,
        CancellationToken ct = default);

    /// <summary>
    /// Sets the authoritative narrative-universe identity discovered from Wikidata
    /// P1080. This is separate from enrichment fields so an absent P1080 never
    /// clears the universe resolved from an owned work.
    /// </summary>
    Task UpdateUniverseAsync(
        Guid entityId,
        string universeQid,
        string? universeLabel,
        CancellationToken ct = default);

    /// <summary>
    /// Persist a fictional-entity appearance. Idempotency is scoped to the complete
    /// appearance statement, including its work-local and spoiler context.
    /// </summary>
    Task LinkToWorkAsync(FictionalEntityWorkLink appearance, CancellationToken ct = default);

    /// <summary>
    /// Return all work QIDs linked to a fictional entity.
    /// </summary>
    Task<IReadOnlyList<FictionalEntityWorkLink>> GetWorkLinksAsync(
        Guid entityId, CancellationToken ct = default);

    /// <summary>
    /// Return all work links for the supplied fictional entities in bounded batches.
    /// </summary>
    Task<IReadOnlyList<FictionalEntityWorkLink>> GetWorkLinksAsync(
        IEnumerable<Guid> entityIds,
        CancellationToken ct = default);

    /// <summary>
    /// Of the supplied work QIDs, the ones that have at least one recorded appearance link, whichever entity it is for.
    /// Compared without regard to case.
    /// </summary>
    Task<IReadOnlySet<string>> GetLinkedWorkQidsAsync(
        IEnumerable<string> workQids,
        CancellationToken ct = default);

    /// <summary>
    /// Of the supplied entity IDs (works, root works or media assets), the ones whose universe enrichment has run, that
    /// is, that carry the <c>stage3_enriched_at</c> or <c>stage3_enhanced_at</c> completion marker. Both count: the
    /// enrichment pass clears <c>stage3_enriched_at</c> when its core step linked no entities, but always writes
    /// <c>stage3_enhanced_at</c> once the enhancer step finishes.
    /// </summary>
    Task<IReadOnlySet<Guid>> GetUniverseEnrichedEntityIdsAsync(
        IEnumerable<Guid> entityIds,
        CancellationToken ct = default);

    /// <summary>Return total entity count (for stats).</summary>
    Task<int> CountAsync(CancellationToken ct = default);

    /// <summary>
    /// Return entities whose enrichment timestamp is older than
    /// <paramref name="staleAfterDays"/> days, ordered by oldest first.
    /// Only entities that have been enriched at least once are returned.
    /// </summary>
    /// <param name="staleAfterDays">Age threshold in days.</param>
    /// <param name="limit">Maximum number of results.</param>
    Task<IReadOnlyList<FictionalEntity>> GetStaleEntitiesAsync(
        int staleAfterDays, int limit, CancellationToken ct = default);

    /// <summary>
    /// Adds a thing by hand to a Universe that already has a Wikidata identity (Universe contents spec P4). The row gets a
    /// local ID in place of a Wikidata ID and the "added by you" flag; providers never touch it and nothing is sent anywhere.
    /// </summary>
    Task<FictionalEntity> CreateUserEntityAsync(
        string label,
        string entitySubType,
        string universeQid,
        string? universeLabel,
        string? description,
        CancellationToken ct = default);

    /// <summary>Removes a thing a person added by hand. Returns false (and removes nothing) for a thing that came from a provider.</summary>
    Task<bool> DeleteUserEntityAsync(Guid entityId, CancellationToken ct = default);

    /// <summary>Saves a person's aliases, "belongs to" link and hidden flag for a thing, leaving its name and description overrides alone.</summary>
    Task UpdateUserLinksAsync(Guid entityId, FictionalEntityUserLinks links, CancellationToken ct = default);

    /// <summary>The same as <see cref="GetUserLinksAsync"/> for many things at once; things with no local override row are absent.</summary>
    Task<IReadOnlyDictionary<Guid, FictionalEntityUserLinks>> GetUserLinksAsync(IEnumerable<Guid> entityIds, CancellationToken ct = default);

    /// <summary>The person's aliases, "belongs to" link and hidden flag, or null when the thing has no local override row.</summary>
    Task<FictionalEntityUserLinks?> GetUserLinksAsync(Guid entityId, CancellationToken ct = default);
}
