using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Display;

namespace MediaEngine.Api.Services.Display;

/// <summary>
/// The light twin of <see cref="DisplayWorkProjectionReader"/> for screens that only need to know which works a profile
/// may see. It returns exactly the (work, library) pairs the full read returns with no limit, with the same Ready rule,
/// visible-path rule, rank-1 file choice and content-rating fallback, but reads none of the other display values.
/// </summary>
public sealed class DisplayVisibleWorkReader
{
    private readonly IDatabaseConnection _db;

    public DisplayVisibleWorkReader(IDatabaseConnection db) => _db = db;

    public async Task<IReadOnlyList<DisplayVisibleWorkRow>> LoadAsync(CancellationToken ct)
    {
        using var conn = _db.CreateConnection();
        return (await DisplayVisibleWorkReadRepository.QueryVisibleWorksAsync(conn, ct)).ToList();
    }
}
