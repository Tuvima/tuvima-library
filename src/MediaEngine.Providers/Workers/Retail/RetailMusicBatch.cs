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
/// Groups queued music tracks by album and matches each album with one Apple album lookup instead of one search per track.
/// </summary>
public sealed class RetailMusicBatch
{
    private readonly IEnrichmentConcurrencyLimiter _concurrency;
    private readonly IIdentityJobRepository _jobRepo;
    private readonly IWorkRepository _workRepo;
    private readonly AppleRetailClient _appleClient;
    private readonly IEnumerable<IExternalMetadataProvider> _providers;
    private readonly RetailExecutionSettings _settings;
    private readonly RetailFileHints _fileHints;
    private readonly RetailJobProcessor _processor;
    private readonly RetailMusicTrackApplier _trackApplier;
    private readonly MusicAlbumManifestWriter _manifestWriter;
    private readonly ILogger<RetailMatchWorker> _logger;

    public RetailMusicBatch(
        IEnrichmentConcurrencyLimiter concurrencyLimiter,
        IIdentityJobRepository jobRepo,
        IWorkRepository workRepo,
        AppleRetailClient appleClient,
        IEnumerable<IExternalMetadataProvider> providers,
        RetailExecutionSettings settings,
        RetailFileHints fileHints,
        RetailJobProcessor processor,
        RetailMusicTrackApplier trackApplier,
        MusicAlbumManifestWriter manifestWriter,
        ILogger<RetailMatchWorker> logger)
    {
        _concurrency = concurrencyLimiter;
        _jobRepo = jobRepo;
        _workRepo = workRepo;
        _appleClient = appleClient;
        _providers = providers;
        _settings = settings;
        _fileHints = fileHints;
        _processor = processor;
        _trackApplier = trackApplier;
        _manifestWriter = manifestWriter;
        _logger = logger;
    }

    // ── Music group processing ──────────────────────────────────────────────

    /// <summary>
    /// Groups Music jobs by album (artist+album) and processes each group with
    /// a single Apple album search + album track lookup instead of per-track calls.
    /// </summary>
    internal async Task ProcessMusicBatchAsync(IReadOnlyList<IdentityJob> jobs, CancellationToken ct)
    {
        // Load hints for every job first (one DB call per job, in parallel would be ideal
        // but claim repo may not support concurrent reads — keep sequential to be safe).
        var jobHints = await _fileHints.BuildFileHintsBatchAsync(jobs.Select(job => job.EntityId).ToList(), ct)
            .ConfigureAwait(false);

        // Group exact releases first. Keep unrelated singles without album evidence apart.
        var groups = jobs
            .GroupBy(j => BuildAlbumKey(jobHints[j.EntityId], j.EntityId))
            .ToList();

        _logger.LogInformation(
            "Music: grouping {TrackCount} track(s) into {GroupCount} album group(s) for retail match",
            jobs.Count, groups.Count);

        var groupTasks = groups
            .Select(group => _concurrency.RunAsync(
                EnrichmentWorkKind.RetailProvider,
                token => ProcessMusicGroupWithFallbackAsync(group.Key, group.ToList(), jobHints, token),
                ct))
            .ToList();
        await Task.WhenAll(groupTasks).ConfigureAwait(false);
    }

    private async Task ProcessMusicGroupWithFallbackAsync(
        string groupKey,
        IReadOnlyList<IdentityJob> groupJobs,
        IReadOnlyDictionary<Guid, Dictionary<string, string>> jobHints,
        CancellationToken ct)
    {
        using var timeoutCts = StageTimeoutClock.Start(ct, TimeSpan.FromSeconds(
            Math.Max(1, _settings.GetExecutionSnapshot().Hydration.Stage1TimeoutSeconds)));
        try
        {
            await ProcessMusicGroupAsync(groupJobs, jobHints, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            var timeout = new TimeoutException(
                $"Music album identification exceeded the configured {_settings.GetExecutionSnapshot().Hydration.Stage1TimeoutSeconds}-second timeout.");
            foreach (var job in groupJobs)
            {
                await IdentityJobRetryPolicy.ScheduleRetryOrDeadLetterAsync(
                    _jobRepo,
                    job,
                    IdentityJobState.Queued,
                    timeout,
                    _settings.GetExecutionSnapshot().Hydration,
                    ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex,
                "Music: album group '{Key}' failed; falling back to per-track search for {Count} job(s)",
                groupKey, groupJobs.Count);

            foreach (var job in groupJobs)
            {
                try { await _processor.ProcessJobAsync(job, ct).ConfigureAwait(false); }
                catch (Exception innerEx) when (innerEx is not OperationCanceledException)
                {
                    _logger.LogError(innerEx,
                        "RetailMatchWorker per-track fallback failed for {EntityId}", job.EntityId);
                    await IdentityJobRetryPolicy.ScheduleRetryOrDeadLetterAsync(
                        _jobRepo,
                        job,
                        IdentityJobState.Queued,
                        innerEx,
                        _settings.GetExecutionSnapshot().Hydration,
                        ct).ConfigureAwait(false);
                }
            }
        }
    }

    /// <summary>
    /// Processes a group of Music jobs (all from the same album) with a track-first
    /// strategy: search Apple by the representative track to discover the correct
    /// collectionId, fetch the full album, then distribute tracks to all queued jobs.
    /// Falls back to album-name search, then per-track individual search.
    /// </summary>
    private async Task ProcessMusicGroupAsync(
        IReadOnlyList<IdentityJob> groupJobs,
        IReadOnlyDictionary<Guid, Dictionary<string, string>> jobHints,
        CancellationToken ct)
    {
        // Mark all jobs as searching.
        foreach (var job in groupJobs)
        {
            await _jobRepo.UpdateStateAsync(job.Id, IdentityJobState.RetailSearching, ct: ct);
        }

        var hydrationConfig = _settings.GetExecutionSnapshot().Hydration;
        var retailAcceptThreshold = hydrationConfig.RetailAutoAcceptThreshold;
        var retailAmbiguousThreshold = hydrationConfig.RetailAmbiguousThreshold;

        var orderedGroupJobs = groupJobs
            .OrderBy(j => TryParseOrdinal(jobHints[j.EntityId].GetValueOrDefault(MetadataFieldConstants.TrackNumber), out var trackNumber)
                ? trackNumber
                : int.MaxValue)
            .ThenBy(j => jobHints[j.EntityId].GetValueOrDefault(MetadataFieldConstants.Title) ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var representativeHints = jobHints[orderedGroupJobs[0].EntityId];
        var artist = GetMusicCreatorHint(representativeHints);
        var album = representativeHints.GetValueOrDefault(MetadataFieldConstants.Album);
        var title = representativeHints.GetValueOrDefault(MetadataFieldConstants.Title);
        var (lang, musicCountry, _) = _settings.GetConfiguredLocale();
        var country = musicCountry;

        // ── Step 1: Track-first — search by track name to discover the collectionId.
        // A track search returns the exact track + its collectionId, so even when the
        // album name is ambiguous (remastered editions, deluxe versions), the track
        // anchors us to the correct album.
        MediaEngine.Providers.Services.AppleTrackSearchMatch? trackSearchMatch = null;
        string? collectionId = null;
        var resolvedVia = "track search";

        var providerConfigs = _settings.GetExecutionSnapshot().Providers;
        var appleProvider = ProviderExecutionFilter.FindEnabledProvider(
            _providers,
            providerConfigs,
            "apple_api");

        if (appleProvider is null)
        {
            _logger.LogInformation(
                "Music: Apple provider is disabled or unavailable; falling back to generic retail matching for {TrackCount} queued track(s)",
                orderedGroupJobs.Count);

            foreach (var job in orderedGroupJobs)
            {
                try { await _processor.ProcessJobAsync(job, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex,
                        "RetailMatchWorker generic music fallback failed for {EntityId}", job.EntityId);
                    await _jobRepo.UpdateStateAsync(job.Id, IdentityJobState.Failed, ex.Message, ct);
                }
            }

            return;
        }

        if (orderedGroupJobs.Count == 1)
        {
            _logger.LogInformation(
                "Music: searching Apple iTunes by track '{Title}' / '{Artist}' ({TrackCount} queued track(s))",
                title ?? "(unknown)", artist ?? "(unknown artist)", orderedGroupJobs.Count);

            trackSearchMatch = await _appleClient.SearchTrackAsync(artist, title, album, country, lang, ct);

            if (trackSearchMatch is { SingleTrackRelease: true, TitleExact: true, ArtistExact: true })
            {
                var singleJob = orderedGroupJobs[0];
                _logger.LogInformation(
                    "Music: exact single-track Apple hit '{Title}' by '{Artist}' resolved directly via track search for entity {EntityId}",
                    title ?? "(unknown)",
                    artist ?? "(unknown artist)",
                    singleJob.EntityId);

                await _trackApplier.ApplyMusicTrackAsync(
                    singleJob,
                    jobHints[singleJob.EntityId],
                    [trackSearchMatch.Track],
                    trackSearchMatch.CollectionId,
                    appleProvider,
                    retailAcceptThreshold,
                    retailAmbiguousThreshold,
                    ct);
                return;
            }

            if (trackSearchMatch is not null
                && IsStrongMusicTrackAlbumAnchor(trackSearchMatch, album))
            {
                collectionId = trackSearchMatch.CollectionId;
            }
            else if (trackSearchMatch is not null)
            {
                _logger.LogInformation(
                    "Music: ignored Apple track search collectionId={CollectionId} for '{Title}' because album '{Album}' was not corroborated (score={AlbumScore:F2}, exact={AlbumExact})",
                    trackSearchMatch.CollectionId,
                    title ?? "(unknown)",
                    album ?? "(unknown album)",
                    trackSearchMatch.AlbumScore,
                    trackSearchMatch.AlbumExact);
            }
        }
        else
        {
            _logger.LogInformation(
                "Music: searching Apple iTunes for album '{Album}' by '{Artist}' using {TrackCount} queued track(s)",
                album ?? "(unknown album)", artist ?? "(unknown artist)", orderedGroupJobs.Count);

            var trackSearchEvidence = new List<MusicGroupTrackSearchEvidence>(orderedGroupJobs.Count);
            foreach (var job in orderedGroupJobs)
            {
                var currentHints = jobHints[job.EntityId];
                var currentTitle = currentHints.GetValueOrDefault(MetadataFieldConstants.Title);
                if (string.IsNullOrWhiteSpace(currentTitle))
                {
                    continue;
                }

                // Compilation tracks can have different credited artists.
                var match = await _appleClient.SearchTrackAsync(GetMusicCreatorHint(currentHints), currentTitle, album, country, lang, ct);
                if (match is null)
                {
                    continue;
                }

                trackSearchEvidence.Add(new MusicGroupTrackSearchEvidence(job.EntityId, currentTitle, match));
            }

            if (trackSearchEvidence.Count > 0)
            {
                var selection = SelectBestMusicGroupCollection(trackSearchEvidence);
                if (IsStrongMusicGroupCollectionSelection(selection, orderedGroupJobs.Count))
                {
                    collectionId = selection.CollectionId;
                    resolvedVia = "group track consensus";

                    _logger.LogInformation(
                        "Music: selected Apple collectionId={CollectionId} for '{Artist}' / '{Album}' from {SupportCount}/{TrackCount} queued track(s) (albumExact={AlbumExactCount}, score={Score:F2})",
                        selection.CollectionId,
                        artist ?? "(unknown artist)",
                        album ?? "(unknown album)",
                        selection.SupportCount,
                        orderedGroupJobs.Count,
                        selection.AlbumExactCount,
                        selection.TotalScore);
                }
                else
                {
                    _logger.LogInformation(
                        "Music: ignored weak Apple collectionId={CollectionId} for '{Artist}' / '{Album}' from {SupportCount}/{TrackCount} queued track(s); album manifest requires stronger evidence",
                        selection.CollectionId,
                        artist ?? "(unknown artist)",
                        album ?? "(unknown album)",
                        selection.SupportCount,
                        orderedGroupJobs.Count);
                }
            }
        }

        // ── Step 2: Fall back to album-name search if track search failed.
        if (collectionId is null && !string.IsNullOrWhiteSpace(album))
        {
            _logger.LogInformation(
                "Music: track search failed — falling back to album search for '{Album}' by '{Artist}'",
                album, artist ?? "(unknown)");
            var albumArtist = StringHelpers.FirstNonBlank(representativeHints.GetValueOrDefault("album_artist"), artist);
            collectionId = await _appleClient.SearchAlbumAsync(albumArtist, album, country, lang, ct);
            resolvedVia = "album search";
        }

        if (collectionId is null)
        {
            _logger.LogInformation(
                "Music: no match for '{Title}' / '{Album}' by '{Artist}' on Apple iTunes — falling back to per-track individual search for {TrackCount} job(s)",
                title ?? "(no title)", album ?? "(no album)", artist ?? "(no artist)", orderedGroupJobs.Count);

            // Last resort: process each job individually via ConfigDrivenAdapter.
            foreach (var job in orderedGroupJobs)
            {
                try { await _processor.ProcessJobAsync(job, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex,
                        "RetailMatchWorker per-track fallback failed for {EntityId}", job.EntityId);
                    await _jobRepo.UpdateStateAsync(job.Id, IdentityJobState.Failed, ex.Message, ct);
                }
            }
            return;
        }

        // ── Step 3: Fetch all tracks for the album via lookup?id={collectionId}&entity=song.
        var allTracks = await _appleClient.FetchAlbumTracksAsync(collectionId, country, lang, ct);

        if (allTracks.Count == 0)
        {
            _logger.LogInformation(
                "RetailMatchWorker: Apple album lookup returned no tracks for collectionId={CollectionId}",
                collectionId);

            foreach (var job in orderedGroupJobs)
            {
                try { await _processor.ProcessJobAsync(job, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    await _jobRepo.UpdateStateAsync(job.Id, IdentityJobState.Failed, ex.Message, ct);
                }
            }
            return;
        }

        _logger.LogInformation(
            "Music: resolved album via {Strategy} — collectionId={CollectionId}, {TrackCount} tracks from API — distributing to {JobCount} queued track(s)",
            resolvedVia, collectionId, allTracks.Count, orderedGroupJobs.Count);

        var albumLineage = await _workRepo.GetLineageByAssetAsync(orderedGroupJobs[0].EntityId, ct)
            .ConfigureAwait(false);
        if (albumLineage is not null)
        {
            await _manifestWriter.PersistAppleAlbumManifestAsync(
                    albumLineage,
                    collectionId,
                    album,
                    artist,
                    appleProvider.ProviderId,
                    ct,
                    allTracks)
                .ConfigureAwait(false);
        }

        // ── Step 4: For each job, find the best-matching track and apply its claims.
        foreach (var job in orderedGroupJobs)
        {
            var hints = jobHints[job.EntityId];
            try
            {
                await _trackApplier.ApplyMusicTrackAsync(
                    job, hints, allTracks, collectionId,
                    appleProvider, retailAcceptThreshold, retailAmbiguousThreshold, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex,
                    "RetailMatchWorker: failed to apply track claims to job {JobId} (entity {EntityId})",
                    job.Id, job.EntityId);
                await _jobRepo.UpdateStateAsync(job.Id, IdentityJobState.Failed, ex.Message, ct);
            }
        }
    }

    /// <summary>
    /// Finds the best-matching track for the given job from the album track list,
    /// builds claims from that track's data, scores, and transitions the job.
}
