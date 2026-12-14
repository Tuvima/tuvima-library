using System.Data;
using Dapper;
using MediaEngine.Domain;

namespace MediaEngine.Storage.Matching;

public sealed class TvPairingLocalTarget
{
    public Guid WorkId { get; init; }
    public Guid SeasonWorkId { get; init; }
    public Guid ShowWorkId { get; init; }
    public string EpisodeId { get; init; } = string.Empty;
    public string SeriesId { get; init; } = string.Empty;
    public int? SeasonNumber { get; init; }
    public int ActualAssetCount { get; init; }
    public string IdentityRevision { get; init; } = string.Empty;
    public string ShowIdentityRevision { get; init; } = string.Empty;
    public string WorkKind { get; init; } = string.Empty;
}

/// <summary>
/// Read blueprint for the TV pairing review: the existing local shows and episodes a catalogue episode can pair with. Every method
/// takes the caller's connection; whether a match is unambiguous is decided by <c>TvPairingLocalTargetReadService</c>, never here.
/// </summary>
public static class TvPairingLocalTargetReadRepository
{
    /// <summary>The top-level TV shows that carry this TVDB series id.</summary>
    public static List<Guid> QueryShowsBySeriesId(IDbConnection connection, string tvdbSeriesId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<Guid>(new CommandDefinition("""
            SELECT DISTINCT w.id
            FROM works w
            JOIN bridge_ids identity ON identity.entity_id=w.id
              AND identity.id_type=@seriesKey
            WHERE w.media_type='TV' AND w.work_kind='parent'
              AND w.parent_work_id IS NULL AND identity.id_value=@tvdbSeriesId;
            """, new { tvdbSeriesId, seriesKey = BridgeIdKeys.TvdbId },
            cancellationToken: ct)).ToList();
    }

    /// <summary>The local episodes of one confirmed show whose TVDB episode id is among these.</summary>
    public static List<TvPairingLocalTarget> QueryLocalTargets(
        IDbConnection connection, Guid showWorkId, string tvdbSeriesId, string[] ids, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<TvPairingLocalTarget>(new CommandDefinition("""
            SELECT episode.id AS WorkId,
                   season.id AS SeasonWorkId,
                   show.id AS ShowWorkId,
                   episodeIdentity.id_value AS EpisodeId,
                   showIdentity.id_value AS SeriesId,
                   season.ordinal AS SeasonNumber,
                   (SELECT COUNT(*) FROM editions targetEdition
                    JOIN media_assets targetAsset ON targetAsset.edition_id = targetEdition.id
                    WHERE targetEdition.work_id = episode.id) AS ActualAssetCount,
                   COALESCE((SELECT value FROM canonical_values cv
                             WHERE cv.entity_id = episode.id AND cv.key = @revisionKey), '') AS IdentityRevision,
                   COALESCE((SELECT value FROM canonical_values cv
                             WHERE cv.entity_id = show.id AND cv.key = @revisionKey), '') AS ShowIdentityRevision,
                   episode.work_kind AS WorkKind
            FROM works episode
            JOIN bridge_ids episodeIdentity ON episodeIdentity.entity_id = episode.id
              AND episodeIdentity.id_type = @episodeKey
            JOIN works season ON season.id = episode.parent_work_id
              AND season.media_type = 'TV' AND season.work_kind = 'parent'
            JOIN works show ON show.id = season.parent_work_id
              AND show.media_type = 'TV' AND show.work_kind = 'parent'
            JOIN bridge_ids showIdentity ON showIdentity.entity_id = show.id
              AND showIdentity.id_type = @seriesKey
            WHERE show.id = @showWorkId AND showIdentity.id_value = @tvdbSeriesId
              AND episode.media_type = 'TV' AND episode.work_kind IN ('child', 'catalog')
              AND episodeIdentity.id_value IN @ids;
            """, new
        {
            showWorkId,
            tvdbSeriesId,
            ids,
            revisionKey = MetadataFieldConstants.IdentityRevision,
            episodeKey = BridgeIdKeys.TvdbEpisodeId,
            seriesKey = BridgeIdKeys.TvdbId
        }, cancellationToken: ct)).ToList();
    }
}
