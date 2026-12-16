using MediaEngine.Domain;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Services;

namespace MediaEngine.Application.Canonical;

/// <summary>
/// Whether a retail result may be applied to the field group it was chosen for (a TheTVDB series for a show, an album result for an
/// album, a Comic Vine volume for a run), and whether a provider may be used for a kind of media at all. Moved out of
/// <c>ItemCanonicalEndpoints</c> unchanged (health pass WP19 file 3).
/// </summary>
internal static class RetailCandidateRules
{
    internal static bool IsRetailProviderAllowed(string mediaType, string providerName, Guid providerId, string? fieldGroup = null) =>
        MediaTypeParser.Parse(mediaType) != MediaType.TV
        || (fieldGroup == "show" && string.Equals(providerName, "tmdb", StringComparison.OrdinalIgnoreCase)
            && providerId == WellKnownProviders.Tmdb)
        || (string.Equals(providerName, "tvdb", StringComparison.OrdinalIgnoreCase)
            && providerId == WellKnownProviders.Tvdb);

    internal static bool IsTvdbShowCandidate(string providerItemId, IReadOnlyDictionary<string, string> bridgeIds) =>
        bridgeIds.TryGetValue(BridgeIdKeys.TvdbId, out var showId)
        && string.Equals(providerItemId, showId, StringComparison.Ordinal)
        && !bridgeIds.ContainsKey(BridgeIdKeys.TvdbEpisodeId);

    internal static bool IsTvdbSeriesRecord(System.Text.Json.Nodes.JsonNode? remote, string expectedId) =>
        remote is not null
        && string.Equals(remote["id"]?.ToString(), expectedId, StringComparison.Ordinal);

    internal static bool IsRetailCandidateCompatible(
        CanonicalTargetPolicy policy,
        string providerName,
        string providerItemId,
        IReadOnlyDictionary<string, string> bridgeIds,
        out string? incompatibility)
    {
        incompatibility = null;
        if (policy.MediaType == MediaType.TV.ToString() && policy.TargetFieldGroup == "show"
            && (string.Equals(providerName, "tmdb", StringComparison.OrdinalIgnoreCase)
                ? !bridgeIds.TryGetValue(BridgeIdKeys.TmdbId, out var id) || id != providerItemId
                    || !int.TryParse(id, out var number) || number <= 0 || id != number.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    || bridgeIds.ContainsKey(BridgeIdKeys.TmdbEpisodeId) || bridgeIds.ContainsKey(BridgeIdKeys.TvdbEpisodeId)
                : !IsTvdbShowCandidate(providerItemId, bridgeIds)))
        {
            incompatibility = "Select a TheTVDB or TMDB series result to match the show; an episode or season result cannot be applied to the series.";
            return false;
        }

        if (policy.TargetFieldGroup == "album"
            && bridgeIds.ContainsKey(BridgeIdKeys.MusicBrainzRecordingId)
            && !bridgeIds.ContainsKey(BridgeIdKeys.MusicBrainzReleaseId)
            && !bridgeIds.ContainsKey(BridgeIdKeys.MusicBrainzReleaseGroupId)
            && !bridgeIds.ContainsKey(BridgeIdKeys.AppleMusicCollectionId))
        {
            incompatibility = "Select an album result to match the album; this result only identifies an individual track.";
            return false;
        }

        if (policy.TargetFieldGroup == "track"
            && (bridgeIds.ContainsKey(BridgeIdKeys.MusicBrainzReleaseId)
                || bridgeIds.ContainsKey(BridgeIdKeys.MusicBrainzReleaseGroupId)
                || bridgeIds.ContainsKey(BridgeIdKeys.AppleMusicCollectionId))
            && !bridgeIds.ContainsKey(BridgeIdKeys.MusicBrainzRecordingId)
            && !bridgeIds.ContainsKey(BridgeIdKeys.AppleMusicId)
            && !bridgeIds.ContainsKey(BridgeIdKeys.Isrc))
        {
            incompatibility = "Select a track result to match this song; this result only identifies an album.";
            return false;
        }

        if (policy.MediaType == MediaType.Comics.ToString()
            && policy.TargetFieldGroup == "series"
            && (string.Equals(providerName, "comicvine", StringComparison.OrdinalIgnoreCase)
                || string.Equals(providerName, "comic_vine", StringComparison.OrdinalIgnoreCase))
            && !bridgeIds.ContainsKey(BridgeIdKeys.ComicVineVolumeId))
        {
            incompatibility = "Select a Comic Vine volume result to match the series; an issue result cannot be applied to the series.";
            return false;
        }

        return true;
    }

    internal static string? ValidateComicIssueVolumeAlignment(string? confirmedVolumeId, string? candidateVolumeId)
    {
        if (string.IsNullOrWhiteSpace(confirmedVolumeId))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(candidateVolumeId))
        {
            return "This Comic Vine issue result does not identify its run. Choose an issue result with a Comic Vine volume before applying it to the confirmed run.";
        }

        return string.Equals(confirmedVolumeId, candidateVolumeId, StringComparison.OrdinalIgnoreCase)
            ? null
            : "This Comic Vine issue result belongs to a different run than the run already matched for this issue. Match the run first or choose an issue from the current run.";
    }
}
