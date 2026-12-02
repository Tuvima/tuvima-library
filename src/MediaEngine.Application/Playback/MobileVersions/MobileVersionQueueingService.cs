using MediaEngine.Storage.Playback;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>
/// Puts every film that has been identified and shown into the Mobile version queue (spec D2, D5, A4). It looks every half minute, so a new
/// film is in the queue well within a minute of being identified; the films already in the library are reached the same way, newest first
/// (the film's own date of being added is the queue order). Only films, and only in a Managed folder with file write-back on: a film in a
/// Read-only folder gets no row at all, and its page says "folder is read-only". Mobile versions switched off queue nothing new
/// (on-demand copies still work).
/// </summary>
public sealed class MobileVersionQueueingService(
    MediaVersionRepository versions,
    IMobileVersionSettingsStore settingsStore,
    MobileVersionFolderPolicy policy,
    TimeProvider clock,
    ILogger<MobileVersionQueueingService> logger) : BackgroundService
{
    /// <summary>How often the library is looked at for films that have no version yet.</summary>
    internal static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(30);

    private const int PageSize = 250;
    private const int MaxPagesPerPass = 8;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // The Engine's start-up (scans, recovery) gets a short head start.
            await Task.Delay(TimeSpan.FromSeconds(10), clock, stoppingToken).ConfigureAwait(false);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await QueueNewFilmsAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Looking for films that need a mobile version failed; it will be tried again");
                }

                await Task.Delay(LookEvery, clock, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The Engine is stopping.
        }
    }

    /// <summary>One pass: adds a waiting Mobile version for every presented film in a Managed folder that has none. Returns how many were added.</summary>
    public async Task<int> QueueNewFilmsAsync(CancellationToken ct)
    {
        var settings = await settingsStore.LoadAsync(ct).ConfigureAwait(false);
        if (!settings.Enabled)
        {
            return 0;
        }

        var added = 0;
        var offset = 0;
        for (var page = 0; page < MaxPagesPerPass; page++)
        {
            var candidates = await versions.ListFilmsWithoutMobileVersionAsync(offset, PageSize, ct).ConfigureAwait(false);
            var addedOnPage = 0;
            foreach (var film in candidates)
            {
                // A film in a Read-only folder is skipped, not recorded: it has no version row, and it is looked at again next time in case the folder changes.
                if (!policy.IsManaged(film.FilePath))
                {
                    continue;
                }

                var row = new MediaVersionRow(
                    Guid.NewGuid(), film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting, null, 0, 0, null, null, null, null,
                    // The row is dated by when the film was added, so "newest films first" is the queue order.
                    film.PresentedAt, null, null, false, false, null, null, 0);
                if (await versions.AddIfMissingAsync(row, ct).ConfigureAwait(false))
                {
                    added++;
                    addedOnPage++;
                }
            }

            if (candidates.Count < PageSize)
            {
                break;
            }

            // Films that were just added no longer appear in the list, so only the ones that stayed move the page on.
            offset += candidates.Count - addedOnPage;
        }

        if (added > 0)
        {
            logger.LogInformation("{Count} films were added to the mobile version queue", added);
        }

        return added;
    }
}
