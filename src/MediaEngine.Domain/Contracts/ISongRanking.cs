namespace MediaEngine.Domain.Contracts;

/// <summary>Rank only songs visible to this profile. The caller supplies the allowed work set.</summary>
public interface ISongRanking
{
    Task<IReadOnlyList<Guid>> RankAsync(Guid seed, int count, IReadOnlySet<Guid> allowed, CancellationToken ct);
}
