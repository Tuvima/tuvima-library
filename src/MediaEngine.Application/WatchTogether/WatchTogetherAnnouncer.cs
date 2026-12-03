using System.Threading.Channels;

namespace MediaEngine.Application.WatchTogether;

/// <summary>
/// The in-memory line between a room and the outside. <see cref="Announce"/> returns at once; if a burst fills the line the oldest waiting
/// announcement is dropped, so a runaway room can never grow memory or slow a session. Announcements are never stored: if the Engine stops,
/// the ones still waiting are gone, which is right for "what is happening now".
/// </summary>
public sealed class WatchTogetherAnnouncer : IWatchTogetherAnnouncer
{
    private readonly Channel<WatchTogetherAnnouncement> _channel = Channel.CreateBounded<WatchTogetherAnnouncement>(
        new BoundedChannelOptions(256) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    public ChannelReader<WatchTogetherAnnouncement> Reader => _channel.Reader;

    public void Announce(WatchTogetherAnnouncement announcement)
    {
        if (announcement is not null)
        {
            _channel.Writer.TryWrite(announcement);
        }
    }
}

/// <summary>Takes announcements off the <see cref="WatchTogetherAnnouncer"/> one at a time and hands them to the <see cref="WatchTogetherAnnouncementService"/>.</summary>
public sealed class WatchTogetherAnnouncementWorker(
    WatchTogetherAnnouncer queue,
    WatchTogetherAnnouncementService service,
    ILogger<WatchTogetherAnnouncementWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var announcement in queue.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await service.AnnounceAsync(announcement, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "A Watch Together announcement ({EventType}) could not be delivered.", announcement.EventType);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The Engine is stopping.
        }
    }
}
