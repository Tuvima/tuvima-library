using System.Text.RegularExpressions;

namespace MediaEngine.Domain;

/// <summary>Shared by provider arbitration and the Library Health preview.</summary>
public static partial class BookSynopsisText
{
    public static string? Clean(string value)
    {
        var paragraphs = new List<string>();
        var changed = false;
        // Retail feeds also deliver paragraph and line breaks as HTML. Only use this
        // view when we actually remove a promotion. The original claim stays intact.
        var lines = Breaks().Replace(value, "\n");
        foreach (var raw in lines.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = Emphasis().Replace(raw, "").Replace('\u00a0', ' ').Trim();
            var remaining = Ranking().Replace(line, string.Empty, 1).Trim();
            remaining = ScreenPromotion().Replace(remaining, string.Empty, 1).Trim();
            remaining = SalesPitch().Replace(remaining, string.Empty, 1).Trim();
            remaining = SalesHistory().Replace(remaining, "$1").Trim();
            remaining = PurchaseTail().Replace(remaining, "$1", 1).Trim();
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

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;

    [GeneratedRegex(@"</?(?:p|div|br|blockquote|h[1-3])\b[^>]*>", Options)]
    private static partial Regex Breaks();

    [GeneratedRegex(@"</?(?:b|strong|em|i|span)\b[^>]*>", Options)]
    private static partial Regex Emphasis();

    // A film advertisement must begin at the start of a paragraph. Never cut a
    // sentence at an actor's initial or a title containing an abbreviation.
    [GeneratedRegex(@"^now (?:also )?(?:a |an )?(?:major motion picture|netflix (?:original )?series|hit tv series)(?:[!:—–-]+\s*|(?: (?:directed by|starring|on|from) [^.!?]+)?[.]?$)", Options)]
    private static partial Regex ScreenPromotion();

    [GeneratedRegex(@"^(?:from the (?:#\d+ )?(?:new york times )?best[ -]?selling author of [^.!?]+|[^.!?]+(?:classic masterpiece|landmark novel)[^.!?]+one of the best[ -]?selling [^.!?]+ of all time)[.!](?:\s+|$)", Options)]
    private static partial Regex SalesPitch();

    // Only complete sales statistics sentences. Preserve adjacent plot, including
    // stories about booksellers and characters trying to reach a bestseller list.
    [GeneratedRegex(@"(^|[.!?])(?:\s*(?:the (?:book|novel) (?:stayed|remained|appeared|ranked|was|featured|debuted|landed) on the new york times['’]? best[ -]?seller list for \d+ weeks?(?: in \p{L}+)?|\p{L}+ selling (?:over |more than )?[\d,]+ copies, it became the (?:first|second|third|fourth|only|highest|biggest) (?:\p{L}+ )?best[ -]?seller in \p{L}+(?: \p{L}+)?)\.)+", Options)]
    private static partial Regex SalesHistory();

    [GeneratedRegex(@"([.!?])\s+(?:pre-?order|buy|order) (?:now|today|your copy(?: now| today)?)[!.]*$", Options)]
    private static partial Regex PurchaseTail();

    // Keep unranked narrative mentions (e.g. “A bestseller vanishes from a bookshop.”).
    [GeneratedRegex(@"^(?:the +|a +|an +)?(?:instant +)?(?:#\s*\d{1,3} +(?:new york times +|sunday times +|international +|national +)?|(?:new york times|sunday times|international|national) +)best[ -]?seller(?:[!.:—–-]+\s*|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Ranking();

    [GeneratedRegex(@"^(?:(?:pre-?order|buy|order) +(?:now|today|your copy(?: now| today)?)[!.]*|(?:praise|reviews) +for +(?:the +book:?|[^.!?]+:)|[""“][^""”]+[""”]\s*(?:—|–|--)\s*[\p{L}][\p{L}\p{M} .,’'-]{1,85})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex RetailLine();
}
