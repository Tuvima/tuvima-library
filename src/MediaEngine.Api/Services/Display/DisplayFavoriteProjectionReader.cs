using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Display;

namespace MediaEngine.Api.Services.Display;

public sealed class DisplayFavoriteProjectionReader
{
    private readonly IDatabaseConnection _db;

    public DisplayFavoriteProjectionReader(IDatabaseConnection db)
    {
        _db = db;
    }

    public async Task<IReadOnlySet<Guid>> LoadAsync(Guid? profileId, CancellationToken ct)
    {
        if (!profileId.HasValue)
        {
            return new HashSet<Guid>();
        }

        using var conn = _db.CreateConnection();
        var ids = await DisplayFavoriteReadRepository.QueryFavoriteSongIdsAsync(conn, profileId.Value, ct);

        return ids
            .Where(id => id != Guid.Empty)
            .ToHashSet();
    }
}
