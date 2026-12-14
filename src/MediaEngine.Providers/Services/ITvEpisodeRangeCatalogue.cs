namespace MediaEngine.Providers.Services;

/// <summary>Lists the episode numbers a TV provider has for one season in the selected order.</summary>
public interface ITvEpisodeRangeCatalogue
{
    /// <summary>Returns the season's episode numbers, or null when the list cannot be read.</summary>
    Task<IReadOnlySet<int>?> GetSeasonEpisodeNumbersAsync(
        string seriesId,
        int seasonNumber,
        CancellationToken ct = default);

    Task<IReadOnlySet<int>?> GetOrderedEpisodeNumbersAsync(
        string seriesId, int seasonNumber, string order, CancellationToken ct = default) =>
        order == "default" ? GetSeasonEpisodeNumbersAsync(seriesId, seasonNumber, ct)
            : Task.FromResult<IReadOnlySet<int>?>(null);
}

/// <summary>The season list the Engine uses: read from the provider API client, so registration code never names the provider.</summary>
public static class TvEpisodeRangeCatalogues
{
    public static ITvEpisodeRangeCatalogue FromProviderClient(ProviderApiClient client) => new TvdbEpisodeRangeCatalogue(client);
}

/// <summary>TheTVDB-backed season list; reuses the client's cached episode pages for the same order.</summary>
public sealed class TvdbEpisodeRangeCatalogue(ProviderApiClient client) : ITvEpisodeRangeCatalogue
{
    public Task<IReadOnlySet<int>?> GetSeasonEpisodeNumbersAsync(
        string seriesId,
        int seasonNumber,
        CancellationToken ct = default) => GetOrderedEpisodeNumbersAsync(seriesId, seasonNumber, "default", ct);

    public async Task<IReadOnlySet<int>?> GetOrderedEpisodeNumbersAsync(
        string seriesId, int seasonNumber, string order, CancellationToken ct = default)
    {
        if (!MediaEngine.Domain.TvOrderSelectors.TvdbTypes.Contains(order))
        {
            return null;
        }

        var episodes = await client.GetAllPagesAsync("tvdb", "series_episodes", ProviderApiClient.Args(("id", seriesId), ("season_type", order), ("lang", "eng")), ct).ConfigureAwait(false);
        var numbers = new HashSet<int>();
        foreach (var episode in episodes)
        {
            if (int.TryParse(episode["seasonNumber"]?.ToString(), out var season)
                && season == seasonNumber
                && int.TryParse(episode["number"]?.ToString(), out var number)
                && !numbers.Add(number))
            {
                return null; // Ambiguous numbering never establishes coverage.
            }
        }

        return numbers.Count == 0 ? null : numbers;
    }
}
