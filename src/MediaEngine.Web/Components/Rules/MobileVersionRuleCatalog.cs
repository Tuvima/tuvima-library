using MediaEngine.Contracts.Playback;
using MediaEngine.Web.Components.Shared;
using MediaEngine.Web.Models.ViewDTOs;

namespace MediaEngine.Web.Components.Rules;

/// <summary>
/// The rules "Make High for films that match" offers (mobile versions spec D14): the Collections rule builder with a narrower list, as the Vault's
/// image rules are. Each field is one of the Engine's filter kinds (<see cref="MobileVersionHighFilterDto"/>): library, folder, genre, tag, rating,
/// added in the last N days, on My List, and a resolution above 1080p. All rules must match, so the builder draws no "match any" or exceptions.
/// </summary>
public static class MobileVersionRuleCatalog
{
    public const string LibraryField = "library";
    public const string FolderField = "file_location";
    public const string GenreField = "genre";
    public const string TagField = "custom_tags";
    public const string RatingField = "content_rating";
    public const string AddedField = "added_within_days";
    public const string MyListField = "on_my_list";
    public const string ResolutionField = "resolution_above_1080";

    /// <summary>The catalog for one set of libraries (the Library rule lists the libraries that hold films).</summary>
    public static RuleBuilderCatalog Create(IEnumerable<MobileVersionLibraryDto> libraries)
    {
        var collection = CollectionRuleCatalog.Instance;
        var libraryOptions = libraries.Select(library => new RuleOptionDefinition(library.LibraryId, library.Name)).ToList();
        return new RuleBuilderCatalog
        {
            Domain = "mobile-versions",
            Eyebrow = "Extra versions",
            Title = "Make High for films that match",
            Description = "Only films that match every rule get a High version made by the rules.",
            DefaultCategory = "media",
            ShowSortControls = false,
            Categories =
            [
                new("media", "Film", AppMaterialIcons.Outlined.Movie),
                new("library", "My library", AppMaterialIcons.Outlined.Inventory2),
                new("activity", "Your activity", AppMaterialIcons.Outlined.Visibility),
            ],
            Fields =
            [
                collection.Field(GenreField) with { Operators = [RuleOperators.Is], AppliesTo = null },
                collection.Field(TagField) with { Operators = [RuleOperators.Is], AppliesTo = null },
                collection.Field(RatingField) with { Operators = [RuleOperators.Is], AppliesTo = null },
                new RuleFieldDefinition("media", ResolutionField, "Resolution above 1080p", "Films bigger than full HD, such as 4K.",
                    AppMaterialIcons.Outlined.HighQuality, RuleOperators.Boolean, new(RuleValueProviderKind.Boolean)),
                collection.Field(LibraryField) with
                {
                    Operators = [RuleOperators.Is],
                    ValueProvider = new(RuleValueProviderKind.StaticOptions, "mobile-versions.library", libraryOptions),
                },
                collection.Field(FolderField) with { Operators = [RuleOperators.Contains], AppliesTo = null },
                collection.Field(AddedField) with { Operators = [RuleOperators.Is], Label = "Added in the last (days)", AppliesTo = null },
                collection.Field(MyListField) with { AppliesTo = null },
            ],
        };
    }
}

/// <summary>Turns the Engine's filter list into the builder's rule definition and back (one group, every rule must match).</summary>
public static class MobileVersionRuleMap
{
    public static CollectionRuleDefinitionViewModel ToDefinition(IEnumerable<MobileVersionHighFilterDto> filters)
    {
        var group = new CollectionRuleGroupViewModel { MatchMode = "all", JoinWithPrevious = "and" };
        foreach (var filter in filters)
        {
            if (FieldFor(filter.Kind) is not { } field)
            {
                continue;
            }

            var isBoolean = field is MobileVersionRuleCatalog.MyListField or MobileVersionRuleCatalog.ResolutionField;
            var isDays = field == MobileVersionRuleCatalog.AddedField;
            var value = isBoolean ? "true" : isDays ? filter.Days?.ToString(System.Globalization.CultureInfo.InvariantCulture) : filter.Value;
            group.Conditions.Add(new CollectionRulePredicateViewModel
            {
                Field = field,
                Op = field == MobileVersionRuleCatalog.FolderField ? "contains" : "eq",
                Value = value,
                DisplayValue = value,
            });
        }

        return new CollectionRuleDefinitionViewModel { Groups = [group] };
    }

    /// <summary>The filters a definition holds; a rule that is not finished (no value yet) is left out, never sent half made.</summary>
    public static List<MobileVersionHighFilterDto> ToFilters(CollectionRuleDefinitionViewModel definition)
    {
        var filters = new List<MobileVersionHighFilterDto>();
        foreach (var condition in definition.AllConditions)
        {
            if (KindFor(condition.Field) is not { } kind)
            {
                continue;
            }

            switch (kind)
            {
                case "on_my_list" or "resolution_above_1080":
                    if (!string.Equals(condition.Value, "false", StringComparison.OrdinalIgnoreCase))
                    {
                        filters.Add(new MobileVersionHighFilterDto { Kind = kind });
                    }

                    break;
                case "added_in_last_days":
                    if (int.TryParse(condition.Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var days) && days > 0)
                    {
                        filters.Add(new MobileVersionHighFilterDto { Kind = kind, Days = days });
                    }

                    break;
                default:
                    if (!string.IsNullOrWhiteSpace(condition.Value))
                    {
                        filters.Add(new MobileVersionHighFilterDto { Kind = kind, Value = condition.Value.Trim() });
                    }

                    break;
            }
        }

        return filters;
    }

    /// <summary>True when every rule of the definition is finished, so Save can say so.</summary>
    public static bool IsComplete(CollectionRuleDefinitionViewModel definition) =>
        definition.AllConditions.Count() == ToFilters(definition).Count;

    private static string? KindFor(string field) => field switch
    {
        MobileVersionRuleCatalog.LibraryField => "library",
        MobileVersionRuleCatalog.FolderField => "folder",
        MobileVersionRuleCatalog.GenreField => "genre",
        MobileVersionRuleCatalog.TagField => "tag",
        MobileVersionRuleCatalog.RatingField => "rating",
        MobileVersionRuleCatalog.AddedField => "added_in_last_days",
        MobileVersionRuleCatalog.MyListField => "on_my_list",
        MobileVersionRuleCatalog.ResolutionField => "resolution_above_1080",
        _ => null,
    };

    private static string? FieldFor(string kind) => kind switch
    {
        "library" => MobileVersionRuleCatalog.LibraryField,
        "folder" => MobileVersionRuleCatalog.FolderField,
        "genre" => MobileVersionRuleCatalog.GenreField,
        "tag" => MobileVersionRuleCatalog.TagField,
        "rating" => MobileVersionRuleCatalog.RatingField,
        "added_in_last_days" => MobileVersionRuleCatalog.AddedField,
        "on_my_list" => MobileVersionRuleCatalog.MyListField,
        "resolution_above_1080" => MobileVersionRuleCatalog.ResolutionField,
        _ => null,
    };
}
