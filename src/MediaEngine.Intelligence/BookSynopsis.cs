using MediaEngine.Domain;
using MediaEngine.Domain.Entities;

namespace MediaEngine.Intelligence;

/// <summary>Remove obvious retail boilerplate from plain-text book synopses before arbitration.</summary>
internal static class BookSynopsis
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

            var text = BookSynopsisText.Clean(claim.ClaimValue);
            if (text is null)
            {
                continue;
            }

            // Keep the original claim untouched for the editor, evidence and later rescoring.
            yield return text != claim.ClaimValue ? new MetadataClaim
            {
                Id = claim.Id,
                EntityId = claim.EntityId,
                ProviderId = claim.ProviderId,
                DecisionSourceProviderId = claim.DecisionSourceProviderId,
                ObservationSetId = claim.ObservationSetId,
                IsCurrent = claim.IsCurrent,
                SupersededAt = claim.SupersededAt,
                ClaimKey = claim.ClaimKey,
                ClaimValue = text,
                Confidence = claim.Confidence,
                ClaimedAt = claim.ClaimedAt,
            } : claim;
        }
    }
}
