using MediaEngine.Domain.Entities;

namespace MediaEngine.Domain.Contracts;

/// <summary>
/// CRUD operations for <see cref="CharacterPortrait"/> records.
/// </summary>
public interface ICharacterPortraitRepository
{
    /// <summary>Find a portrait by its row id.</summary>
    Task<CharacterPortrait?> FindByIdAsync(
        Guid portraitId, CancellationToken ct = default);

    /// <summary>
    /// Insert or update a portrait. Upsert keyed on (person_id, fictional_entity_id).
    /// </summary>
    Task UpsertAsync(CharacterPortrait portrait, CancellationToken ct = default);

    /// <summary>
    /// Batch-fetch portraits for multiple characters (for Universe Explorer views).
    /// </summary>
    Task<IReadOnlyList<CharacterPortrait>> GetByCharacterBatchAsync(
        IEnumerable<Guid> fictionalEntityIds, CancellationToken ct = default);
}
