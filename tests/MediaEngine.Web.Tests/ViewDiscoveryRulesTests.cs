using Bunit;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.PersonalMedia;
using MediaEngine.Web.Components.Pages;
using MediaEngine.Web.Components.Rules;
using MediaEngine.Web.Components.Shared;
using MediaEngine.Web.Services.Editing;
using MediaEngine.Web.Services.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

public sealed class ViewDiscoveryRulesTests : AsyncBunitContext
{
    [Fact]
    public void TimelineFiltersRoundTripThroughTheGalleryEditorWithIndependentChoiceGroups()
    {
        var tag = Guid.NewGuid();
        var folder = Guid.NewGuid();
        var from = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var query = new ViewAssetQueryOptions(Search: "beach trip", FavoritesOnly: true,
            From: from, To: from.AddYears(1).AddTicks(-1),
            Documents: new(TagIds: [tag]), Sources: [folder],
            DynamicRanges: ["hdr", "sdr"], Ratings: ["0", "5"]);
        var seed = ViewDiscoveryRules.ForTimeline(query, [new(tag, "Summer")], []);
        var editor = ViewGalleryRuleJson.Parse(seed);
        var rule = ViewSmartGalleryRules.Parse(ViewGalleryRuleJson.Serialize(editor)!);
        Assert.All(rule.Groups.Skip(1), group => Assert.Equal("and", group.JoinWithPrevious));
        Assert.All(rule.Groups.Take(3), group => Assert.Equal("any", group.MatchMode));
        Assert.Equal(["image", "video"], rule.Groups[0].Conditions.Select(condition => condition.Value));
        Assert.Equal(["hdr", "sdr"], rule.Groups[1].Conditions.Select(condition => condition.Value));
        Assert.Equal(["0", "5"], rule.Groups[2].Conditions.Select(condition => condition.Value));
        var filters = rule.Groups.Last().Conditions.ToDictionary(condition => condition.Field);
        Assert.Equal("all", rule.Groups.Last().MatchMode);
        Assert.Equal(["2026-01-01", "2026-12-31"], filters["timeline_date"].Values!);
        Assert.Equal("true", filters["favorite"].Value);
        Assert.Equal("beach trip", filters["timeline_search"].Value);
        Assert.Equal(folder.ToString("D"), filters["source"].Value);
        Assert.Equal([tag.ToString("D")], filters["tags"].Values!);
        Assert.Equal(["Summer"], filters["tags"].DisplayValues!);
    }

    [Fact]
    public void SeededTagsUseRemovableSharedChipsAndPreserveTheRemainingIds()
    {
        Services.AddNativeUiServices();
        JSInterop.Mode = JSRuntimeMode.Loose;
        Render<AppPopoverHost>();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var seed = ViewDiscoveryRules.ForTimeline(new(Documents: new(TagIds: [first, second])),
            [new(first, "Summer"), new(second, "Family")], []);
        var editor = ViewGalleryRuleJson.Parse(seed);
        var builder = Render<ViewRuleBuilder>(parameters => parameters
            .Add(component => component.Definition, editor)
            .Add(component => component.ShowSort, false));
        var chip = Assert.Single(builder.FindAll(".app-chip"), item => item.TextContent.Contains("Summer", StringComparison.Ordinal));
        chip.QuerySelector("button")!.Click();
        var tags = editor.AllConditions.Single(condition => condition.Field == "tags");
        Assert.Equal("all", tags.Op);
        Assert.Equal([second.ToString("D")], tags.Values!);
        Assert.Equal(["Family"], tags.DisplayValues!);
    }

    [Fact]
    public void PersonAndMapSeedsUseTheSameEditableCatalogAsManualRules()
    {
        var person = ViewSmartGalleryRules.Parse(ViewDiscoveryRules.ForPerson("Ada"));
        Assert.Equal("Ada", person.AllConditions.Single(condition => condition.Field == "people").Value);
        var query = new ViewAtlasQueryOptions(Search: "Illinois", MediaKind: "video", Area: "41,-88,42,-87");
        var hotspot = new ViewAtlasHotspotDto("park@41.9,-87.6", "Park", 41.9, -87.6, 1, 0, 1,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, Guid.NewGuid(), Guid.NewGuid());
        var map = ViewSmartGalleryRules.Parse(ViewDiscoveryRules.ForAtlas(query, hotspot));
        var fields = map.AllConditions.ToDictionary(condition => condition.Field);
        Assert.Equal(query.Area, fields["map_area"].Value);
        Assert.Equal(query.Search, fields["map_search"].Value);
        Assert.Equal(hotspot.Key, fields["map_spot"].Value);
        Assert.Equal("video", fields["media_type"].Value);
        Assert.All(map.AllConditions.Concat(person.AllConditions), condition =>
        {
            var field = ViewRuleCatalog.Instance.Fields.Single(item => item.Key == condition.Field);
            Assert.Contains(field.Operators, op => op.Key == condition.Op);
        });
    }
}
