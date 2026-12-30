using System.Text.RegularExpressions;
using MediaEngine.Domain;
using MediaEngine.Domain.Entities;

namespace MediaEngine.Intelligence;

/// <summary>Remove obvious retail boilerplate from plain-text book synopses before arbitration.</summary>
internal static partial class BookSynopsis
{
    public static IEnumerable<MetadataClaim> Candidates(IEnumerable<MetadataClaim> observations)
    {
        foreach (var claim in observations)
        {
            if (claim.IsUserLocked || WellKnownProviders.IsUserSource(claim.ProviderId)
                || WellKnownProviders.IsFileSource(claim.ProviderId))
            {
                yield return claim;
                continue;
            }

            var paragraphs = new List<string>();
            var changed = false;
            foreach (var raw in claim.ClaimValue.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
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

            if (paragraphs.Count == 0)
            {
                // Let another eligible source win. Praise alone is not a synopsis.
                continue;
            }

            // Keep the original claim untouched for the editor, evidence and later rescoring.
            yield return changed ? new MetadataClaim
            {
                Id = claim.Id,
                EntityId = claim.EntityId,
                ProviderId = claim.ProviderId,
                DecisionSourceProviderId = claim.DecisionSourceProviderId,
                ObservationSetId = claim.ObservationSetId,
                IsCurrent = claim.IsCurrent,
                SupersededAt = claim.SupersededAt,
                ClaimKey = claim.ClaimKey,
                ClaimValue = string.Join("\n\n", paragraphs),
                Confidence = claim.Confidence,
                ClaimedAt = claim.ClaimedAt,
            } : claim;
        }
    }

    // Keep unranked narrative mentions (e.g. “A bestseller vanishes from a bookshop.”).
    [GeneratedRegex(@"^(?:the +|a +|an +)?(?:instant +)?(?:#\s*\d{1,3} +(?:new york times +|sunday times +|international +|national +)?|(?:new york times|sunday times|international|national) +)best[ -]?seller(?:[!.:—–-]+\s*|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Ranking();

    [GeneratedRegex(@"^(?:(?:pre-?order|buy|order) +(?:now|today|your copy(?: now| today)?)[!.]*|(?:praise|reviews) +for +(?:the +book:?|[^.!?]+:)|[""“][^""”]+[""”]\s*(?:—|–|--)\s*[\p{L}][\p{L}\p{M} .,’'-]{1,85})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex RetailLine();
}
