using MediaEngine.Domain;
using MediaEngine.Processors.Models;

namespace MediaEngine.Ingestion.Detection;

/// <summary>
/// Turns what <see cref="NfoHintReader"/> found into claims, in the order of spec "NFO IDs as match evidence" D4, D5 and D7.
/// An NFO ID is as strong as an ID in a folder name. Details inside the media file and the folder or file name come first;
/// when the NFO names a different title than one of them for the same ID kind, neither is trusted as exact.
/// </summary>
public static class NfoClaimSeeder
{
    public sealed record Result(IReadOnlyList<ExtractedClaim> Claims, IReadOnlyList<string> Added, IReadOnlyList<string> Conflicts);

    public static Result Apply(IReadOnlyList<ExtractedClaim> claims, NfoHints hints)
    {
        var list = new List<ExtractedClaim>(claims);
        var added = new List<string>();
        var conflicts = new List<string>();

        var evidence = new Dictionary<string, string>(hints.BridgeIds, StringComparer.OrdinalIgnoreCase);
        if (hints.TvdbSeasonType is { } type)
        {
            evidence[MetadataFieldConstants.TvdbSeasonType] = type;
        }

        if (hints.EpisodeGroupId is { } group)
        {
            evidence[MetadataFieldConstants.EpisodeGroupId] = group;
        }

        foreach (var (key, value) in evidence)
        {
            var existing = list.Where(c => c.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).ToList();
            if (existing.Count == 0)
            {
                list.Add(new ExtractedClaim { Key = key, Value = value, Confidence = ClaimConfidence.BridgeId });
                added.Add(key);
            }
            else if (existing.Any(c => !string.Equals(c.Value?.Trim(), value, StringComparison.OrdinalIgnoreCase)))
            {
                // D5: disagreement is never settled silently. Neither ID is kept as exact, so normal search runs.
                list.RemoveAll(c => c.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
                conflicts.Add(key);
            }
        }

        // D7: an episode file's own numbers only when the file name gave none.
        bool Has(string key) => list.Any(c => c.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (hints.Season is { } season && hints.Episode is { } episode
            && !Has(MetadataFieldConstants.SeasonNumber) && !Has(MetadataFieldConstants.EpisodeNumber))
        {
            list.Add(new ExtractedClaim { Key = MetadataFieldConstants.SeasonNumber, Value = season.ToString(System.Globalization.CultureInfo.InvariantCulture), Confidence = 0.6 });
            list.Add(new ExtractedClaim { Key = MetadataFieldConstants.EpisodeNumber, Value = episode.ToString(System.Globalization.CultureInfo.InvariantCulture), Confidence = 0.6 });
            added.Add("season_episode");
        }

        return new Result(list, added, conflicts);
    }
}
