using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MediaEngine.Contracts.Review;
using MediaEngine.Domain;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Jobs;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Intelligence.Contracts;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using static MediaEngine.Providers.Workers.Retail.RetailAttemptRules;
using static MediaEngine.Providers.Workers.Retail.RetailCandidateRules;

namespace MediaEngine.Providers.Workers.Retail;

/// <summary>
/// Applies one track of an accepted Apple album to a queued music job: picks the track, scores it, writes its claims and settles the job.
/// </summary>
public sealed class RetailMusicTrackApplier
{
    private readonly IRetailCandidateRepository _candidateRepo;
    private readonly IIdentityJobRepository _jobRepo;
    private readonly IWorkRepository _workRepo;
    private readonly StageOutcomeFactory _outcomeFactory;
    private readonly TimelineRecorder _timeline;
    private readonly IRetailMatchScoringService _retailScoring;
    private readonly RetailCandidateScorer _candidateScorer;
    private readonly PostPipelineService _postPipeline;
    private readonly CoverArtWorker _coverArtWorker;
    private readonly RetailClaimWriter _claimWriter;
    private readonly RetailPeopleEnrichment _people;
    private readonly ILogger<RetailMatchWorker> _logger;

    public RetailMusicTrackApplier(
        IRetailCandidateRepository candidateRepo,
        IIdentityJobRepository jobRepo,
        IWorkRepository workRepo,
        StageOutcomeFactory outcomeFactory,
        TimelineRecorder timeline,
        IRetailMatchScoringService retailScoring,
        RetailCandidateScorer candidateScorer,
        PostPipelineService postPipeline,
        CoverArtWorker coverArtWorker,
        RetailClaimWriter claimWriter,
        RetailPeopleEnrichment people,
        ILogger<RetailMatchWorker> logger)
    {
        _candidateRepo = candidateRepo;
        _jobRepo = jobRepo;
        _workRepo = workRepo;
        _outcomeFactory = outcomeFactory;
        _timeline = timeline;
        _retailScoring = retailScoring;
        _candidateScorer = candidateScorer;
        _postPipeline = postPipeline;
        _coverArtWorker = coverArtWorker;
        _claimWriter = claimWriter;
        _people = people;
        _logger = logger;
    }

    /// <summary>
    /// Finds the best-matching track for the given job from the album track list,
    /// builds claims from that track's data, scores, and transitions the job.
    /// </summary>
    internal async Task ApplyMusicTrackAsync(
        IdentityJob job,
        IReadOnlyDictionary<string, string> fileHints,
        IReadOnlyList<JsonNode> allTracks,
        string collectionId,
        IExternalMetadataProvider? appleProvider,
        double retailAcceptThreshold,
        double retailAmbiguousThreshold,
        CancellationToken ct)
    {
        var fileTitle = fileHints.GetValueOrDefault(MetadataFieldConstants.Title);
        var fileTrackNumber = fileHints.GetValueOrDefault(MetadataFieldConstants.TrackNumber);
        var fileDiscNumber = fileHints.GetValueOrDefault("disc_number");

        var hasFileDuration = TryGetDurationSeconds(fileHints, out var fileDurationSeconds);

        // Find the best-matching track by combining title, track number, and duration.
        // Track numbers are helpful corroboration, but they should not overpower a clearly
        // wrong title on compilation albums or alternate editions.
        JsonNode? bestTrack = null;
        double bestMatchScore = -1.0;

        foreach (var track in allTracks)
        {
            var trackNumNode = track["trackNumber"]?.GetValue<long?>() is { } tn ? tn.ToString() : null;
            var discNumNode = track["discNumber"]?.GetValue<long?>() is { } dn ? dn.ToString() : null;
            var trackName = track["trackName"]?.GetValue<string>();
            var candidateHasDurationForMatch = TryGetDurationSeconds(track["trackTimeMillis"]?.GetValue<long?>(), out var candidateDurationSecondsForMatch);
            var trackNumberMatchesForMatch = !string.IsNullOrWhiteSpace(fileTrackNumber)
                && !string.IsNullOrWhiteSpace(trackNumNode)
                && string.Equals(fileTrackNumber.Trim(), trackNumNode.Trim(), StringComparison.Ordinal);
            var discNumberMatchesForMatch = string.IsNullOrWhiteSpace(fileDiscNumber)
                || string.IsNullOrWhiteSpace(discNumNode)
                || string.Equals(fileDiscNumber.Trim(), discNumNode.Trim(), StringComparison.Ordinal);
            var durationCorroboratesForMatch = hasFileDuration
                && candidateHasDurationForMatch
                && DurationsCorroborate(fileDurationSeconds, candidateDurationSecondsForMatch);

            double matchScore = !string.IsNullOrWhiteSpace(fileTitle) && !string.IsNullOrWhiteSpace(trackName)
                ? RetailTextSimilarity.ComputeWordOverlap(fileTitle, trackName)
                : 0.0;

            if (trackNumberMatchesForMatch && discNumberMatchesForMatch)
            {
                matchScore += string.IsNullOrWhiteSpace(fileTitle) ? 0.70 : 0.25;
            }
            else if (!string.IsNullOrWhiteSpace(fileTrackNumber) && !string.IsNullOrWhiteSpace(trackNumNode))
            {
                matchScore -= discNumberMatchesForMatch ? 0.10 : 0.25;
            }

            if (durationCorroboratesForMatch)
            {
                matchScore += 0.15;
            }
            else if (trackNumberMatchesForMatch && !durationCorroboratesForMatch && hasFileDuration && candidateHasDurationForMatch)
            {
                matchScore -= 0.10;
            }

            matchScore = Math.Clamp(matchScore, 0.0, 1.0);

            if (matchScore > bestMatchScore)
            {
                bestMatchScore = matchScore;
                bestTrack = track;
            }
        }

        if (bestTrack is null || bestMatchScore < 0.30)
        {
            // No reasonable track match found — route to no-match.
            await _jobRepo.UpdateStateAsync(job.Id, IdentityJobState.RetailNoMatch, ct: ct);
            await _people.EnrichPeopleWithoutMediaMatchAsync(job.EntityId, ct).ConfigureAwait(false);
            await _outcomeFactory.RecordRetailNoMatchAsync(
                job.EntityId, job.MediaType, ct);
            var titleHint = fileHints.GetValueOrDefault(MetadataFieldConstants.Title) ?? "(unknown)";
            await _timeline.RecordRetailNoMatchAsync(job.EntityId, titleHint, ct);

            _logger.LogInformation(
                "Music: no track match (score {Score:F2}) for '{Title}' in album collectionId={CollectionId} (entity {EntityId})",
                bestMatchScore, fileTitle ?? "(unknown)", collectionId, job.EntityId);
            return;
        }

        // Build claims from the matched track node.
        var claims = BuildMusicTrackClaims(bestTrack, collectionId);

        var candidateTitle = bestTrack["trackName"]?.GetValue<string>();
        var candidateAuthor = bestTrack["artistName"]?.GetValue<string>();
        var candidateYear = bestTrack["releaseDate"]?.GetValue<string>()?.Length >= 4
            ? bestTrack["releaseDate"]!.GetValue<string>()![..4]
            : null;
        var candidateTrackCount = bestTrack["trackCount"]?.GetValue<long?>();

        var retailScore = _retailScoring.ScoreCandidate(
            fileHints, candidateTitle, candidateAuthor, candidateYear, MediaType.Music,
            extendedMetadata: BuildCandidateExtendedMetadata(claims));
        var candidateTrackNumber = bestTrack["trackNumber"]?.GetValue<long?>()?.ToString();
        var trackNumberMatches = !string.IsNullOrWhiteSpace(fileTrackNumber)
            && !string.IsNullOrWhiteSpace(candidateTrackNumber)
            && string.Equals(fileTrackNumber.Trim(), candidateTrackNumber.Trim(), StringComparison.Ordinal);
        var hasCandidateDuration = TryGetDurationSeconds(bestTrack["trackTimeMillis"]?.GetValue<long?>(), out var candidateDurationSeconds);
        var durationCorroborates = hasFileDuration
            && hasCandidateDuration
            && DurationsCorroborate(fileDurationSeconds, candidateDurationSeconds);
        var fileAlbum = fileHints.GetValueOrDefault(MetadataFieldConstants.Album);
        var candidateAlbum = bestTrack["collectionName"]?.GetValue<string>();
        var albumCorroborates = !string.IsNullOrWhiteSpace(fileAlbum)
            && MusicAlbumIdentity.IsSameTrackList(fileAlbum, candidateAlbum);
        var yearCorroborates = retailScore.YearScore >= 0.80;
        var singleTrackRelease = candidateTrackCount == 1;
        var strongSingleTrackIdentity = singleTrackRelease
            && retailScore.TitleScore >= 0.95
            && retailScore.AuthorScore >= 0.85;
        var strongCanonicalTrackIdentity = retailScore.TitleScore >= 0.95
            && retailScore.AuthorScore >= 0.85
            && (albumCorroborates || yearCorroborates);
        var decision = _candidateScorer.EvaluateDecision(
            fileHints,
            candidateTitle,
            candidateAuthor,
            candidateYear,
            retailScore,
            retailScore.CompositeScore,
            retailAcceptThreshold,
            retailAmbiguousThreshold,
            "grouped_music",
            autoAcceptCapReasons: trackNumberMatches
                || durationCorroborates
                || strongSingleTrackIdentity
                || strongCanonicalTrackIdentity
                ? null
                : ["requires_track_number_or_duration_corroboration"]);

        var providerId = appleProvider?.ProviderId ?? Guid.Empty;

        var bridgeIdsJson = BuildBridgeIdsJson(claims);

        var candidate = new RetailMatchCandidate
        {
            JobId = job.Id,
            ProviderId = providerId,
            ProviderName = "apple_api",
            ProviderItemId = bestTrack["trackId"]?.GetValue<long?>()?.ToString(),
            Rank = 1,
            Title = candidateTitle ?? "(unknown)",
            Creator = candidateAuthor,
            Year = candidateYear,
            ScoreTotal = decision.FinalScore,
            ScoreBreakdownJson = _candidateScorer.BuildScoreBreakdownJson(
                retailScore,
                decision,
                "grouped_music",
                new Dictionary<string, object?>
                {
                    ["track_match_score"] = Math.Round(bestMatchScore, 4),
                    ["track_number_matches"] = trackNumberMatches,
                    ["duration_corroborates"] = durationCorroborates,
                    ["album_corroborates"] = albumCorroborates,
                    ["year_corroborates"] = yearCorroborates,
                    ["single_track_release"] = singleTrackRelease,
                    ["strong_single_track_identity"] = strongSingleTrackIdentity,
                    ["strong_canonical_track_identity"] = strongCanonicalTrackIdentity,
                    ["file_duration_seconds"] = hasFileDuration ? fileDurationSeconds : null,
                    ["candidate_duration_seconds"] = hasCandidateDuration ? candidateDurationSeconds : null,
                }),
            BridgeIdsJson = bridgeIdsJson,
            ImageUrl = RetailRequestBuilder.BuildAppleCoverUrl(bestTrack["artworkUrl100"]?.GetValue<string>()),
            Outcome = decision.Outcome,
        };

        await _candidateRepo.InsertBatchAsync([candidate], ct);

        if (decision.Outcome != "Rejected")
        {
            // Phase 3c: fetch lineage so parent-scope claims (album, artist,
            // year, cover) mirror onto the album Work in addition to the track.
            WorkLineage? lineage = null;
            try { lineage = await _workRepo.GetLineageByAssetAsync(job.EntityId, ct); }
            catch (Exception ex)
            {
                _logger.LogDebug(ex,
                    "Phase 3c: lineage lookup failed for music track {EntityId} — parent mirror skipped",
                    job.EntityId);
            }

            await _claimWriter.PersistClaimsAndBridgeIdsAsync(job.EntityId, claims, providerId, lineage, ct);
        }

        if (decision.Outcome == "AutoAccepted")
        {
            await _jobRepo.SetSelectedCandidateAsync(job.Id, candidate.Id, ct);
            await _jobRepo.UpdateStateAsync(job.Id, IdentityJobState.RetailMatched, ct: ct);
            await _timeline.RecordRetailMatchedAsync(
                job.EntityId, "apple_api", 1, ct);

            _logger.LogInformation(
                "Music: track '{FileTitle}' → '{MatchedTitle}' from Apple iTunes album lookup (score {Score:F2}) [entity {EntityId}]",
                fileTitle ?? "(unknown)", candidateTitle, decision.FinalScore, job.EntityId);

            try
            {
                await _postPipeline.EvaluateAndOrganizeAsync(
                    job.EntityId, job.Id, wikidataQid: null, ct)
                    .ConfigureAwait(false);
                await _coverArtWorker.DownloadAndPersistAsync(job.EntityId, wikidataQid: null, ct)
                    .ConfigureAwait(false);
            }
            catch (Exception orgEx) when (orgEx is not OperationCanceledException)
            {
                _logger.LogWarning(orgEx,
                    "Music: post-retail organization failed for entity {EntityId} — pipeline continues",
                    job.EntityId);
            }
        }
        else if (decision.Outcome == "Ambiguous")
        {
            await _jobRepo.SetSelectedCandidateAsync(job.Id, candidate.Id, ct);
            await _jobRepo.UpdateStateAsync(job.Id, IdentityJobState.RetailMatchedNeedsReview, ct: ct);
            await _outcomeFactory.CreateRetailAmbiguousAsync(
                job.EntityId, job.MediaType, decision.FinalScore, ct, [candidate], candidate);
            await _timeline.RecordRetailMatchedAsync(
                job.EntityId, "apple_api", 1, ct);

            _logger.LogInformation(
                "Music: track '{FileTitle}' → '{MatchedTitle}' ambiguous on Apple iTunes (score {Score:F2}, needs review) [entity {EntityId}]",
                fileTitle ?? "(unknown)", candidateTitle, decision.FinalScore, job.EntityId);
        }
        else
        {
            await _jobRepo.UpdateStateAsync(job.Id, IdentityJobState.RetailNoMatch, ct: ct);
            await _people.EnrichPeopleWithoutMediaMatchAsync(job.EntityId, ct).ConfigureAwait(false);
            await _outcomeFactory.RecordRetailNoMatchAsync(
                job.EntityId, job.MediaType, ct);
            var titleHint = fileHints.GetValueOrDefault(MetadataFieldConstants.Title) ?? "(unknown)";
            await _timeline.RecordRetailNoMatchAsync(job.EntityId, titleHint, ct);

            _logger.LogInformation(
                "Music: track '{FileTitle}' rejected — score {Score:F2} below thresholds [entity {EntityId}]",
                fileTitle ?? "(unknown)", decision.FinalScore, job.EntityId);
        }
    }

    /// <summary>
    /// Builds <see cref="ProviderClaim"/> list from a raw Apple track JSON node.
    /// Maps the same fields as the <c>apple_api</c> Music field_mappings in config.
    /// </summary>
    private static IReadOnlyList<ProviderClaim> BuildMusicTrackClaims(JsonNode track, string collectionId)
    {
        var claims = new List<ProviderClaim>();

        void Add(string key, string? value, double confidence)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                claims.Add(new ProviderClaim(key, value, confidence));
            }
        }

        Add(MetadataFieldConstants.Title, track["trackName"]?.GetValue<string>(), 0.80);
        Add(MetadataFieldConstants.Author, track["artistName"]?.GetValue<string>(), 0.80);
        Add(MetadataFieldConstants.Artist, track["artistName"]?.GetValue<string>(), 0.80);
        Add(MetadataFieldConstants.Album, track["collectionName"]?.GetValue<string>(), 0.85);
        Add(MetadataFieldConstants.Genre, track["primaryGenreName"]?.GetValue<string>(), 0.70);

        var releaseDate = track["releaseDate"]?.GetValue<string>();
        if (!string.IsNullOrWhiteSpace(releaseDate) && releaseDate.Length >= 4)
        {
            Add(MetadataFieldConstants.Year, releaseDate[..4], 0.80);
        }

        Add(MetadataFieldConstants.TrackNumber,
            track["trackNumber"]?.GetValue<long?>()?.ToString(), 0.90);
        Add("disc_number",
            track["discNumber"]?.GetValue<long?>()?.ToString(), 0.90);
        Add("disc_count",
            track["discCount"]?.GetValue<long?>()?.ToString(), 0.90);
        Add("track_count",
            track["trackCount"]?.GetValue<long?>()?.ToString(), 0.90);
        var durationMillis = track["trackTimeMillis"]?.GetValue<long?>();
        if (durationMillis is > 0)
        {
            Add(
                MetadataFieldConstants.DurationField,
                (durationMillis.Value / 60000d).ToString("0.###", CultureInfo.InvariantCulture),
                0.90);
        }

        // Bridge IDs.
        Add(BridgeIdKeys.AppleMusicId,
            track["trackId"]?.GetValue<long?>()?.ToString(), 0.95);
        Add(BridgeIdKeys.AppleMusicCollectionId,
            collectionId, 0.95);
        Add(BridgeIdKeys.AppleArtistId,
            track["artistId"]?.GetValue<long?>()?.ToString(), 0.90);

        // Cover art — scale up from 100px to full-res.
        var artworkUrl = RetailRequestBuilder.BuildAppleCoverUrl(track["artworkUrl100"]?.GetValue<string>());
        if (!string.IsNullOrWhiteSpace(artworkUrl))
        {
            claims.Add(new ProviderClaim(MetadataFieldConstants.CoverUrl, artworkUrl, 0.90));
        }

        return claims;
    }

    // ── TV group processing ──────────────────────────────────────────────────
}
