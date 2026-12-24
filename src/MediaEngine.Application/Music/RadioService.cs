using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Services;
using MediaEngine.Storage.Music;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Music;

/// <summary>
/// Radio (spec music-similar-songs-and-radio D4): an endless run of songs from the Library, started from a song, album, artist, playlist,
/// genre or mood. The client keeps the next songs ready in its queue and asks for more before they run out; each batch is chosen here from
/// how close a song is to the seed and to what just played, steered by the person's thumbs and nudged by the Familiar / Mixed / Adventurous
/// choice. A song is not repeated within a radio. Only songs the caller may see (the caller passes the allowed work ids) are picked.
/// </summary>
public sealed class RadioService(
    SongFingerprintIndex index,
    SongFactsReadRepository facts,
    SongAnalysisService analysis,
    RadioSettingsRepository settings,
    IProfileStateRepository profileState,
    MusicPlayStatsRepository playStats,
    RunningRadios sessions,
    MusicRadioConfigurationProvider configuration,
    TimeProvider clock,
    Random? random = null)
{
    // How many seed songs a radio compares every candidate with. An artist or a long playlist is sampled down to this.
    private const int MaxSeedSongs = 40;

    // How strongly a thumb steers, and how much the Familiar / Adventurous choice leans (all added to a 0..1-ish score).
    private const double FlowWeight = 0.30;
    private const double LikedSongBoost = 0.12;
    private const double SessionLikeSteer = 0.25;
    private const double SessionDislikeSteer = 0.35;

    // A song this close to one the person thumbed down during this radio (same artist, genre and feel) is left out altogether.
    private const double DislikeAvoidScore = 0.8;
    private const double VarietyLean = 0.20;
    private const int SessionReactionLimit = 20;
    private const int PlayCountForFullFamiliarity = 10;

    private readonly Random _random = random ?? Random.Shared;

    /// <summary>Starts a radio. Null when the seed is not something the caller may use (not found, not visible, or it holds no songs).</summary>
    public async Task<RadioBatch?> StartAsync(Guid profileId, RadioSeedRequest request, IReadOnlySet<Guid>? allowed, CancellationToken ct)
    {
        if (!RadioSeedKinds.IsKnown(request.Kind))
        {
            return null;
        }

        var resolved = await ResolveSeedAsync(profileId, request, allowed, ct).ConfigureAwait(false);
        if (resolved is null)
        {
            return null;
        }

        var session = new RadioSession(Guid.NewGuid(), profileId, request.Kind, resolved.Label, resolved.Seeds, clock.GetUtcNow());
        await session.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var batchSize = configuration.Current.Radio.BatchSize;
            var opening = resolved.Opening;
            foreach (var id in opening)
            {
                session.MarkPlayed(id);
            }

            var picks = await PickAsync(session, batchSize, allowed, ct).ConfigureAwait(false);
            var batch = await BuildBatchAsync(session, [.. opening, .. picks], allowed, ct).ConfigureAwait(false);
            sessions.Add(session);
            return batch;
        }
        finally
        {
            session.Gate.Release();
        }
    }

    /// <summary>The next songs for a running radio. Null when the radio ended, never existed or is someone else's.</summary>
    public async Task<RadioBatch?> NextAsync(Guid profileId, Guid sessionId, int? count, IReadOnlySet<Guid>? allowed, CancellationToken ct)
    {
        var session = sessions.Find(sessionId, profileId);
        if (session is null)
        {
            return null;
        }

        await session.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (allowed is not null && session.Seeds.Any(seed => seed.WorkId != Guid.Empty && !allowed.Contains(seed.WorkId)))
            {
                return null;
            }
            session.Touch(clock.GetUtcNow());
            var take = Math.Clamp(count ?? configuration.Current.Radio.BatchSize, 1, 50);
            var picks = await PickAsync(session, take, allowed, ct).ConfigureAwait(false);
            return await BuildBatchAsync(session, picks, allowed, ct).ConfigureAwait(false);
        }
        finally
        {
            session.Gate.Release();
        }
    }

    public bool End(Guid profileId, Guid sessionId) => sessions.Remove(sessionId, profileId);

    /// <summary>True for Familiar, Mixed and Adventurous (the choices the Engine accepts).</summary>
    public static bool IsKnownVariety(string? variety) => RadioSettingsRepository.IsKnownVariety(variety);

    public Task<string> GetVarietyAsync(Guid profileId, CancellationToken ct) => settings.GetVarietyAsync(profileId, ct);

    public Task SetVarietyAsync(Guid profileId, string variety, CancellationToken ct) => settings.SaveVarietyAsync(profileId, variety, clock.GetUtcNow(), ct);

    // ---- Seeds ----

    private sealed record ResolvedSeed(string Label, IReadOnlyList<PreparedFingerprint> Seeds, IReadOnlyList<Guid> Opening);

    private async Task<ResolvedSeed?> ResolveSeedAsync(Guid profileId, RadioSeedRequest request, IReadOnlySet<Guid>? allowed, CancellationToken ct)
    {
        bool MayUse(Guid id) => allowed is null || allowed.Contains(id);
        var all = await index.GetAllAsync(ct).ConfigureAwait(false);
        var text = request.Text?.Trim();

        switch (request.Kind)
        {
            case RadioSeedKinds.Song when request.Id is { } songId && MayUse(songId):
                {
                    var fingerprint = await PrepareAsync(songId, all, ct).ConfigureAwait(false);
                    if (fingerprint is null)
                    {
                        return null;
                    }

                    var title = (await facts.GetAsync([songId], ct).ConfigureAwait(false)).FirstOrDefault()?.Title ?? string.Empty;
                    return new ResolvedSeed(title, [fingerprint], [songId]);
                }

            case RadioSeedKinds.Album when request.Id is { } albumId:
                {
                    var (title, songIds) = await facts.GetAlbumAsync(albumId, ct).ConfigureAwait(false);
                    var usable = songIds.Where(MayUse).ToList();
                    return usable.Count == 0 || title is null ? null : await FromSongsAsync(title, usable, [usable[0]], all, ct).ConfigureAwait(false);
                }

            case RadioSeedKinds.Playlist when request.Label is { } playlistName && request.SeedWorkIds is { } playlistSongs:
                {
                    // The playlist's songs come from the caller, who has already checked that this person may open the playlist.
                    var inIndex = all.Select(fp => fp.WorkId).ToHashSet();
                    var usable = playlistSongs.Where(id => MayUse(id) && inIndex.Contains(id)).Distinct().ToList();
                    return usable.Count == 0 ? null : await FromSongsAsync(playlistName, usable, [usable[0]], all, ct).ConfigureAwait(false);
                }

            case RadioSeedKinds.Artist when !string.IsNullOrWhiteSpace(text):
                {
                    var matches = all.Where(fp => MayUse(fp.WorkId) && fp.Artists.Contains(text.ToLowerInvariant())).ToList();
                    return matches.Count == 0 ? null : FromPrepared(text, matches, openingCount: 1);
                }

            case RadioSeedKinds.Genre or RadioSeedKinds.Mood when !string.IsNullOrWhiteSpace(text):
                {
                    var wanted = text.ToLowerInvariant();
                    var isGenre = request.Kind == RadioSeedKinds.Genre;
                    var matches = all.Where(fp => MayUse(fp.WorkId) && (isGenre ? fp.Genres : fp.Moods).Contains(wanted)).ToList();
                    if (matches.Count == 0)
                    {
                        return null;
                    }

                    // The seed is the tag itself: a stand-in song that is only that genre or mood.
                    var tags = new SongTags(isGenre ? [text] : [], isGenre ? [] : [text], [], [], null, null);
                    var standIn = new PreparedFingerprint(new SongFingerprint(Guid.Empty, tags, null, null));
                    var opening = SampleOpening(matches, 1);
                    return new ResolvedSeed(text, [standIn], opening);
                }

            default:
                return null;
        }
    }

    private async Task<ResolvedSeed?> FromSongsAsync(
        string label, IReadOnlyList<Guid> songIds, IReadOnlyList<Guid> opening, IReadOnlyList<PreparedFingerprint> all, CancellationToken ct)
    {
        var prepared = new List<PreparedFingerprint>();
        var byWork = all.ToDictionary(fp => fp.WorkId);
        foreach (var id in songIds.Take(MaxSeedSongs))
        {
            if (byWork.TryGetValue(id, out var stored))
            {
                prepared.Add(stored);
            }
            else if (await PrepareAsync(id, all, ct).ConfigureAwait(false) is { } built)
            {
                prepared.Add(built);
            }
        }

        return prepared.Count == 0 ? null : new ResolvedSeed(label, prepared, opening);
    }

    private ResolvedSeed FromPrepared(string label, IReadOnlyList<PreparedFingerprint> matches, int openingCount)
    {
        var seeds = matches.Count <= MaxSeedSongs ? matches : [.. matches.OrderBy(_ => _random.Next()).Take(MaxSeedSongs)];
        return new ResolvedSeed(label, seeds, SampleOpening(matches, openingCount));
    }

    private IReadOnlyList<Guid> SampleOpening(IReadOnlyList<PreparedFingerprint> matches, int count) =>
        [.. matches.OrderBy(_ => _random.Next()).Take(count).Select(fp => fp.WorkId)];

    private async Task<PreparedFingerprint?> PrepareAsync(Guid workId, IReadOnlyList<PreparedFingerprint> all, CancellationToken ct)
    {
        if (all.FirstOrDefault(fp => fp.WorkId == workId) is { } stored)
        {
            return stored;
        }

        // A song not analysed yet is compared from its tags directly, so a new song can seed a radio at once.
        var song = (await facts.GetAsync([workId], ct).ConfigureAwait(false)).FirstOrDefault();
        return song is null ? null : new PreparedFingerprint(SongFingerprintBuilder.Build(song));
    }

    // ---- Picking ----

    private async Task<IReadOnlyList<Guid>> PickAsync(RadioSession session, int count, IReadOnlySet<Guid>? allowed, CancellationToken ct)
    {
        var settingsNow = configuration.Current;
        var all = await index.GetAllAsync(ct).ConfigureAwait(false);
        var reactions = (await profileState.GetReactionsAsync(session.ProfileId, ct).ConfigureAwait(false))
            .Where(reaction => reaction.ProfileId == session.ProfileId && reaction.EntityKind == ProfileEntityKind.Song)
            .ToList();
        var disliked = reactions.Where(reaction => reaction.Reaction == ProfileReactionKind.Dislike).Select(reaction => reaction.EntityId).ToHashSet();
        var liked = reactions.Where(reaction => reaction.Reaction == ProfileReactionKind.Like).Select(reaction => reaction.EntityId).ToHashSet();
        var byWork = all.Where(song => allowed is null || allowed.Contains(song.WorkId)).ToDictionary(fp => fp.WorkId);
        // A long-running radio can outlive a file replacement or an analyser update.
        var seeds = session.Seeds.Select(seed => byWork.GetValueOrDefault(seed.WorkId)
            ?? new PreparedFingerprint(seed.Fingerprint with { Sound = null, SoundAnalyser = null })).ToList();

        var chosen = new List<Guid>();

        List<PreparedFingerprint> Candidates() => all
            .Where(fp => !session.HasPlayed(fp.WorkId) && !chosen.Contains(fp.WorkId) && !disliked.Contains(fp.WorkId)
                && (allowed is null || allowed.Contains(fp.WorkId)))
            .ToList();

        var scorer = new SongSimilarityScorer(settingsNow.Similarity, analysis.SoundEnabled);
        var last = session.Last.Count > 0 && byWork.TryGetValue(session.Last[^1], out var lastPrint) ? lastPrint : null;
        var steerLiked = SessionReactions(reactions, ProfileReactionKind.Like, session, byWork);
        var steerDisliked = SessionReactions(reactions, ProfileReactionKind.Dislike, session, byWork);
        var variety = await settings.GetVarietyAsync(session.ProfileId, ct).ConfigureAwait(false);

        var picked = await ChooseAsync(session, seeds, Candidates(), count, scorer, last, steerLiked, steerDisliked, liked, variety, ct).ConfigureAwait(false);
        chosen.AddRange(picked);
        foreach (var id in picked)
        {
            session.MarkPlayed(id);
        }

        if (chosen.Count < count && session.PlayedCount > 0)
        {
            // The whole library has been played through: start over, but never repeat the latest songs (nor any chosen just now).
            session.ForgetOlderThanLast(settingsNow.Radio.NeverRepeatLast);
            var more = await ChooseAsync(session, seeds, Candidates(), count - chosen.Count, scorer, last, steerLiked, steerDisliked, liked, variety, ct).ConfigureAwait(false);
            chosen.AddRange(more);
            foreach (var id in more)
            {
                session.MarkPlayed(id);
            }
        }

        return chosen;
    }

    private async Task<List<Guid>> ChooseAsync(
        RadioSession session,
        IReadOnlyList<PreparedFingerprint> seeds,
        List<PreparedFingerprint> candidates,
        int count,
        SongSimilarityScorer scorer,
        PreparedFingerprint? last,
        IReadOnlyList<PreparedFingerprint> steerLiked,
        IReadOnlyList<PreparedFingerprint> steerDisliked,
        IReadOnlySet<Guid> liked,
        string variety,
        CancellationToken ct)
    {
        if (candidates.Count == 0 || count <= 0)
        {
            return [];
        }

        var (poolFactor, exponent) = variety switch
        {
            RadioSettingsRepository.Familiar => (3, 3.0),
            RadioSettingsRepository.Adventurous => (10, 1.0),
            _ => (5, 2.0),
        };

        if (steerDisliked.Count > 0)
        {
            var kept = candidates.Where(candidate => steerDisliked.All(print => scorer.Compare(print, candidate).Score < DislikeAvoidScore)).ToList();
            if (kept.Count > 0)
            {
                candidates = kept;
            }
        }

        // First pass: closeness to the seed and to what just played, for every candidate.
        var scored = candidates.Select(candidate =>
        {
            var seedScore = SeedScore(scorer, seeds, candidate);
            var flow = last is null ? seedScore : scorer.Compare(last, candidate).Score;
            return (Candidate: candidate, Base: 0.7 * seedScore + FlowWeight * flow);
        }).OrderByDescending(item => item.Base).ThenBy(item => item.Candidate.WorkId).ToList();

        // Second pass on the best of them only: what the person played, liked and just reacted to.
        var shortlist = scored.Take(Math.Max(200, count * poolFactor * 4)).ToList();
        var stats = await playStats.GetStatsAsync(session.ProfileId, shortlist.Select(item => item.Candidate.WorkId), ct).ConfigureAwait(false);
        var final = shortlist.Select(item =>
        {
            var total = item.Base;
            if (liked.Contains(item.Candidate.WorkId))
            {
                total += LikedSongBoost;
            }

            if (steerLiked.Count > 0)
            {
                total += SessionLikeSteer * steerLiked.Max(print => scorer.Compare(print, item.Candidate).Score);
            }

            if (steerDisliked.Count > 0)
            {
                total -= SessionDislikeSteer * steerDisliked.Max(print => scorer.Compare(print, item.Candidate).Score);
            }

            var familiarity = stats.TryGetValue(item.Candidate.WorkId, out var stat)
                ? Math.Min(1d, (double)stat.PlayCount / PlayCountForFullFamiliarity)
                : 0d;
            total += variety switch
            {
                RadioSettingsRepository.Familiar => VarietyLean * familiarity,
                RadioSettingsRepository.Adventurous => VarietyLean * (1 - familiarity),
                _ => 0d,
            };
            return (item.Candidate, Total: total);
        }).OrderByDescending(item => item.Total).ThenBy(item => item.Candidate.WorkId).ToList();

        // Pick from the best pool at random, weighted by score, so the radio stays varied and a flatter weight (Adventurous) wanders further.
        var pool = final.Take(Math.Max(count, count * poolFactor)).ToList();
        return pool
            .Select(item => (item.Candidate.WorkId, Key: Math.Pow(NextUnit(), 1d / Math.Pow(Math.Max(item.Total, 0.001), exponent))))
            .OrderByDescending(item => item.Key)
            .Take(count)
            .Select(item => item.WorkId)
            .ToList();
    }

    private static double SeedScore(SongSimilarityScorer scorer, IReadOnlyList<PreparedFingerprint> seeds, PreparedFingerprint candidate)
    {
        if (seeds.Count == 1)
        {
            return scorer.Compare(seeds[0], candidate).Score;
        }

        // Several seed songs: the average of its three closest, so one odd track of an album does not drag a good fit down.
        return seeds.Select(seed => scorer.Compare(seed, candidate).Score).OrderByDescending(score => score).Take(3).Average();
    }

    private static List<PreparedFingerprint> SessionReactions(
        IReadOnlyList<ProfileReactionState> reactions, ProfileReactionKind kind, RadioSession session, IReadOnlyDictionary<Guid, PreparedFingerprint> byWork) =>
        [.. reactions
            .Where(reaction => reaction.Reaction == kind && reaction.UpdatedAt >= session.StartedAt && byWork.ContainsKey(reaction.EntityId))
            .OrderByDescending(reaction => reaction.UpdatedAt)
            .Take(SessionReactionLimit)
            .Select(reaction => byWork[reaction.EntityId])];

    private double NextUnit()
    {
        double value;
        do
        {
            value = _random.NextDouble();
        }
        while (value <= 0);
        return value;
    }

    private async Task<RadioBatch> BuildBatchAsync(RadioSession session, IReadOnlyList<Guid> ids, IReadOnlySet<Guid>? allowed, CancellationToken ct)
    {
        var songs = (await facts.GetAsync(ids, ct).ConfigureAwait(false)).ToDictionary(song => song.WorkId);
        var items = new List<MusicSongItem>(ids.Count);
        foreach (var id in ids)
        {
            if (songs.TryGetValue(id, out var song))
            {
                items.Add(new MusicSongItem(
                    song.WorkId, song.AssetId, song.AlbumWorkId, song.Title,
                    ArtistCreditParser.FormatDisplay(ArtistCreditParser.Parse(song.Artists)),
                    song.Album, song.CoverUrl, [], 0));
            }
        }

        var variety = await settings.GetVarietyAsync(session.ProfileId, ct).ConfigureAwait(false);
        var progress = allowed is null
            ? await analysis.GetProgressAsync(ct).ConfigureAwait(false)
            : await analysis.GetProgressAsync(allowed, ct).ConfigureAwait(false);
        return new RadioBatch(session.Id, session.SeedKind, session.SeedLabel, variety, items, progress);
    }
}
