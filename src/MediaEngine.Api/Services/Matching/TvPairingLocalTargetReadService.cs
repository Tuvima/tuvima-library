using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Matching;

namespace MediaEngine.Api.Services.Matching;

/// <summary>Resolves only unambiguous existing local episode Works under one confirmed show.</summary>
public sealed class TvPairingLocalTargetReadService(IDatabaseConnection db)
{
    public (Guid ShowWorkId, IReadOnlyDictionary<string, TvPairingLocalTarget> Targets)?
        ResolveBySeriesId(string tvdbSeriesId,
            IReadOnlyList<PairingCatalogueChild> catalogue, CancellationToken ct)
    {
        using var connection = db.CreateConnection();
        var shows = TvPairingLocalTargetReadRepository.QueryShowsBySeriesId(connection, tvdbSeriesId, ct).ToArray();
        if (shows.Length != 1)
        {
            return null;
        }
        return (shows[0], Resolve(shows[0], tvdbSeriesId, catalogue, ct));
    }

    public IReadOnlyDictionary<string, TvPairingLocalTarget> Resolve(
        Guid showWorkId, string tvdbSeriesId,
        IReadOnlyList<PairingCatalogueChild> catalogue, CancellationToken ct)
    {
        var byId = catalogue.GroupBy(child => child.ChildId, StringComparer.Ordinal)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal);
        var found = new List<TvPairingLocalTarget>();
        using var connection = db.CreateConnection();
        foreach (var ids in byId.Keys.Chunk(400))
        {
            ct.ThrowIfCancellationRequested();
            found.AddRange(TvPairingLocalTargetReadRepository.QueryLocalTargets(connection, showWorkId, tvdbSeriesId, ids, ct));
        }

        return found.GroupBy(row => row.EpisodeId, StringComparer.Ordinal)
            .Where(group => group.Count() == 1)
            .Select(group => group.Single())
            .Where(row => byId.TryGetValue(row.EpisodeId, out var child)
                && child.SeasonNumber == row.SeasonNumber)
            .ToDictionary(row => row.EpisodeId, StringComparer.Ordinal);
    }
}
