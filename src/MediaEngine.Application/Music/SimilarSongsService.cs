using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Services;
using MediaEngine.Storage.Music;

namespace MediaEngine.Application.Music;

/// <summary>One song in a similar-songs or radio answer, ready to show and to queue.</summary>
public sealed record MusicSongItem(
    Guid WorkId,
    Guid? AssetId,
    Guid? AlbumWorkId,
    string Title,
    string Artist,
    string? Album,
    string? CoverUrl,
    IReadOnlyList<string> Reasons,
    double Score);

/// <summary>The answer to "Similar songs": up to the asked number of songs, and whether sound was used or only tags.</summary>
public sealed record SimilarSongsResult(
    IReadOnlyList<MusicSongItem> Items,
    bool TagsOnly,
    SongAnalysisProgress Progress);

/// <summary>
/// "Similar songs" for one song (spec music-similar-songs-and-radio WP3). The Library's own songs are compared with the seed song on this
/// machine; only songs the caller may see (the caller passes the allowed work ids) are ever returned. A seed that has no fingerprint yet is
/// compared from its tags directly, so the list works while the Library is still being analysed.
/// </summary>
public sealed class SimilarSongsService(
    SongFingerprintIndex index,
    SongFactsReadRepository facts,
    SongAnalysisService analysis,
    MusicRadioConfigurationProvider configuration) : ISongRanking
{
    public const int DefaultCount = 20;
    public const int MaxCount = 50;

    public async Task<IReadOnlyList<Guid>> RankAsync(Guid seed, int count, IReadOnlySet<Guid> allowed, CancellationToken ct)
    {
        var result = await GetAsync(seed, count, allowed, ct).ConfigureAwait(false);
        return result?.Items.Select(item => item.WorkId).ToList() ?? [];
    }

    /// <summary>Null when the seed is not a song the caller may see.</summary>
    public async Task<SimilarSongsResult?> GetAsync(
        Guid workId, int? count, IReadOnlySet<Guid>? allowedWorkIds, CancellationToken ct, bool? comparisonSound = null)
    {
        if (allowedWorkIds is not null && !allowedWorkIds.Contains(workId))
        {
            return null;
        }

        var seed = await ResolveSeedAsync(workId, ct).ConfigureAwait(false);
        if (seed is null)
        {
            return null;
        }

        var take = Math.Clamp(count ?? DefaultCount, 1, MaxCount);
        var settings = configuration.Current.Similarity;
        var useSound = analysis.SoundAvailable && (comparisonSound ?? analysis.SoundEnabled);
        var scorer = new SongSimilarityScorer(settings, useSound);
        var tags = new SongSimilarityScorer(settings, false);
        var all = await index.GetAllAsync(ct).ConfigureAwait(false);
        var ranked = all
            .Where(candidate => candidate.WorkId != workId && (allowedWorkIds is null || allowedWorkIds.Contains(candidate.WorkId)))
            .Select(candidate => (Candidate: candidate, Result: scorer.Compare(seed, candidate)))
            .Where(pair => pair.Result.Score >= settings.MinimumScore)
            .OrderByDescending(pair => pair.Result.Score)
            .ThenBy(pair => pair.Candidate.WorkId)
            .Take(take)
            .ToList();

        var items = await ToItemsAsync(ranked.Select(pair => (pair.Candidate.WorkId, pair.Result.Score, pair.Result.Reasons)), ct).ConfigureAwait(false);
        var progress = allowedWorkIds is null
            ? await analysis.GetProgressAsync(ct).ConfigureAwait(false)
            : await analysis.GetProgressAsync(allowedWorkIds, ct).ConfigureAwait(false);
        var usedSound = useSound && progress.SoundAnalysisAvailable && settings.SoundWeight > 0 &&
            ranked.Any(pair => Math.Abs(tags.Compare(seed, pair.Candidate).Score - pair.Result.Score) > 0.000001);
        return new SimilarSongsResult(items, !usedSound, progress);
    }

    internal async Task<PreparedFingerprint?> ResolveSeedAsync(Guid workId, CancellationToken ct)
    {
        if (await index.FindAsync(workId, ct).ConfigureAwait(false) is { } stored)
        {
            return stored;
        }

        var song = (await facts.GetAsync([workId], ct).ConfigureAwait(false)).FirstOrDefault();
        return song is null ? null : new PreparedFingerprint(SongFingerprintBuilder.Build(song));
    }

    internal async Task<IReadOnlyList<MusicSongItem>> ToItemsAsync(
        IEnumerable<(Guid WorkId, double Score, IReadOnlyList<string> Reasons)> picked, CancellationToken ct)
    {
        var list = picked.ToList();
        var songs = (await facts.GetAsync(list.Select(item => item.WorkId), ct).ConfigureAwait(false)).ToDictionary(song => song.WorkId);
        var items = new List<MusicSongItem>(list.Count);
        foreach (var (workId, score, reasons) in list)
        {
            if (!songs.TryGetValue(workId, out var song))
            {
                continue;
            }

            items.Add(new MusicSongItem(
                song.WorkId, song.AssetId, song.AlbumWorkId, song.Title,
                ArtistCreditParser.FormatDisplay(ArtistCreditParser.Parse(song.Artists)),
                song.Album, song.CoverUrl, reasons, Math.Round(score, 4)));
        }

        return items;
    }
}
