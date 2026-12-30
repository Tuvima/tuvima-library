using System.Text.RegularExpressions;

namespace MediaEngine.Domain;

/// <summary>Shared by provider arbitration and the Library Health preview.</summary>
public static partial class BookSynopsisText
{
    public static string? Clean(string value)
    {
        var paragraphs = new List<string>();
        var changed = false;
        foreach (var raw in value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            var remaining = Ranking().Replace(line, string.Empty, 1).Trim();
            if (remaining.Length <= 300 && RetailLine().IsMatch(remaining))
            {
                changed = true;
                continue;
            }

            changed |= line != remaining;
            if (!string.IsNullOrWhiteSpace(remaining))
            {
                paragraphs.Add(remaining);
            }
        }

        return paragraphs.Count == 0 ? null : changed ? string.Join("\n\n", paragraphs) : value;
    }

    // Keep unranked narrative mentions (e.g. “A bestseller vanishes from a bookshop.”).
    [GeneratedRegex(@"^(?:the +|a +|an +)?(?:instant +)?(?:#\s*\d{1,3} +(?:new york times +|sunday times +|international +|national +)?|(?:new york times|sunday times|international|national) +)best[ -]?seller(?:[!.:—–-]+\s*|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Ranking();

    [GeneratedRegex(@"^(?:(?:pre-?order|buy|order) +(?:now|today|your copy(?: now| today)?)[!.]*|(?:praise|reviews) +for +(?:the +book:?|[^.!?]+:)|[""“][^""”]+[""”]\s*(?:—|–|--)\s*[\p{L}][\p{L}\p{M} .,’'-]{1,85})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex RetailLine();
}
