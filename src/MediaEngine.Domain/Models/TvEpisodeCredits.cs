namespace MediaEngine.Domain.Models;

/// <summary>Provider evidence for a single, identified episode. Show cast is never episode evidence.</summary>
public sealed record TvEpisodeCredits(Guid WorkId, Guid ShowWorkId, string ProviderEpisodeId,
    int Season, int Episode, IReadOnlyList<TvPersonCredit> Credits)
{
    // Evidence for show credits only. These people did not necessarily direct this particular episode.
    public IReadOnlyList<TvPersonCredit> SeasonDirectors { get; init; } = [];
}

public sealed record TvPersonCredit(string PersonId, string CreditId, string Name, string Job,
    string? Character, string? ProfileUrl, int Order);
