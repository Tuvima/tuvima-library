using System.Data;
using Dapper;

namespace MediaEngine.Storage.Display;

/// <summary>Read blueprint for the songs a profile saved as favourites.</summary>
public static class DisplayFavoriteReadRepository
{
    /// <summary>The ids of the songs a profile saved.</summary>
    public static Task<IEnumerable<Guid>> QueryFavoriteSongIdsAsync(IDbConnection conn, Guid profileId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<Guid>>(conn.Query<Guid>(new CommandDefinition(
            """
            SELECT entity_id
            FROM profile_saved_items
            WHERE profile_id = @ProfileId
              AND entity_kind = 'Song';
            """,
            new { ProfileId = GuidSql.ToBlob(profileId) },
            cancellationToken: ct)));
    }
}
