using MediaEngine.Contracts.LiveTv;
using MediaEngine.Storage.LiveTv;

namespace MediaEngine.Api.Services.LiveTv;

/// <summary>
/// The channel list a person works with (spec live-tv-and-dvr WP1): rename, reorder and hide channels, find the ones that got no guide match, and
/// the list shown for watching, which leaves hidden channels and unticked groups out.
/// </summary>
internal sealed class LiveTvChannelService(LiveTvSourceRepository sources, LiveTvChannelRepository channels, TimeProvider clock)
{
    public const int MaxPageSize = 500;
    private const int MaxEditsPerRequest = 1000;

    /// <summary>The administrator's list: hidden channels included, unticked groups left out.</summary>
    public Task<LiveTvChannelPage> ListForManagingAsync(Guid? sourceId, string? search, int limit, int offset, CancellationToken ct) =>
        channels.ListAsync(Query(sourceId, search, limit, offset, watchable: false), ct);

    /// <summary>The list for watching: hidden channels, unticked groups and paused sources left out.</summary>
    public Task<LiveTvChannelPage> ListForWatchingAsync(Guid? sourceId, string? search, int limit, int offset, CancellationToken ct) =>
        channels.ListAsync(Query(sourceId, search, limit, offset, watchable: true), ct);

    /// <summary>Channels with a guide to match against that found no match. Null when the source does not exist.</summary>
    public async Task<IReadOnlyList<LiveTvChannel>?> ListUnmatchedAsync(Guid sourceId, int limit, int offset, CancellationToken ct) =>
        await sources.FindAsync(sourceId, ct).ConfigureAwait(false) is null
            ? null
            : await channels.ListUnmatchedAsync(sourceId, Math.Clamp(limit, 1, MaxPageSize), Math.Max(0, offset), ct).ConfigureAwait(false);

    public async Task<int> EditAsync(EditLiveTvChannelsRequest request, CancellationToken ct)
    {
        var edits = request.Channels.Select(item => new LiveTvChannelEdit(item.Id, item.Name, item.IsHidden)).ToList();
        if (edits.Count > MaxEditsPerRequest)
        {
            throw new LiveTvSourceException($"Change at most {MaxEditsPerRequest:N0} channels at a time.");
        }

        if (edits.Any(edit => edit.UserName is { Length: > 100 }))
        {
            throw new LiveTvSourceException("A channel name can be at most 100 characters.");
        }

        return await channels.EditAsync(edits, clock.GetUtcNow(), ct).ConfigureAwait(false);
    }

    /// <summary>Puts the listed channels first, in order. False when the source does not exist.</summary>
    public async Task<bool> ReorderAsync(Guid sourceId, IReadOnlyList<Guid> orderedIds, CancellationToken ct)
    {
        if (await sources.FindAsync(sourceId, ct).ConfigureAwait(false) is null)
        {
            return false;
        }

        await channels.SetOrderAsync(sourceId, orderedIds, clock.GetUtcNow(), ct).ConfigureAwait(false);
        return true;
    }

    private static LiveTvChannelQuery Query(Guid? sourceId, string? search, int limit, int offset, bool watchable) => new()
    {
        SourceId = sourceId,
        Search = search,
        Limit = Math.Clamp(limit, 1, MaxPageSize),
        Offset = Math.Max(0, offset),
        WatchableOnly = watchable,
    };
}
