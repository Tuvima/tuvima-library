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
/// <para>The same pass also queues High (spec D14): when "Also make High for films that match" is on, a film that matches every filter of the rule
/// and for which High adds something gets a waiting High row, dated by when the film was added. The queue order (all Mobile first, then High, newest
/// film first) is the repository's. A High a person removed is never remade here, and neither is one that already has a row.</para>
/// </summary>
public sealed class MobileVersionQueueingService(
    MediaVersionRepository versions,
    IMobileVersionSettingsStore settingsStore,
    MobileVersionFolderPolicy policy,
    HighVersionRuleMatcher highRules,
    IKnownDevicePlayback knownDevices,
    TimeProvider clock,
    ILogger<MobileVersionQueueingService> logger) : BackgroundService
{
    /// <summary>How often the library is looked at for films that have no version yet.</summary>
    internal static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(30);

    /// <summary>How often the High rules are applied again when nothing about them changed (the rules look through the whole library).</summary>
    internal static readonly TimeSpan HighRulesEvery = TimeSpan.FromMinutes(5);

    private string? _highRulesKey;
    private DateTimeOffset _highRulesAt = DateTimeOffset.MinValue;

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
                    await QueueHighByRulesWhenDueAsync(stoppingToken).ConfigureAwait(false);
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

    // The rules look through the whole library, so they are applied when they change and every few minutes, not every half minute.
    private async Task QueueHighByRulesWhenDueAsync(CancellationToken ct)
    {
        var settings = await settingsStore.LoadAsync(ct).ConfigureAwait(false);
        var key = string.Join('|', settings.High.Enabled, string.Join(',', settings.High.Filters.Select(filter => $"{filter.Kind}:{filter.Value}:{filter.Days}")));
        var now = clock.GetUtcNow();
        if (key == _highRulesKey && now - _highRulesAt < HighRulesEvery)
        {
            return;
        }

        _highRulesKey = key;
        _highRulesAt = now;
        await QueueHighByRulesAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// One pass of the High rules: adds a waiting High version for every film that matches the rule, has no High row yet (a removed one keeps its row, so it
    /// is not remade), lives in a Managed folder and for which High adds something. Returns how many were added.
    /// </summary>
    public async Task<int> QueueHighByRulesAsync(CancellationToken ct)
    {
        var settings = await settingsStore.LoadAsync(ct).ConfigureAwait(false);
        if (!settings.Enabled || !settings.High.Enabled || settings.High.Filters.Count == 0)
        {
            return 0;
        }

        var films = (await versions.ListFilmFactsAsync(ct).ConfigureAwait(false))
            .Where(film => film.HighState is null && policy.IsManaged(film.FilePath))
            .ToList();
        if (films.Count == 0)
        {
            return 0;
        }

        var devices = await knownDevices.ListAsync(ct).ConfigureAwait(false);
        films = [.. films.Where(film => HighVersionPolicy.IsUseful(film.HeightPx, HighVersionPolicy.CodecPlaysEverywhere(film.VideoCodec, devices)))];
        var matching = await highRules.MatchAsync(settings.High.Filters, films, ct).ConfigureAwait(false);

        var added = 0;
        foreach (var film in films.Where(film => matching.Contains(film.AssetId)))
        {
            var row = new MediaVersionRow(
                Guid.NewGuid(), film.AssetId, MediaVersionLabels.High, MediaVersionStates.Waiting, null, 0, 0, null, null, null, null,
                film.PresentedAt, null, null, false, false, null, null, 0);
            if (await versions.AddIfMissingAsync(row, ct).ConfigureAwait(false))
            {
                added++;
            }
        }

        if (added > 0)
        {
            logger.LogInformation("{Count} films were added to the High version queue by the rules", added);
        }

        return added;
    }
}
