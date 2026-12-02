using MediaEngine.Contracts.LiveTv;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.LiveTv;

namespace MediaEngine.Api.Services.LiveTv;

/// <summary>A source with the numbers the settings page shows.</summary>
internal sealed record LiveTvSourceView(LiveTvSource Source, LiveTvSourceCounts Counts, bool RefreshRunning);

/// <summary>
/// Adds, changes and removes Live TV sources (spec live-tv-and-dvr WP1, WP1b). A problem a person can fix comes back as a
/// <see cref="LiveTvSourceException"/> in plain words. Playlist and guide addresses go straight into the encrypted keys store.
/// </summary>
internal sealed class LiveTvSourceService(
    LiveTvSourceRepository sources,
    LiveTvChannelRepository channels,
    LiveTvSourceSecrets secrets,
    HdHomeRunClient tuners,
    LiveTvRefreshQueue refreshQueue,
    IConfigurationLoader configuration,
    TimeProvider clock)
{
    private const int MaxNameLength = 80;
    private const int MaxSources = 50;

    public async Task<bool> HasSourcesAsync(CancellationToken ct) => await sources.CountAsync(ct).ConfigureAwait(false) > 0;

    public async Task<int> CountAsync(CancellationToken ct) => await sources.CountAsync(ct).ConfigureAwait(false);

    public async Task<IReadOnlyList<LiveTvSourceView>> ListAsync(CancellationToken ct)
    {
        var views = new List<LiveTvSourceView>();
        foreach (var source in await sources.ListAsync(ct).ConfigureAwait(false))
        {
            views.Add(await ViewAsync(source, ct).ConfigureAwait(false));
        }

        return views;
    }

    public async Task<LiveTvSourceView?> GetAsync(Guid id, CancellationToken ct) =>
        await sources.FindAsync(id, ct).ConfigureAwait(false) is { } source ? await ViewAsync(source, ct).ConfigureAwait(false) : null;

    /// <summary>Adds a network tuner a person confirmed. The box is asked again, so only the address is taken from the person.</summary>
    public async Task<LiveTvSourceView> ConfirmTunerAsync(string? address, string? name, CancellationToken ct)
    {
        await EnsureRoomAsync(ct).ConfigureAwait(false);
        if (!LocalNetworkAddress.TryNormalizeTunerAddress(address, out var uri, out var problem))
        {
            throw new LiveTvSourceException(problem ?? "That address cannot be used.");
        }

        var device = await tuners.GetDeviceAsync(uri!, ct).ConfigureAwait(false);
        if (await sources.FindByDeviceIdAsync(device.DeviceId, ct).ConfigureAwait(false) is not null)
        {
            throw new LiveTvSourceException("That tuner is already added.");
        }

        var now = clock.GetUtcNow();
        var source = new LiveTvSource
        {
            Id = Guid.NewGuid(),
            Kind = LiveTvSourceKinds.NetworkTuner,
            Name = CleanName(name) ?? Truncate(device.Name),
            Status = LiveTvSourceStatuses.Active,
            DeviceId = device.DeviceId,
            DeviceModel = device.Model,
            DeviceAddress = device.BaseAddress.GetLeftPart(UriPartial.Authority),
            TunerCount = device.TunerCount,
            MaxStreams = Math.Max(1, device.TunerCount),
            // A tuner's channel list is re-read every night by default, so a rescan on the box shows up without a visit to settings.
            RefreshIntervalMinutes = 1440,
            NextRefreshAt = now.AddMinutes(1440),
            CreatedAt = now,
            UpdatedAt = now,
        };
        await sources.AddAsync(source, ct).ConfigureAwait(false);
        await refreshQueue.QueueAsync(source.Id, ct).ConfigureAwait(false);
        return await ViewAsync(source, ct).ConfigureAwait(false);
    }

    public async Task<LiveTvSourceView> AddIptvAsync(AddIptvSourceRequest request, CancellationToken ct)
    {
        await EnsureRoomAsync(ct).ConfigureAwait(false);
        var settings = configuration.LoadLiveTv();
        var name = CleanName(request.Name) ?? throw new LiveTvSourceException("Give the source a name.");
        LiveTvContentReader.ValidateLocation(request.PlaylistLocation, request.PlaylistIsFile, LiveTvContentReader.PlaylistFileExtensions, "playlist");
        var hasGuide = !string.IsNullOrWhiteSpace(request.GuideLocation);
        if (hasGuide)
        {
            LiveTvContentReader.ValidateLocation(request.GuideLocation, request.GuideIsFile, LiveTvContentReader.GuideFileExtensions, "guide");
        }

        var streams = CheckStreams(request.StreamsAtOnce, settings.MaxStreamsLimit);
        var interval = CheckInterval(request.RefreshIntervalMinutes, settings.RefreshIntervalsMinutes);
        var now = clock.GetUtcNow();
        var source = new LiveTvSource
        {
            Id = Guid.NewGuid(),
            Kind = LiveTvSourceKinds.Iptv,
            Name = name,
            Status = LiveTvSourceStatuses.Active,
            MaxStreams = streams,
            PlaylistLocationKind = request.PlaylistIsFile ? LiveTvLocationKinds.File : LiveTvLocationKinds.Address,
            GuideLocationKind = hasGuide ? (request.GuideIsFile ? LiveTvLocationKinds.File : LiveTvLocationKinds.Address) : null,
            RefreshIntervalMinutes = interval,
            NextRefreshAt = interval > 0 ? now.AddMinutes(interval) : null,
            CreatedAt = now,
            UpdatedAt = now,
        };

        // Keys first: a source whose address could not be saved must not exist.
        await secrets.SetPlaylistAsync(source.Id, request.PlaylistLocation, ct).ConfigureAwait(false);
        try
        {
            if (hasGuide)
            {
                await secrets.SetGuideAsync(source.Id, request.GuideLocation!, ct).ConfigureAwait(false);
            }

            await sources.AddAsync(source, ct).ConfigureAwait(false);
        }
        catch
        {
            await secrets.RemoveAllAsync(source.Id, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        await refreshQueue.QueueAsync(source.Id, ct).ConfigureAwait(false);
        return await ViewAsync(source, ct).ConfigureAwait(false);
    }

    public async Task<LiveTvSourceView?> UpdateAsync(Guid id, UpdateLiveTvSourceRequest request, CancellationToken ct)
    {
        var source = await sources.FindAsync(id, ct).ConfigureAwait(false);
        if (source is null)
        {
            return null;
        }

        var settings = configuration.LoadLiveTv();
        var locationChanged = false;
        if (request.Name is not null)
        {
            source.Name = CleanName(request.Name) ?? throw new LiveTvSourceException("Give the source a name.");
        }

        if (request.Status is not null)
        {
            source.Status = request.Status is LiveTvSourceStatuses.Active or LiveTvSourceStatuses.Paused
                ? request.Status
                : throw new LiveTvSourceException("A source is either active or paused.");
        }

        if (request.StreamsAtOnce is { } streams)
        {
            var limit = source.Kind == LiveTvSourceKinds.NetworkTuner ? Math.Max(1, source.TunerCount) : settings.MaxStreamsLimit;
            source.MaxStreams = CheckStreams(streams, limit);
        }

        if (request.RefreshIntervalMinutes is { } interval)
        {
            source.RefreshIntervalMinutes = CheckInterval(interval, settings.RefreshIntervalsMinutes);
            source.NextRefreshAt = source.RefreshIntervalMinutes > 0 ? clock.GetUtcNow().AddMinutes(source.RefreshIntervalMinutes) : null;
        }

        if (request.PlaylistLocation is not null)
        {
            if (source.Kind != LiveTvSourceKinds.Iptv)
            {
                throw new LiveTvSourceException("A network tuner has no playlist.");
            }

            LiveTvContentReader.ValidateLocation(request.PlaylistLocation, request.PlaylistIsFile, LiveTvContentReader.PlaylistFileExtensions, "playlist");
            await secrets.SetPlaylistAsync(id, request.PlaylistLocation, ct).ConfigureAwait(false);
            source.PlaylistLocationKind = request.PlaylistIsFile ? LiveTvLocationKinds.File : LiveTvLocationKinds.Address;
            locationChanged = true;
        }

        if (request.GuideLocation is not null)
        {
            if (string.IsNullOrWhiteSpace(request.GuideLocation))
            {
                await secrets.RemoveGuideAsync(id, ct).ConfigureAwait(false);
                source.GuideLocationKind = null;
            }
            else
            {
                LiveTvContentReader.ValidateLocation(request.GuideLocation, request.GuideIsFile, LiveTvContentReader.GuideFileExtensions, "guide");
                await secrets.SetGuideAsync(id, request.GuideLocation, ct).ConfigureAwait(false);
                source.GuideLocationKind = request.GuideIsFile ? LiveTvLocationKinds.File : LiveTvLocationKinds.Address;
            }

            locationChanged = true;
        }

        source.UpdatedAt = clock.GetUtcNow();
        await sources.UpdateAsync(source, ct).ConfigureAwait(false);
        if (locationChanged)
        {
            await refreshQueue.QueueAsync(id, ct).ConfigureAwait(false);
        }

        return await ViewAsync(source, ct).ConfigureAwait(false);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct)
    {
        if (!await sources.DeleteAsync(id, ct).ConfigureAwait(false))
        {
            return false;
        }

        await secrets.RemoveAllAsync(id, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Queues a refresh now. Null when the source does not exist.</summary>
    public async Task<(Guid OperationId, bool AlreadyQueued)?> RefreshAsync(Guid id, CancellationToken ct) =>
        await sources.FindAsync(id, ct).ConfigureAwait(false) is null ? null : await refreshQueue.QueueAsync(id, ct).ConfigureAwait(false);

    public async Task<(IReadOnlyList<LiveTvGroup> Groups, int Total)?> ListGroupsAsync(Guid id, string? search, int limit, int offset, CancellationToken ct)
    {
        if (await sources.FindAsync(id, ct).ConfigureAwait(false) is null)
        {
            return null;
        }

        return (await sources.ListGroupsAsync(id, search, limit, offset, ct).ConfigureAwait(false), await sources.CountGroupsAsync(id, search, ct).ConfigureAwait(false));
    }

    /// <summary>
    /// Ticks or unticks groups. Only ticked groups reach the channel list and the guide, so a change queues a refresh to bring the guide in
    /// line. Null when the source does not exist.
    /// </summary>
    public async Task<int?> SetGroupsAsync(Guid id, IReadOnlyDictionary<string, bool> enabledByName, CancellationToken ct)
    {
        if (await sources.FindAsync(id, ct).ConfigureAwait(false) is null)
        {
            return null;
        }

        var changed = await sources.SetGroupsEnabledAsync(id, enabledByName, ct).ConfigureAwait(false);
        if (changed > 0)
        {
            await refreshQueue.QueueAsync(id, ct).ConfigureAwait(false);
        }

        return changed;
    }

    private async Task<LiveTvSourceView> ViewAsync(LiveTvSource source, CancellationToken ct) =>
        new(source, await channels.CountsAsync(source.Id, ct).ConfigureAwait(false), await refreshQueue.IsQueuedOrRunningAsync(source.Id, ct).ConfigureAwait(false));

    private async Task EnsureRoomAsync(CancellationToken ct)
    {
        if (await sources.CountAsync(ct).ConfigureAwait(false) >= MaxSources)
        {
            throw new LiveTvSourceException($"Library keeps at most {MaxSources} Live TV sources. Remove one first.");
        }
    }

    private static string? CleanName(string? name)
    {
        var trimmed = name?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : Truncate(trimmed);
    }

    private static string Truncate(string value) => value.Length <= MaxNameLength ? value : value[..MaxNameLength];

    private static int CheckStreams(int streams, int limit) =>
        streams >= 1 && streams <= limit
            ? streams
            : throw new LiveTvSourceException($"Streams at once must be between 1 and {limit}.");

    private static int CheckInterval(int minutes, IReadOnlyList<int> allowed) =>
        allowed.Contains(minutes)
            ? minutes
            : throw new LiveTvSourceException("Choose one of the refresh schedules offered.");
}
