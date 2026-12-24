using MediaEngine.Application.Music;
using MediaEngine.Contracts.Display;
using MediaEngine.Storage.Display;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Display;

public sealed partial class DisplayComposerService
{
    private readonly SimilarSongsService? _similarSongs;

    private async Task<List<DisplayShelfDto>> MusicDiscoveryAsync(
        IReadOnlyList<DisplayWorkRow> works, IReadOnlyList<DisplayJourneyRow> journey,
        IReadOnlyList<DisplayCardDto> catalog, IReadOnlySet<Guid> favorites,
        Guid listener, int shelfLimit, CancellationToken ct)
    {
        var shelves = new List<DisplayShelfDto>();
        var allowed = works.Where(work => DisplayMediaRules.NormalizeDisplayKind(work.MediaType) == "Music")
            .Select(work => work.WorkId).ToHashSet();
        if (allowed.Count == 0)
        {
            return shelves;
        }
        var take = Math.Clamp(shelfLimit, 1, SimilarSongsService.MaxCount);
        var cards = catalog.Where(card => card.WorkId.HasValue && allowed.Contains(card.WorkId.Value))
            .DistinctBy(card => card.WorkId).ToDictionary(card => card.WorkId!.Value);
        var history = journey.Where(row => row.ProfileId == listener && cards.ContainsKey(row.WorkId))
            .OrderByDescending(row => row.LastAccessed).DistinctBy(row => row.WorkId).ToList();
        DisplayShelfBuilder.AddShelf(shelves, "continue-music", "Continue your music", "Resume unfinished tracks",
            history.Where(row => row.ProgressPct is > 0 and < 99.5).Take(take)
                .Select(row => _cards.FromJourney(row, "listen")).ToList(), null);
        IReadOnlyDictionary<Guid, MusicPlayStat> stats = _musicStats is null
            ? new Dictionary<Guid, MusicPlayStat>()
            : await _musicStats.GetStatsAsync(listener, cards.Keys, ct);
        var seed = stats.OrderByDescending(pair => pair.Value.LastPlayedAt).Select(pair => pair.Key)
            .Concat(history.Select(row => row.WorkId)).Concat(cards.Keys.Where(favorites.Contains))
            .FirstOrDefault(cards.ContainsKey);
        if (seed == Guid.Empty)
        {
            return shelves;
        }
        var mix = await _similarSongs!.GetAsync(seed, take, allowed, ct);
        var picks = mix?.Items.Select(item => item.WorkId).Where(cards.ContainsKey).ToList() ?? [];
        var forgotten = ForgottenFavorites(favorites, stats, DateTimeOffset.UtcNow, picks)
            .Where(cards.ContainsKey).Take(take).ToList();
        DisplayShelfBuilder.AddShelf(shelves, "listening-mix", "Your listening mix", $"Based on {cards[seed].Title}",
            picks.Except(forgotten).Select(id => cards[id]).ToList(), null);
        DisplayShelfBuilder.AddShelf(shelves, "forgotten-favorites", "Forgotten favorites", "Favorites last played over a month ago",
            forgotten.Select(id => cards[id]).ToList(), null);
        return shelves;
    }

    internal static IEnumerable<Guid> ForgottenFavorites(IReadOnlySet<Guid> favorites,
        IReadOnlyDictionary<Guid, MusicPlayStat> stats, DateTimeOffset now, IReadOnlyList<Guid> ranking)
    {
        var order = ranking.Select((id, index) => (id, index)).ToDictionary(pair => pair.id, pair => pair.index);
        return stats.Where(pair => favorites.Contains(pair.Key) && pair.Value.LastPlayedAt < now.AddDays(-30))
            .OrderBy(pair => order.GetValueOrDefault(pair.Key, int.MaxValue))
            .ThenBy(pair => pair.Value.LastPlayedAt).Select(pair => pair.Key);
    }
}
