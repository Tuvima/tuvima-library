using MediaEngine.Storage.LiveTv;

namespace MediaEngine.Api.Services.LiveTv;

/// <summary>What is on a channel now and what is next. Either may be null.</summary>
internal sealed record ChannelNowNext(LiveTvChannel Channel, LiveTvGuideEntry? Now, LiveTvGuideEntry? Next);

internal sealed record NowNextPage(IReadOnlyList<ChannelNowNext> Items, int Total);

/// <summary>
/// The "now and next" read model (spec live-tv-and-dvr WP2): for a page of watchable channels, the program on now and the one after it. A
/// channel's own on-air guide is trusted first (D3); a guide file fills in for a channel the tuner has nothing current for.
/// </summary>
internal sealed class LiveTvGuideReadService(LiveTvChannelRepository channels, LiveTvGuideRepository guide, TimeProvider clock)
{
    public async Task<(DateTimeOffset At, NowNextPage Page)> NowAndNextAsync(
        Guid? sourceId, string? search, DateTimeOffset? at, int limit, int offset, CancellationToken ct)
    {
        var moment = (at ?? clock.GetUtcNow()).ToUniversalTime();
        var page = await channels.ListAsync(new LiveTvChannelQuery
        {
            SourceId = sourceId,
            Search = search,
            WatchableOnly = true,
            Limit = Math.Clamp(limit, 1, LiveTvChannelService.MaxPageSize),
            Offset = Math.Max(0, offset),
        }, ct).ConfigureAwait(false);

        var entries = await guide.ListNowAndNextAsync([.. page.Items.Select(channel => channel.Id)], moment, ct).ConfigureAwait(false);
        var byChannel = entries.GroupBy(entry => entry.ChannelId).ToDictionary(group => group.Key, group => group.ToList());
        var items = page.Items.Select(channel =>
        {
            if (!byChannel.TryGetValue(channel.Id, out var rows))
            {
                return new ChannelNowNext(channel, null, null);
            }

            // One origin per channel: the tuner's own guide when it has something current, otherwise the guide file.
            var origin = rows.Any(row => row.Origin == LiveTvGuideOrigins.Tuner) ? LiveTvGuideOrigins.Tuner : LiveTvGuideOrigins.Xmltv;
            var ordered = rows.Where(row => row.Origin == origin).OrderBy(row => row.StartsAt).ToList();
            if (ordered.Count == 0)
            {
                return new ChannelNowNext(channel, null, null);
            }

            return ordered[0].StartsAt <= moment
                ? new ChannelNowNext(channel, ordered[0], ordered.ElementAtOrDefault(1))
                : new ChannelNowNext(channel, null, ordered[0]);
        }).ToList();

        return (moment, new NowNextPage(items, page.Total));
    }
}
