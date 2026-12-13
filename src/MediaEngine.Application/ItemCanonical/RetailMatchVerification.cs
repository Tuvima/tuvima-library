using MediaEngine.Application.Canonical;
using MediaEngine.Application.Metadata;
using MediaEngine.Domain.Services;
using MediaEngine.Domain;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Services;
using MediaEngine.Storage.Contracts;
using static MediaEngine.Application.Canonical.RetailCandidateRules;

namespace MediaEngine.Application.ItemCanonical;

/// <summary>
/// The checks a retail match makes with the provider before it is previewed or saved: a TheTVDB episode must belong to its show in the
/// selected order, a music track must be on the release it names, a Comic Vine issue must belong to the run it is matched to. Each
/// answers null when the choice stands, or the refusal. Moved out of <c>ItemCanonicalEndpoints</c> unchanged (health pass WP19 file 3).
/// </summary>
internal static class RetailMatchVerification
{
    internal static async Task<ItemCanonicalFailure?> VerifyProviderParentChildRelationAsync(
        CanonicalTargetPolicy policy,
        string providerName,
        IReadOnlyDictionary<string, string> selectedBridgeIds,
        WorkLineage lineage,
        IBridgeIdRepository bridgeIds,
        ItemCanonicalWorkAssetContext context,
        MusicBrainzReleaseClient musicBrainz,
        AppleRetailClient apple,
        IEnumerable<IExternalMetadataProvider> externalProviders,
        CancellationToken ct)
    {
        if (policy.MediaType == MediaType.Music.ToString()
            && policy.TargetFieldGroup == "track"
            && string.Equals(providerName, "musicbrainz", StringComparison.OrdinalIgnoreCase)
            && selectedBridgeIds.TryGetValue(BridgeIdKeys.MusicBrainzRecordingId, out var recordingId))
        {
            if (!selectedBridgeIds.TryGetValue(BridgeIdKeys.MusicBrainzReleaseId, out var releaseId))
            {
                return ItemCanonicalOutcome.Conflict("This MusicBrainz track result does not identify an exact release. Choose a release-specific track result before changing the album.");
            }

            var release = await musicBrainz.FetchReleaseAsync(releaseId, ct);
            var containsRecording = MusicBrainzAlbumManifestJson.ContainsRecording(release?.ManifestJson, recordingId);
            if (containsRecording is null)
            {
                return ItemCanonicalOutcome.BadGateway("MusicBrainz verification is unavailable.", "MusicBrainz could not verify the selected track's release. Try again later.");
            }

            if (!containsRecording.Value)
            {
                return ItemCanonicalOutcome.Conflict("The selected MusicBrainz recording is not part of the selected release. Choose the release that contains this track.");
            }
        }

        if (policy.MediaType == MediaType.Music.ToString()
            && policy.TargetFieldGroup == "track"
            && (providerName.Equals("apple_api", StringComparison.OrdinalIgnoreCase)
                || providerName.Equals("apple_music", StringComparison.OrdinalIgnoreCase))
            && selectedBridgeIds.TryGetValue(BridgeIdKeys.AppleMusicId, out var trackId))
        {
            if (!selectedBridgeIds.TryGetValue(BridgeIdKeys.AppleMusicCollectionId, out var collectionId))
            {
                return ItemCanonicalOutcome.Conflict("This Apple Music track result has no album ID. Choose a track from an album result.");
            }
            try
            {
                var tracks = await apple.FetchAlbumTracksAsync(collectionId, "us", "en", ct);
                if (!tracks.Any(track => track["trackId"]?.ToString() == trackId))
                {
                    return ItemCanonicalOutcome.Conflict("The selected Apple Music track is not part of this album.");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return ItemCanonicalOutcome.BadGateway("Apple Music verification is unavailable.", "Try again later.");
            }
        }

        if (policy.MediaType == MediaType.Comics.ToString()
            && policy.TargetFieldGroup == "series"
            && (string.Equals(providerName, "comicvine", StringComparison.OrdinalIgnoreCase)
                || string.Equals(providerName, "comic_vine", StringComparison.OrdinalIgnoreCase))
            && selectedBridgeIds.TryGetValue(BridgeIdKeys.ComicVineVolumeId, out var selectedVolumeId))
        {
            var localIssue = await bridgeIds.FindAsync(lineage.TargetForSelfScope, BridgeIdKeys.ComicVineId, ct);
            if (localIssue is null || string.IsNullOrWhiteSpace(localIssue.IdValue))
            {
                // A run may be confirmed before its owned issues have individual
                // Comic Vine identities. Preserve that valid parent selection;
                // a later issue-level match will establish and verify its volume.
                return null;
            }

            var comicVine = externalProviders.FirstOrDefault(provider =>
                string.Equals(provider.Name, "comicvine", StringComparison.OrdinalIgnoreCase));
            if (comicVine is null)
            {
                return ItemCanonicalOutcome.BadGateway("Comic Vine verification is unavailable.", "Try again later.");
            }

            IReadOnlyList<ProviderClaim> claims;
            try
            {
                claims = await comicVine.FetchAsync(new ProviderLookupRequest
                {
                    EntityId = lineage.TargetForSelfScope,
                    EntityType = EntityType.Work,
                    MediaType = MediaType.Comics,
                    Title = context.WorkTitle,
                    Hints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        [BridgeIdKeys.ComicVineId] = localIssue.IdValue,
                    },
                }, ct);
            }
            catch (HttpRequestException)
            {
                // The adapter reports an unavailable or rejecting provider by throwing; treat it as "could not verify".
                return ItemCanonicalOutcome.BadGateway("Comic Vine verification is unavailable.", "Comic Vine could not verify this issue's run. Try again later.");
            }
            var resolvedVolumeId = claims.FirstOrDefault(claim =>
                string.Equals(claim.Key, BridgeIdKeys.ComicVineVolumeId, StringComparison.OrdinalIgnoreCase))?.Value;
            if (string.IsNullOrWhiteSpace(resolvedVolumeId))
            {
                return ItemCanonicalOutcome.BadGateway("Comic Vine verification is unavailable.", "Comic Vine could not verify this issue's run. Try again later.");
            }

            if (!string.Equals(resolvedVolumeId, selectedVolumeId, StringComparison.OrdinalIgnoreCase))
            {
                return ItemCanonicalOutcome.Conflict("This Comic Vine issue belongs to a different run. Choose the run reported for this issue.");
            }
        }

        if (policy.MediaType == MediaType.Comics.ToString()
            && policy.TargetFieldGroup == "issue"
            && (string.Equals(providerName, "comicvine", StringComparison.OrdinalIgnoreCase)
                || string.Equals(providerName, "comic_vine", StringComparison.OrdinalIgnoreCase)))
        {
            var currentRun = await bridgeIds.FindAsync(lineage.TargetForParentScope, BridgeIdKeys.ComicVineVolumeId, ct);
            if (!string.IsNullOrWhiteSpace(currentRun?.IdValue))
            {
                selectedBridgeIds.TryGetValue(BridgeIdKeys.ComicVineVolumeId, out var candidateVolumeId);
                var conflict = ValidateComicIssueVolumeAlignment(currentRun.IdValue, candidateVolumeId);
                if (conflict is not null)
                {
                    return ItemCanonicalOutcome.Conflict(conflict);
                }
            }
        }

        return null;
    }

    internal static async Task<(ItemCanonicalFailure? Error, string? VerifiedShowName)> VerifyTvdbEpisodeMoveAsync(
        ProviderApiClient tvdb,
        string candidateId,
        ICanonicalValueRepository canonicals,
        Guid rootWorkId,
        IReadOnlyDictionary<string, string> bridgeIds,
        IReadOnlyDictionary<string, string> fields,
        CancellationToken ct)
    {
        if (!tvdb.IsConfigured("tvdb"))
        {
            return (ItemCanonicalOutcome.BadRequest("Connect TheTVDB in Settings before moving an episode."), null);
        }
        if (!bridgeIds.TryGetValue(BridgeIdKeys.TvdbId, out var seriesId)
            || !bridgeIds.TryGetValue(BridgeIdKeys.TvdbEpisodeId, out var episodeId)
            || !string.Equals(episodeId, candidateId, StringComparison.Ordinal)
            || !seriesId.All(char.IsAsciiDigit) || !episodeId.All(char.IsAsciiDigit)
            || !fields.TryGetValue(MetadataFieldConstants.ShowName, out var showName)
            || string.IsNullOrWhiteSpace(showName)
            || !fields.TryGetValue(MetadataFieldConstants.SeasonNumber, out var seasonText)
            || !int.TryParse(seasonText, out var seasonNumber)
            || !fields.TryGetValue(MetadataFieldConstants.EpisodeNumber, out var episodeText)
            || !int.TryParse(episodeText, out var episodeNumber))
        {
            return (ItemCanonicalOutcome.Conflict("Choose a TheTVDB episode result with an exact show, season, and episode identity."), null);
        }

        try
        {
            var show = await tvdb.GetAsync("tvdb", "series_extended", ProviderApiClient.Args(("id", seriesId)), ct);
            var episode = await tvdb.GetAsync("tvdb", "episode_extended", ProviderApiClient.Args(("id", episodeId)), ct);
            var order = await TvMatchOrderReader.ReadAsync(canonicals, rootWorkId, seriesId, ct);
            var orderedEpisodes = await tvdb.GetAllPagesAsync("tvdb", "series_episodes", ProviderApiClient.Args(("id", seriesId), ("season_type", order), ("lang", "eng")), ct);
            var error = ValidateTvdbEpisodeMoveEvidence(seriesId, episodeId, seasonNumber, episodeNumber,
                show, episode, orderedEpisodes, order);
            if (error is not null)
            {
                return (error, null);
            }
            var translation = await tvdb.GetAsync("tvdb", "series_translation", ProviderApiClient.Args(("id", seriesId)), ct);
            var verifiedShowName = translation?["name"]?.ToString() ?? show?["name"]?.ToString();
            if (string.IsNullOrWhiteSpace(verifiedShowName))
            {
                return (ItemCanonicalOutcome.Conflict("TheTVDB did not provide a verified show name for this episode."), null);
            }
            return (null, verifiedShowName);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (ItemCanonicalOutcome.BadGateway("TheTVDB verification is unavailable.",
                "Try matching the episode again later."), null);
        }
    }

    internal static ItemCanonicalFailure? ValidateTvdbEpisodeMoveEvidence(
        string seriesId,
        string episodeId,
        int seasonNumber,
        int episodeNumber,
        System.Text.Json.Nodes.JsonNode? show,
        System.Text.Json.Nodes.JsonNode? episode,
        IReadOnlyList<System.Text.Json.Nodes.JsonNode> orderedEpisodes, string order = "default")
    {
        static string? Value(System.Text.Json.Nodes.JsonNode? node, string key) => node?[key]?.ToString();
        if (show is null || episode is null || Value(show, "id") != seriesId
            || Value(episode, "id") != episodeId || Value(episode, "seriesId") != seriesId)
        {
            return ItemCanonicalOutcome.Conflict("The selected TheTVDB episode does not belong to that show.");
        }

        var season = TvdbShowOrderRules.FindTvdbSeason(show, seasonNumber, order);
        var ordered = orderedEpisodes.FirstOrDefault(node => Value(node, "id") == episodeId);
        if (season is null || ordered is null
            || !TvdbShowOrderRules.IsTvdbEpisodeInSeason(ordered, season)
            // The standalone episode endpoint reports default numbering even for DVD and absolute orders.
            || (order == "default" && (Value(episode, "seasonNumber") != seasonNumber.ToString(System.Globalization.CultureInfo.InvariantCulture)
                || Value(episode, "number") != episodeNumber.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            || Value(ordered, "number") != episodeNumber.ToString(System.Globalization.CultureInfo.InvariantCulture))
        {
            return ItemCanonicalOutcome.Conflict("The selected episode is outside that show's selected season and episode order.");
        }
        return null;
    }
}
