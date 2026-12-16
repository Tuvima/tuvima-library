using MediaEngine.Contracts.Details;
using MediaEngine.Web.Resources;
using Microsoft.Extensions.Localization;

namespace MediaEngine.Web.Components.Details;

public sealed class DetailFilterState(IStringLocalizer<SharedStrings> labels)
{
    public object SequenceTools { get; } = new();
    public bool Expanded { get; set; }
    public string Query { get; set; } = "";
    public string Order { get; set; } = "default";
    public int Page { get; set; }
    public const int PageSize = 50;
    public Dictionary<string, IReadOnlyList<string>> Choices { get; } = [];
    public IReadOnlyList<string> Values(string field) => Choices.GetValueOrDefault(field) ?? [];
    public int Count => (Order == "default" ? 0 : 1) + Choices.Sum(k => k.Value.Count) + (string.IsNullOrWhiteSpace(Query) ? 0 : 1);
    public bool Includes(string field, string? value) => Values(field).Count == 0 ||
        (value is not null && Values(field).Contains(value, StringComparer.OrdinalIgnoreCase));

    public void Clear()
    {
        Order = "default";
        Choices.Clear();
        Query = "";
        Page = 0;
    }

    public string Progress(LibraryProgressState state, double? percent) =>
        labels[state switch
        {
            LibraryProgressState.Completed => "Detail_Finished",
            LibraryProgressState.InProgress => "Detail_Started",
            _ when percent >= 100 => "Detail_Finished",
            _ when percent > 0 => "Detail_Started",
            _ => "Detail_Unstarted"
        }].Value;

    private bool MatchesText(string title, string? number, string? creator = null)
    {
        var find = Query.Trim().TrimStart('#');
        if (find.Length == 0)
        {
            return true;
        }

        if (number is not null && find.All(c => char.IsDigit(c) || c == '.'))
        {
            return string.Equals(find, number.TrimStart('#'), StringComparison.OrdinalIgnoreCase);
        }

        return title.Contains(find, StringComparison.CurrentCultureIgnoreCase)
            || creator?.Contains(find, StringComparison.CurrentCultureIgnoreCase) == true;
    }

    public string Ownership(bool owned) => labels[owned ? "Detail_Owned" : "Detail_Missing"].Value;
    public bool Matches(SequenceItemViewModel item) =>
        Includes("Ownership", Ownership(item.IsOwned)) &&
        MatchesText(item.Title, item.PositionSort?.ToString(System.Globalization.CultureInfo.InvariantCulture)
            ?? item.PositionNumber?.ToString() ?? item.PositionLabel) &&
        Includes("Progress", Progress(item.ProgressState, item.ProgressPercent));

    public bool Matches(MediaGroupingItemViewModel item) =>
        MatchesText(item.Title, item.SeriesNumber, item.Artist ?? item.Subtitle) &&
        Includes("Format", GroupPageRules.FormatName(item.EntityType)) &&
        Includes("Year", item.Year) && Includes("Progress", Progress(item.ProgressState, item.ProgressPercent)) &&
        (Values("Role").Count == 0 || item.Roles.Any(role => Includes("Role", role)));

    public IReadOnlyList<MediaGroupingItemViewModel> Members(IEnumerable<MediaGroupingItemViewModel> items)
    {
        var matches = items.Where(Matches);
        if (Order == "default" && matches.Any(item => item.CollectionPosition.HasValue))
        {
            return matches.OrderBy(item => item.CollectionPosition ?? int.MaxValue).ToList();
        }

        return (Order switch
        {
            "title" => matches.OrderBy(x => x.Title, StringComparer.CurrentCultureIgnoreCase),
            "reverse" => matches.OrderByDescending(x => x.Title, StringComparer.CurrentCultureIgnoreCase),
            "newest" => matches.OrderBy(x => string.IsNullOrWhiteSpace(x.Year)).ThenByDescending(x => x.Year),
            "oldest" => matches.OrderBy(x => string.IsNullOrWhiteSpace(x.Year)).ThenBy(x => x.Year),
            _ => matches
        }).ToList();
    }
}
