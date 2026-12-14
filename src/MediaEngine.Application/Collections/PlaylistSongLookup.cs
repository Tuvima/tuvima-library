using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;

namespace MediaEngine.Application.Collections;

/// <summary>A playlist's name and the works in it, in playlist order.</summary>
public sealed record PlaylistSongs(string Name, IReadOnlyList<Guid> WorkIds);

/// <summary>
/// Opens a playlist for someone who wants to start from it (a radio from a playlist, music spec D5). A playlist the person may not open
/// reads as one that does not exist, the same as everywhere else a collection is opened.
/// </summary>
public sealed class PlaylistSongLookup(ICollectionRepository collections, IProfileRepository profiles)
{
    private const int MaxItems = 5000;

    /// <summary>Null when the playlist does not exist, is not a playlist, or the profile may not open it.</summary>
    public async Task<PlaylistSongs?> GetAsync(Guid profileId, Guid playlistId, CancellationToken ct)
    {
        var collection = await collections.GetByIdAsync(playlistId, ct).ConfigureAwait(false);
        var profile = await profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false);
        if (collection is null || collection.CollectionType != CollectionType.Playlist || !CollectionAccessPolicy.CanAccess(collection, profile))
        {
            return null;
        }

        var items = await collections.GetCollectionItemsAsync(playlistId, MaxItems, ct).ConfigureAwait(false);
        return new PlaylistSongs(collection.DisplayName ?? string.Empty, [.. items.OrderBy(item => item.SortOrder).Select(item => item.WorkId)]);
    }
}
