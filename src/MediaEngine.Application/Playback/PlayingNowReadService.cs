using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.Playback;

/// <summary>
/// Builds the Playing now list for an administrator: one row per job and per session not already shown with its job, across every account
/// and profile, newest first. Vault titles are masked here, so nothing downstream can leak one (playing-now spec D15).
/// </summary>
public sealed class PlayingNowReadService(
    PlaybackActivityRegistry registry,
    IPlayingNowNames names,
    IConfigurationLoader configuration,
    TimeProvider clock,
    EncodeSlotGate slots)
{
    public const string VaultTitle = "Vault title";

    public async Task<PlayingNowDto> GetAsync(CancellationToken ct)
    {
        var settings = configuration.LoadTranscoding();
        var now = clock.GetUtcNow();
        var grace = TimeSpan.FromSeconds(Math.Max(1, settings.GraceSecondsAfterLastViewer));
        var pausedFor = TimeSpan.FromMinutes(Math.Max(1, settings.PausedCountsAsWatchingMinutes));
        var profileNames = new Dictionary<Guid, (string? Name, bool Kids)>();
        var people = new Dictionary<Guid, string?>();
        var rows = new List<PlayingNowRowDto>();
        var live = registry.Watches.Where(w => PlaybackActivityRegistry.IsLive(w, now, pausedFor)).ToArray();
        var jobs = registry.Encodes;
        var conversions = jobs.Where(e => e.Kind == PlayingNowKinds.PlaybackEncode).ToLookup(e => e.AssetId);
        var viewers = live.ToLookup(w => w.AssetId);
        var combined = new HashSet<Guid>();

        foreach (var encode in jobs)
        {
            var offline = encode.Kind == PlayingNowKinds.OfflineEncode;
            var sessions = viewers[encode.AssetId];
            // A shared job has its own Stop button. Never choose a representative viewer
            // for it, or attach a viewer to an offline copy of the same film.
            WatchEntry? watch = null;
            if (!offline)
            {
                var readers = sessions.Where(w => w.PackageId == encode.Id).Take(2).ToArray();
                if (readers is [var reader])
                {
                    watch = reader;
                }
                else if (readers.Length == 0 && conversions[encode.AssetId].Count() == 1 && sessions.Count() == 1
                    && sessions.First() is { PackageId: null, ReadDirectly: false } only)
                {
                    watch = only;
                }

                if (watch is not null)
                {
                    combined.Add(watch.PlayerSessionId);
                }
            }

            var watched = !offline && registry.HasViewer(encode, now, pausedFor);
            int? stopsIn = !offline && !watched
                ? (int)Math.Max(0, Math.Ceiling((encode.ViewerClosedAt is { } closedAt
                    ? TimeSpan.FromTicks(Math.Min((grace - (now - encode.LastViewerAt)).Ticks, (PlaybackActivityRegistry.StopAfterClose - (now - closedAt)).Ticks))
                    : grace - (now - encode.LastViewerAt)).TotalSeconds))
                : null;
            var vault = sessions.Any(w => w.IsVault);
            var affected = PlaybackActivityRegistry.Affected(encode, sessions).ToArray();
            var labels = new List<string>();
            if (!vault)
            {
                foreach (var viewer in affected)
                {
                    var viewerProfile = await ProfileAsync(viewer.ProfileId, profileNames, ct).ConfigureAwait(false);
                    labels.Add(string.Join(" · ", new[] { viewerProfile.Name, viewer.DeviceName }.Where(v => !string.IsNullOrWhiteSpace(v))));
                }
            }
            var (profileName, kids) = watch is null ? (null, false) : await ProfileAsync(watch.ProfileId, profileNames, ct).ConfigureAwait(false);
            var step = encode.WaitingForSlot ? PlayingNowSteps.Preparing : encode.Step;
            rows.Add(new PlayingNowRowDto
            {
                Id = encode.Id.ToString("D"),
                Kind = encode.Kind,
                Title = vault ? VaultTitle : watch?.Title ?? encode.Title ?? sessions.FirstOrDefault()?.Title ?? "Preparing a video",
                Subtitle = vault ? null : watch?.Subtitle ?? VersionLine(watch),
                CoverUrl = vault ? null : watch?.CoverUrl,
                AccountId = watch?.AccountId.ToString("D"),
                ProfileId = watch?.ProfileId.ToString("D"),
                DeviceId = watch?.DeviceId?.ToString("D"),
                PersonName = watch is null ? encode.RequestedBy : await PersonAsync(watch.AccountId, people, ct).ConfigureAwait(false) ?? profileName,
                ProfileName = profileName,
                IsKidsProfile = kids,
                DeviceName = watch?.DeviceName,
                Step = step,
                PreparingReason = encode.WaitingForSlot ? "Waiting for a free slot" : step == PlayingNowSteps.Preparing ? "Reading the file" : null,
                WaitingForSlot = encode.WaitingForSlot,
                PercentPrepared = encode.WaitingForSlot ? null : encode.Percent?.Invoke(),
                PositionSeconds = watch?.PositionSeconds,
                DurationSeconds = watch?.DurationSeconds,
                Heaviness = encode.WaitingForSlot ? null : encode.Heaviness,
                RanOn = encode.WaitingForSlot ? null : EncodeHeaviness.PlaceWords(encode.RanOn),
                ToneMapRanOn = encode.WaitingForSlot ? null : encode.ToneMapRanOn,
                IsWatched = watched,
                StopsInSeconds = stopsIn,
                OfflineQuality = encode.Quality,
                CanStop = !encode.IsStopping,
                StartedAt = watch?.StartedAt ?? encode.StartedAt,
                LastObservedAt = watch?.LastObservedAt,
                PlaybackState = watch is null ? null : registry.StateOf(watch),
                ObservedMethod = watch?.ObservedMethod,
                Client = vault ? null : watch?.Client,
                Connection = watch?.Connection,
                Source = vault ? null : encode.Source,
                Target = vault ? null : encode.Target,
                Reason = vault ? null : encode.Reason,
                Encoder = encode.Encoder,
                StopToken = PlaybackActivityRegistry.StopToken(encode, affected, watched),
                AffectedViewers = labels,
            });
        }

        foreach (var watch in live.Where(w => !combined.Contains(w.PlayerSessionId)))
        {
            var (profileName, kids) = await ProfileAsync(watch.ProfileId, profileNames, ct).ConfigureAwait(false);
            rows.Add(new PlayingNowRowDto
            {
                Id = string.Empty,
                Kind = PlayingNowKinds.Watching,
                Title = watch.IsVault ? VaultTitle : watch.Title,
                Subtitle = watch.IsVault ? null : watch.Subtitle ?? VersionLine(watch),
                CoverUrl = watch.IsVault ? null : watch.CoverUrl,
                AccountId = watch.AccountId.ToString("D"),
                ProfileId = watch.ProfileId.ToString("D"),
                DeviceId = watch.DeviceId?.ToString("D"),
                PersonName = await PersonAsync(watch.AccountId, people, ct).ConfigureAwait(false) ?? profileName,
                ProfileName = profileName,
                IsKidsProfile = kids,
                DeviceName = watch.DeviceName,
                Step = watch.ObservedMethod ?? PlayingNowSteps.Watching,
                PositionSeconds = watch.PositionSeconds,
                DurationSeconds = watch.DurationSeconds,
                IsWatched = true,
                StartedAt = watch.StartedAt,
                PlaybackState = registry.StateOf(watch),
                LastObservedAt = watch.LastObservedAt,
                Client = watch.IsVault ? null : watch.Client,
                Connection = watch.Connection,
                ObservedMethod = watch.ObservedMethod,
            });
        }

        var ordered = rows.OrderByDescending(r => r.StartedAt).ToArray();
        var running = ordered.Where(r => r.Kind != PlayingNowKinds.Watching && !r.WaitingForSlot).ToArray();
        var heaviest = running.Where(r => r.Heaviness is not null)
            .OrderByDescending(r => r.Heaviness == PlayingNowHeaviness.Heavy ? 2 : r.Heaviness == PlayingNowHeaviness.Medium ? 1 : 0)
            .FirstOrDefault();
        return new PlayingNowDto
        {
            Rows = ordered,
            MaxActiveEncodes = slots.Limit,
            // Only picture conversions and offline copies take a slot; repackaging and sound-only conversions run beside them.
            ActiveEncodes = running.Count(r => r.Kind == PlayingNowKinds.OfflineEncode || r.Step == PlayingNowSteps.EncodingPicture),
            WatchingCount = live.Length,
            PreparingCount = ordered.Count(r => r.Kind != PlayingNowKinds.Watching),
            HeaviestLoad = heaviest?.Heaviness,
            HeaviestRanOn = heaviest?.RanOn,
        };
    }

    /// <summary>
    /// A film's line under its title names the copy that is streaming ("Mobile version", "High version", "Original version"), because a film has no
    /// show-and-episode line to show there (mobile-versions-of-films section 6c). Null when no copy was named.
    /// </summary>
    private string? VersionLine(WatchEntry? watch) =>
        watch is not null && registry.VersionNameOf(watch.AssetId, watch.ProfileId) is { } name ? $"{name} version" : null;

    private async Task<(string? Name, bool Kids)> ProfileAsync(Guid profileId, Dictionary<Guid, (string? Name, bool Kids)> cache, CancellationToken ct)
    {
        if (!cache.TryGetValue(profileId, out var found))
        {
            found = await names.ProfileAsync(profileId, ct).ConfigureAwait(false);
            cache[profileId] = found;
        }

        return found;
    }

    private async Task<string?> PersonAsync(Guid accountId, Dictionary<Guid, string?> cache, CancellationToken ct)
    {
        if (!cache.TryGetValue(accountId, out var name))
        {
            name = await names.PersonAsync(accountId, ct).ConfigureAwait(false);
            cache[accountId] = name;
        }

        return name;
    }
}

/// <inheritdoc cref="IPlayingNowNames"/>
public sealed class PlayingNowNames(IProfileRepository profiles, IAccountRepository accounts) : IPlayingNowNames
{
    public async Task<(string? Name, bool Kids)> ProfileAsync(Guid profileId, CancellationToken ct)
    {
        var profile = await profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false);
        return (profile?.DisplayName, profile?.IsKidsProfile ?? false);
    }

    public async Task<string?> PersonAsync(Guid accountId, CancellationToken ct)
    {
        var home = await accounts.GetDefaultProfileIdAsync(accountId, ct).ConfigureAwait(false);
        return home is { } id ? (await profiles.GetByIdAsync(id, ct).ConfigureAwait(false))?.DisplayName : null;
    }
}
