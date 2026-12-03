using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>What clean-up sees right now: how full the storage is, what it would do, and the extras behind each planned id.</summary>
public sealed record MobileVersionCleanupView(
    long UsedBytes,
    long LimitBytes,
    CleanupPlan Plan,
    IReadOnlyDictionary<string, MediaVersionWithWork> ExtrasById)
{
    /// <summary>Percent of the storage limit in use (0 when there is no limit).</summary>
    public double UsedPercent => LimitBytes <= 0 ? 0 : UsedBytes * 100.0 / LimitBytes;
}

/// <summary>
/// Reads the storage use and plans the clean-up (spec D16). One place for the status page's warning and the clean-up work, so they always agree.
/// The storage cap is the existing shadow storage limit; use is what every ready version (Mobile and High) takes.
/// </summary>
public sealed class MobileVersionCleanupReader(MediaVersionRepository versions, IConfigurationLoader configuration)
{
    internal const long BytesPerGb = 1024L * 1024L * 1024L;

    /// <summary>What the ready versions take and the storage limit they are held to, in bytes.</summary>
    public async Task<(long UsedBytes, long LimitBytes)> ReadUsageAsync(CancellationToken ct)
    {
        var summary = await versions.GetSummaryAsync(ct).ConfigureAwait(false);
        return (summary.Sum(row => row.ReadyBytes), Math.Max(1, configuration.LoadTranscoding().ShadowStorageLimitGb) * BytesPerGb);
    }

    public async Task<MobileVersionCleanupView> ReadAsync(MobileVersionSettings settings, DateTimeOffset now, CancellationToken ct)
    {
        var (usedBytes, limitBytes) = await ReadUsageAsync(ct).ConfigureAwait(false);

        var extras = await versions.ListReadyExtrasAsync(ct).ConfigureAwait(false);
        var byId = extras.ToDictionary(extra => extra.Version.Id.ToString("D"), StringComparer.Ordinal);
        if (extras.Count == 0)
        {
            return new MobileVersionCleanupView(usedBytes, limitBytes, CleanupPlan.Nothing, byId);
        }

        // A copy that a connected device lists as downloaded counts as in use (D16).
        var onDevice = (await versions.ListOnConnectedDeviceAsync(ct).ConfigureAwait(false)).ToHashSet();
        var usage = extras.Select(extra => new ExtraVersionUsage(
            extra.Version.Id.ToString("D"),
            VersionLabel.High,
            extra.Version.SizeBytes,
            extra.Version.CreatedAt,
            extra.Version.LastUsedAt,
            ListedOnConnectedDevice: onDevice.Contains((extra.Version.AssetId, extra.Version.Label)),
            Keep: false,
            KeepForGood: extra.Version.KeepForGood,
            WarnedAt: extra.Version.WarnedAt)).ToList();
        return new MobileVersionCleanupView(usedBytes, limitBytes, CleanupPlanner.Plan(now, usage, usedBytes, limitBytes, settings.Cleanup), byId);
    }
}
