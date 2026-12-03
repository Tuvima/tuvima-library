using MediaEngine.Contracts.Collections;

namespace MediaEngine.Application.Collections;

/// <summary>How a collection fills up and where it came from, worked out once per catalog read for the Collections page.</summary>
/// <param name="FillKind">See <see cref="CollectionFillKinds"/>.</param>
/// <param name="ListSource">The imported list behind a list collection; null for other kinds and for a Kids profile.</param>
/// <param name="SetId">The set a pack's collection sits in.</param>
/// <param name="SetName">That set's name.</param>
/// <param name="ChildCollectionCount">For a set, how many collections it holds.</param>
public sealed record CollectionCatalogSourceInfo(
    string FillKind,
    CollectionCatalogListSourceDto? ListSource = null,
    Guid? SetId = null,
    string? SetName = null,
    int ChildCollectionCount = 0);
