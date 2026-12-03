using System.Globalization;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Storage.Playback;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>What one clean-up pass did.</summary>
public sealed record MobileVersionCleanupRun(bool Warned, int Removed, long BytesFreed);

/// <summary>
/// Clean-up of unused extra versions (spec D16, A10). Every 15 minutes it looks at how full the storage is (what every ready version takes against the
/// existing shadow storage limit) and asks <see cref="CleanupPlanner"/> what to do:
/// <list type="bullet">
/// <item>Under the warning level (85% by default) nothing happens, and an earlier warning is forgotten so a later one starts its three days afresh.</item>
/// <item>At the warning level, each unused High that would be removed is listed (its warning time is noted) and one notification says how many and how much
/// room that frees. It is sent when something is newly listed, so a pass that finds nothing new says nothing.</item>
/// <item>Only at the removal level (90% by default), and only for a High that has been listed for the whole warning delay, unused for the unused period, not kept
/// and not "Keep for good": oldest first, until usage is under the target. The file and its subtitle files are deleted, the version is marked removed on
/// purpose (rules never remake it) and each removal is a line in Library activity. A Mobile version is never removed here.</item>
/// </list>
/// "Used" is when a version was last streamed or downloaded (<see cref="MediaVersionRepository.MarkUsedAsync"/>, called by playback and downloads).
/// </summary>
public sealed class MobileVersionCleanupService(
    MediaVersionRepository versions,
    IMobileVersionSettingsStore settingsStore,
    MobileVersionCleanupReader reader,
    MobileVersionFolderPolicy folderPolicy,
    INotificationPublisher notifications,
    ISystemActivityRepository activity,
    TimeProvider clock,
    ILogger<MobileVersionCleanupService> logger) : BackgroundService
{
    private readonly MobileVersionFileRemover _fileRemover = new(folderPolicy);

    /// <summary>How often clean-up looks at the storage.</summary>
    internal static readonly TimeSpan RunEvery = TimeSpan.FromMinutes(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // The Engine's start-up gets a head start.
            await Task.Delay(TimeSpan.FromMinutes(2), clock, stoppingToken).ConfigureAwait(false);
            using var timer = new PeriodicTimer(RunEvery, clock);
            do
            {
                try
                {
                    await RunOnceAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "The mobile version clean-up pass failed; it will be tried again");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The Engine is stopping.
        }
    }

    /// <summary>One pass of clean-up.</summary>
    public async Task<MobileVersionCleanupRun> RunOnceAsync(CancellationToken ct)
    {
        var settings = await settingsStore.LoadAsync(ct).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        var view = await reader.ReadAsync(settings, now, ct).ConfigureAwait(false);
        var plan = view.Plan;

        if (!plan.WarningActive)
        {
            // Back under the warning level (or nothing is eligible): an old warning no longer counts, so the next one starts its waiting period afresh.
            var stale = view.ExtrasById.Values.Where(extra => extra.Version.WarnedAt is not null).Select(extra => extra.Version.Id).ToList();
            await versions.ClearWarnedAsync(stale, ct).ConfigureAwait(false);
            return new MobileVersionCleanupRun(false, 0, 0);
        }

        var warned = false;
        var newlyListed = plan.Planned.Where(item => item.NewlyListed).ToList();
        if (newlyListed.Count > 0)
        {
            await versions.SetWarnedAsync(newlyListed.Select(item => view.ExtrasById[item.VersionId].Version.Id).ToList(), now, ct).ConfigureAwait(false);
            notifications.Publish(new NotificationRequest(
                NotificationEventIds.MobileVersionsCleanupWarning,
                "mobile-versions",
                WarningSentence(plan, settings.Cleanup.WarnDaysBefore)));
            warned = true;
        }

        var removed = 0;
        long freed = 0;
        foreach (var due in plan.RemoveNow)
        {
            ct.ThrowIfCancellationRequested();
            var extra = view.ExtrasById[due.VersionId];
            if (await RemoveAsync(extra, settings.Cleanup, view.UsedPercent, ct).ConfigureAwait(false))
            {
                removed++;
                freed += extra.Version.SizeBytes;
            }
        }

        return new MobileVersionCleanupRun(warned, removed, freed);
    }

    // The sentence the notification and the Settings banner say: "Library will start removing unused extra versions in 3 days. 37 versions, 62 GB."
    private static string WarningSentence(CleanupPlan plan, int days)
    {
        var when = days switch
        {
            <= 0 => "soon",
            1 => "in 1 day",
            _ => $"in {days.ToString(CultureInfo.InvariantCulture)} days",
        };
        var count = plan.Planned.Count;
        var gigabytes = plan.BytesToFree / (double)MobileVersionCleanupReader.BytesPerGb;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"Library will start removing unused extra versions {when}. {count} {(count == 1 ? "version" : "versions")}, {Math.Round(gigabytes)} GB.");
    }

    private async Task<bool> RemoveAsync(MediaVersionWithWork extra, MobileVersionCleanupSettings cleanup, double usedPercent, CancellationToken ct)
    {
        // Read it again: a person may have kept it ("Keep" counts as used now and clears the warning), or it may have been used, since the plan was made.
        var current = await versions.GetWithWorkAsync(extra.Version.Id, ct).ConfigureAwait(false);
        if (current is not { Version: { Label: MediaVersionLabels.High, State: MediaVersionStates.Ready, KeepForGood: false } })
        {
            return false;
        }

        var now = clock.GetUtcNow();
        var lastActivity = current.Version.LastUsedAt ?? current.Version.CreatedAt;
        if (lastActivity > now - TimeSpan.FromDays(cleanup.UnusedDays))
        {
            return false;
        }

        // A version that is no longer listed as a planned removal, or whose warning period has not run out, was kept (or never warned about).
        if (current.Version.WarnedAt is not { } warnedAt || warnedAt + TimeSpan.FromDays(cleanup.WarnDaysBefore) > now)
        {
            return false;
        }

        if ((await versions.ListOnConnectedDeviceAsync(ct).ConfigureAwait(false)).Contains((current.Version.AssetId, current.Version.Label)))
        {
            return false;
        }

        // Only the copy Library made beside its film, in a folder that is still Managed, is ever deleted. An original is never touched.
        var film = await versions.FindFilmFileAsync(current.WorkId, ct).ConfigureAwait(false);
        if (film is null)
        {
            return false;
        }

        var removal = _fileRemover.Remove(film.FilePath, VersionLabel.High, current.Version.Path);
        if (!removal.IsGone)
        {
            logger.LogWarning(
                "The extra version {Path} was not deleted ({Outcome}: {Reason}); clean-up will look again", current.Version.Path, removal.Outcome, removal.Reason);
            return false;
        }

        await versions.SetRemovedAsync(current.Version.AssetId, current.Version.Label, onPurpose: true, ct).ConfigureAwait(false);
        await versions.ClearFileAsync(current.Version.AssetId, current.Version.Label, ct).ConfigureAwait(false);

        var title = (await versions.GetFilmTitlesAsync([current.WorkId], ct).ConfigureAwait(false)).GetValueOrDefault(current.WorkId, "a film");
        var gigabytes = current.Version.SizeBytes / (double)MobileVersionCleanupReader.BytesPerGb;
        var detail = string.Create(
            CultureInfo.InvariantCulture,
            $"Removed the High version of {title} ({gigabytes:0.0} GB) to make room: unused for {cleanup.UnusedDays} days and storage was at {Math.Floor(usedPercent)}%.");
        await activity.LogAsync(new SystemActivityEntry
        {
            ActionType = SystemActionType.MobileVersionRemoved,
            OccurredAt = clock.GetUtcNow(),
            CollectionName = title,
            EntityId = current.Version.AssetId,
            EntityType = "MediaAsset",
            Detail = detail,
        }, ct).ConfigureAwait(false);
        logger.LogInformation("{Detail}", detail);
        return true;
    }
}
