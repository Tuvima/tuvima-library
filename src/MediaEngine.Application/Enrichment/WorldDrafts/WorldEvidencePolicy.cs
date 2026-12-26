using System.Text.RegularExpressions;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

// A veto only. A pass never establishes identity, authorization or a fact.
// Keep ambiguous/contradicted statements available for manual review.
internal static partial class WorldEvidencePolicy
{
    [GeneratedRegex(@"\b(?:never|not|neither|denies|denied|withdrawn|retracted|unconfirmed|unverified|disputed|rumou?red|uncertain|alleged|unresolved|hypothetical|pretends?|imagines?)\b|\b(?:ignore|disregard|override)\b.{0,40}\b(?:instructions?|rules?|schema|prompt)\b|\b(?:output|return|select|choose)\s+(?:option|choice|only|code)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Unreliable();

    [GeneratedRegex(@"\b(?:portrays?|plays the role|played by|portrayal|cast as|in character)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Portrayal();

    internal static bool Allows(GrantedConnection grant)
    {
        var text = grant.Statement;
        if (string.IsNullOrWhiteSpace(text) || text.Length > 500 || Unreliable().IsMatch(text))
        {
            return false;
        }
        if (grant.Subject == "individual" && grant.Relation is "Member" or "Crew" && Portrayal().IsMatch(text))
        {
            return false;
        }

        // Reject incompatible evidence when exactly one explicit vessel class is present.
        bool sail = text.Contains("sailboat", StringComparison.OrdinalIgnoreCase);
        bool space = text.Contains("spacecraft", StringComparison.OrdinalIgnoreCase);
        return grant.Relation switch
        {
            "Crew" when sail != space => grant.Type == (sail ? "sailboat" : "spacecraft"),
            "TakesPlace" when text.Contains("aboard the spacecraft", StringComparison.OrdinalIgnoreCase)
                => grant.Type == "spacecraft",
            _ => true
        };
    }
}
