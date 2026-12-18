using System.Globalization;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.PersonalMedia;
using MediaEngine.Web.Components.View;
using MediaEngine.Web.Services.Integration;

namespace MediaEngine.Web.Components.Pages;

/// <summary>Start an editable Smart Gallery from the active query, never the currently loaded page of IDs.</summary>
public static class ViewDiscoveryRules
{
    public static string ForPerson(string name) =>
        Build(["image", "video"], [new() { Field = "people", Value = name, DisplayValue = name }]);

    public static string ForAtlas(ViewAtlasQueryOptions query, ViewAtlasHotspotDto? hotspot)
    {
        var conditions = Common(query.FavoritesOnly, query.From, query.To);
        if (query.Area is { } area)
        {
            conditions.Add(new() { Field = "map_area", Value = area });
        }
        if (hotspot is not null)
        {
            conditions.Add(new() { Field = "map_spot", Value = hotspot.Key, DisplayValue = hotspot.Name });
        }
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            conditions.Add(new() { Field = "map_search", Op = "contains", Value = query.Search.Trim() });
        }

        return Build(query.MediaKind is { } kind ? [kind] : ["image", "video"], conditions);
    }

    public static string ForTimeline(ViewAssetQueryOptions query, IReadOnlyList<ViewFilterChoice> tags, IReadOnlyList<ViewSourceAdminDto> folders)
    {
        var conditions = Common(query.FavoritesOnly, query.From, query.To);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            conditions.Add(new() { Field = "timeline_search", Op = "contains", Value = query.Search.Trim() });
        }
        if (query.Documents?.TagIds is { Count: > 0 } ids)
        {
            conditions.Add(new()
            {
                Field = "tags",
                Op = query.Documents.AnyTag ? "in" : "all",
                Values = ids.Select(id => id.ToString("D")).ToArray(),
                DisplayValues = ids.Select(id => tags.FirstOrDefault(tag => tag.Id == id)?.Text ?? id.ToString("D")).ToArray(),
            });
        }
        if (query.Sources is [var source])
        {
            conditions.Add(new() { Field = "source", Value = source.ToString("D"), DisplayValue = folders.FirstOrDefault(folder => folder.Id == source)?.Name });
        }

        return Build(query.Kinds ?? ["image", "video"], conditions, query.DynamicRanges, query.Ratings);
    }

    private static List<CollectionRulePredicate> Common(bool favorites, DateTimeOffset? from, DateTimeOffset? to)
    {
        var conditions = new List<CollectionRulePredicate>();
        if (favorites)
        {
            conditions.Add(new() { Field = "favorite", Value = "true" });
        }

        static string Day(DateTimeOffset date) => date.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (from.HasValue && to.HasValue)
        {
            conditions.Add(new() { Field = "timeline_date", Op = "between", Values = [Day(from.Value), Day(to.Value)] });
        }
        else if ((from ?? to) is { } bound)
        {
            conditions.Add(new() { Field = "timeline_date", Op = from.HasValue ? "gte" : "lte", Value = Day(bound) });
        }
        return conditions;
    }

    private static string Build(IReadOnlyList<string> kinds, List<CollectionRulePredicate> conditions,
        IReadOnlyList<string>? ranges = null, IReadOnlyList<string>? ratings = null)
    {
        var rule = new CollectionRuleDefinition();
        // The shared editor uses single-select choices. Keep alternatives within a single field joined by OR.
        void Choices(string field, IReadOnlyList<string>? selected)
        {
            if (selected is { Count: > 0 })
            {
                rule.Groups.Add(new()
                {
                    JoinWithPrevious = "and",
                    MatchMode = "any",
                    Conditions = selected.Select(value => new CollectionRulePredicate { Field = field, Value = value }).ToList(),
                });
            }
        }

        Choices("media_type", kinds);
        Choices("dynamic_range", ranges);
        Choices("rating", ratings);
        if (conditions.Count > 0)
        {
            rule.Groups.Add(new() { JoinWithPrevious = "and", Conditions = conditions });
        }
        return ViewSmartGalleryRules.Serialize(rule);
    }
}
