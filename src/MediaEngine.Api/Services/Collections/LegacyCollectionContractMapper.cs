using MediaEngine.Contracts.Collections;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Constants;

namespace MediaEngine.Api.Services.Collections;

internal static class LegacyCollectionContractMapper
{
    public static CollectionDto ToContract(this Collection source) => new()
    {
        Id = source.Id,
        UniverseId = source.UniverseId,
        DisplayName = source.DisplayName,
        ParentCollectionId = source.ParentCollectionId,
        UniverseStatus = source.UniverseStatus.ToStorageValue(),
        CreatedAt = source.CreatedAt,
        Works = source.Works.Select(ToContract).ToList(),
    };

    public static WorkDto ToContract(this Work source) => new()
    {
        Id = source.Id,
        CollectionId = source.CollectionId,
        MediaType = source.MediaType.ToString(),
        Ordinal = source.Ordinal,
        UniverseMismatch = source.UniverseMismatch,
        UniverseMismatchAt = source.UniverseMismatchAt,
        CanonicalValues = source.CanonicalValues.Select(value => new CanonicalValueDto
        {
            Key = value.Key,
            Value = value.Value,
            LastScoredAt = value.LastScoredAt,
        }).ToList(),
    };

    public static MediaEngine.Domain.Models.CollectionRulePredicate ToDomain(this CollectionRulePredicateDto source) => new()
    {
        Field = source.Field,
        Op = source.Op,
        Value = source.Value,
        DisplayValue = source.DisplayValue,
        Values = source.Values,
        DisplayValues = source.DisplayValues,
    };

    public static MediaEngine.Domain.Models.CollectionRuleDefinition ToDomain(this CollectionRuleDefinitionDto source) => new()
    {
        Version = source.Version,
        Groups = source.Groups.Select(group => new MediaEngine.Domain.Models.CollectionRuleGroup
        {
            Id = group.Id,
            JoinWithPrevious = group.JoinWithPrevious,
            MatchMode = group.MatchMode,
            Conditions = group.Conditions.Select(ToDomain).ToList(),
        }).ToList(),
    };
}
