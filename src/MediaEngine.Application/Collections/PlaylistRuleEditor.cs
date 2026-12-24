using MediaEngine.Contracts.Collections;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;

namespace MediaEngine.Application.Collections;

/// <summary>Only the conditions the phone can represent can be edited on it.</summary>
public static class PlaylistRuleEditor
{
    public static string Hash(CollectionRuleDefinition definition) => CollectionRuleEvaluator.ComputeRuleHash(definition);

    public static bool Valid(PlaylistCondition? rule) =>
        rule is not null && !string.IsNullOrWhiteSpace(rule.Value) && rule.Value.Length <= 150
        && !rule.Value.Any(char.IsControl) && (rule.Field == "year"
            ? rule.Op is "eq" or "gte" or "lte" && int.TryParse(rule.Value, out var year) && year is > 0 and <= 9999
            : rule.Field is "title" or "genre" or "artist" or "album" or "composer" && rule.Op is "eq" or "contains");

    public static CollectionRuleDefinition Definition(IReadOnlyList<PlaylistCondition> rules)
    {
        var definition = CollectionRuleDefinition.SingleGroup([
            new CollectionRulePredicate { Field = "media_type", Op = "eq", Value = "Music" },
            ..rules.Select(r => new CollectionRulePredicate { Field = r.Field, Op = r.Op, Value = r.Value.Trim() })]);
        definition.Groups[0].Id = "mobile";
        return definition;
    }

    // Reject advanced dashboard groups, disjunctions or multi-value conditions rather than flattening them.
    public static PlaylistCondition[]? ReadConditions(string? json)
    {
        if (json is null)
        {
            return [];
        }
        try
        {
            var definition = CollectionRuleEvaluator.ParseDefinition(json);
            if (definition.Groups is not [{ MatchMode: "all", Conditions: var conditions }]
                || conditions.Count is < 2 or > 13 || conditions.Any(c => c.Values is { Length: > 0 })
                || conditions.Count(c => c is { Field: "media_type", Op: "eq", Value: "Music" }) != 1)
            {
                return null;
            }
            var rules = conditions.Where(c => c.Field != "media_type")
                .Select(c => new PlaylistCondition(c.Field, c.Op, c.Value ?? "")).ToArray();
            return rules.All(Valid) ? rules : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
