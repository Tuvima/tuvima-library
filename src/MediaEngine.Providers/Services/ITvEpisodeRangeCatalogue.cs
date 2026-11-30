namespace MediaEngine.Providers.Services;

/// <summary>Lists the episode numbers a TV provider has for one season (aired order).</summary>
public interface ITvEpisodeRangeCatalogue
{
    /// <summary>Returns the season's episode numbers, or null when the list cannot be read.</summary>
    Task<IReadOnlySet<int>?> GetSeasonEpisodeNumbersAsync(
        string seriesId,
        int seasonNumber,
        CancellationToken ct = default);
}

/// <summary>The season list the Engine uses: read from the provider API client, so registration code never names the provider.</summary>
public static class TvEpisodeRangeCatalogues
{
    public static ITvEpisodeRangeCatalogue FromProviderClient(ProviderApiClient client) => new TvdbEpisodeRangeCatalogue(client);
}

/// <summary>TheTVDB-backed season list; reuses the client's cached default-order episode pages.</summary>
public sealed class TvdbEpisodeRangeCatalogue(ProviderApiClient client) : ITvEpisodeRangeCatalogue
{
    public async Task<IReadOnlySet<int>?> GetSeasonEpisodeNumbersAsync(
        string seriesId,
        int seasonNumber,
        CancellationToken ct = default)
    {
        var episodes = await client.GetAllPagesAsync("tvdb", "series_episodes", ProviderApiClient.Args(("id", seriesId), ("lang", "eng")), ct).ConfigureAwait(false);
        var numbers = new HashSet<int>();
        foreach (var episode in episodes)
        {
            if (int.TryParse(episode["seasonNumber"]?.ToString(), out var season)
                && season == seasonNumber
                && int.TryParse(episode["number"]?.ToString(), out var number))
            {
                numbers.Add(number);
            }
        }

        return numbers.Count == 0 ? null : numbers;
    }
}
