using System.Globalization;
using System.Text;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.LiveTv;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Api.Services.LiveTv;

/// <summary>How a refresh went. <see cref="Note"/> is a plain sentence for the person and never holds an address or a login.</summary>
internal sealed record LiveTvRefreshOutcome(bool Ok, string Note, bool GuideImported);

/// <summary>
/// Re-reads one source: a tuner's channel lineup or an IPTV playlist, then its guide (spec live-tv-and-dvr WP1, WP1b, WP2). The new list replaces
/// the old only once it has been read in full, so a failed refresh keeps the last good list and says so in a plain note (D11). Nothing here logs
/// an address: a provider's address often holds a password.
/// </summary>
internal sealed class LiveTvRefreshService(
    LiveTvSourceRepository sources,
    LiveTvChannelRepository channels,
    LiveTvGuideRepository guide,
    LiveTvSourceSecrets secrets,
    ISecretStore protector,
    LiveTvContentReader contentReader,
    HdHomeRunClient tuners,
    IEnumerable<IOnAirGuideReader> onAirReaders,
    IConfigurationLoader configuration,
    TimeProvider clock,
    ILogger<LiveTvRefreshService> logger)
{
    /// <summary>Refreshes a source. Returns null when the source no longer exists.</summary>
    public async Task<LiveTvRefreshOutcome?> RefreshAsync(Guid sourceId, CancellationToken ct)
    {
        var source = await sources.FindAsync(sourceId, ct).ConfigureAwait(false);
        if (source is null)
        {
            return null;
        }

        var settings = configuration.LoadLiveTv();
        var now = clock.GetUtcNow();
        var lastGood = source.LastGoodRefreshAt is not null;
        var channelsUpdated = false;

        // The channel list first: if it cannot be read, nothing else is touched and the last good list stays.
        string summary;
        try
        {
            summary = await RefreshChannelsAsync(source, settings, now, ct).ConfigureAwait(false);
            channelsUpdated = true;
        }
        catch (LiveTvSourceException ex)
        {
            return await FailAsync(source, settings, now, ex.Message + (lastGood ? " The last good list was kept." : string.Empty), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Only the kind of problem is logged: the text of a web or file error can name the provider's address.
            logger.LogWarning("Live TV source {SourceId} could not be refreshed ({Problem}).", sourceId, ex.GetType().Name);
            return await FailAsync(source, settings, now, "Something went wrong while reading the list." + (lastGood ? " The last good list was kept." : string.Empty), ct).ConfigureAwait(false);
        }

        var guideImported = false;
        string? guideNote = null;
        var guideFailed = false;
        try
        {
            (guideImported, guideNote) = await RefreshGuideAsync(source, settings, now, ct).ConfigureAwait(false);
        }
        catch (LiveTvSourceException ex)
        {
            guideFailed = true;
            guideNote = $"The guide could not be read: {ex.Message} The last good guide was kept.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("The guide of Live TV source {SourceId} could not be read ({Problem}).", sourceId, ex.GetType().Name);
            guideFailed = true;
            guideNote = "Something went wrong while reading the guide. The last good guide was kept.";
        }

        await guide.PruneAsync(now.AddHours(-Math.Max(0, settings.GuidePastHours)), now.AddDays(Math.Max(1, settings.GuideFutureDays)), ct).ConfigureAwait(false);

        var counts = await channels.CountsAsync(source.Id, ct).ConfigureAwait(false);
        var note = new StringBuilder(summary);
        if (guideNote is not null)
        {
            note.Append(' ').Append(guideNote);
        }

        if (counts.Unmatched > 0)
        {
            note.Append(' ').Append(CultureInfo.InvariantCulture, $"{counts.Unmatched:N0} channels have no guide match.");
        }

        var ok = channelsUpdated && !guideFailed;
        await sources.RecordRefreshAsync(source.Id, now, ok, note.ToString(), NextRefresh(source, settings, ok, now), guideImported, ct).ConfigureAwait(false);
        return new LiveTvRefreshOutcome(ok, note.ToString(), guideImported);
    }

    private async Task<LiveTvRefreshOutcome> FailAsync(LiveTvSource source, Domain.Configuration.LiveTvSettings settings, DateTimeOffset now, string note, CancellationToken ct)
    {
        await sources.RecordRefreshAsync(source.Id, now, false, note, NextRefresh(source, settings, false, now), false, ct).ConfigureAwait(false);
        return new LiveTvRefreshOutcome(false, note, false);
    }

    private static DateTimeOffset? NextRefresh(LiveTvSource source, Domain.Configuration.LiveTvSettings settings, bool ok, DateTimeOffset now)
    {
        if (source.RefreshIntervalMinutes <= 0)
        {
            return null;
        }

        var wait = ok ? source.RefreshIntervalMinutes : Math.Min(source.RefreshIntervalMinutes, Math.Max(1, settings.FailedRefreshRetryMinutes));
        return now.AddMinutes(wait);
    }

    private async Task<string> RefreshChannelsAsync(LiveTvSource source, Domain.Configuration.LiveTvSettings settings, DateTimeOffset now, CancellationToken ct)
    {
        List<RefreshedChannel> refreshed;
        var skippedNote = string.Empty;
        if (source.Kind == LiveTvSourceKinds.NetworkTuner)
        {
            if (!LocalNetworkAddress.TryNormalizeTunerAddress(source.DeviceAddress, out var address, out _))
            {
                throw new LiveTvSourceException("The tuner's address is not on your home network any more. Add the tuner again.");
            }

            var lineup = await tuners.GetLineupAsync(address!, ct).ConfigureAwait(false);
            refreshed = [.. lineup.Channels
                .Where(channel => Uri.TryCreate(channel.StreamAddress, UriKind.Absolute, out var stream) && LocalNetworkAddress.IsLocalHost(stream.Host))
                .Select(channel => new RefreshedChannel("n:" + channel.Number, null, channel.Number, channel.Name, null, protector.Encrypt(channel.StreamAddress)))];
            if (refreshed.Count == 0)
            {
                throw new LiveTvSourceException("The tuner has not found any channels yet. Run its channel scan, then refresh.");
            }

            if (lineup.ProtectedChannelsSkipped > 0)
            {
                skippedNote = string.Create(CultureInfo.InvariantCulture, $" {lineup.ProtectedChannelsSkipped} copy-protected channels were left out.");
            }
        }
        else
        {
            var location = await secrets.GetPlaylistAsync(source.Id, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(location))
            {
                throw new LiveTvSourceException("No playlist address is saved for this source. Enter it again on the source.");
            }

            await using var stream = await contentReader.OpenAsync(
                location, source.PlaylistLocationKind == LiveTvLocationKinds.File, settings.MaxPlaylistBytes, "playlist", ct).ConfigureAwait(false);
            using var text = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var entries = await M3uPlaylistParser.ParseAsync(text, settings.MaxChannelsPerSource, ct).ConfigureAwait(false);
            refreshed = [.. entries.Select(entry => new RefreshedChannel(
                entry.Key, entry.ProviderChannelId, entry.ChannelNumber, entry.Name, entry.Group, protector.Encrypt(entry.StreamAddress)))];
        }

        var big = source.Kind == LiveTvSourceKinds.Iptv && refreshed.Count >= Math.Max(1, settings.BigPlaylistChannelThreshold);
        var result = await channels.ApplyRefreshAsync(source.Id, refreshed, big, now, settings.MissingChannelRetentionDays, ct).ConfigureAwait(false);
        var summary = string.Create(CultureInfo.InvariantCulture, $"{refreshed.Count:N0} channels read ({result.Added:N0} new).");
        if (result.Groups > 0)
        {
            summary += string.Create(CultureInfo.InvariantCulture, $" {result.Groups:N0} groups.");
        }

        return summary + skippedNote;
    }

    private async Task<(bool Imported, string? Note)> RefreshGuideAsync(
        LiveTvSource source, Domain.Configuration.LiveTvSettings settings, DateTimeOffset now, CancellationToken ct)
    {
        var from = now.AddHours(-Math.Max(0, settings.GuidePastHours));
        var to = now.AddDays(Math.Max(1, settings.GuideFutureDays));
        var guideChannels = await channels.ListForGuideAsync(source.Id, ct).ConfigureAwait(false);
        var imported = false;
        string? note = null;

        // The tuner's own on-air guide comes first (spec D3); the file or address a person added fills in beside it.
        var onAir = source.Kind == LiveTvSourceKinds.NetworkTuner ? onAirReaders.FirstOrDefault(reader => reader.CanRead(source)) : null;
        if (onAir is not null)
        {
            var programs = await onAir.ReadAsync(source, guideChannels, from, to, ct).ConfigureAwait(false);
            await guide.ReplaceAsync(source.Id, LiveTvGuideOrigins.Tuner, programs
                .Where(program => program.EndsAt > program.StartsAt && program.EndsAt >= from && program.StartsAt <= to)
                .Select(program => new LiveTvGuideEntry
                {
                    ChannelId = program.ChannelId,
                    SourceId = source.Id,
                    Origin = LiveTvGuideOrigins.Tuner,
                    StartsAt = program.StartsAt,
                    EndsAt = program.EndsAt,
                    Title = program.Title,
                    Subtitle = program.Subtitle,
                    Description = program.Description,
                    Category = program.Category,
                    ContentRating = program.ContentRating,
                    SeasonNumber = program.SeasonNumber,
                    EpisodeNumber = program.EpisodeNumber,
                }), ct).ConfigureAwait(false);
            imported = true;
        }

        var guideLocation = source.GuideLocationKind is null ? null : await secrets.GetGuideAsync(source.Id, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(guideLocation))
        {
            await channels.SetGuideMatchesAsync(source.Id, [], ct).ConfigureAwait(false);
            await guide.ReplaceAsync(source.Id, LiveTvGuideOrigins.Xmltv, [], ct).ConfigureAwait(false);
            if (onAir is null)
            {
                note = source.Kind == LiveTvSourceKinds.NetworkTuner
                    ? "This tuner's own guide is not available yet; add a guide file or address to see what is on."
                    : "No guide is set for this source, so its channels show \"No guide data\".";
            }

            return (imported, note);
        }

        await using var stream = await contentReader.OpenAsync(
            guideLocation, source.GuideLocationKind == LiveTvLocationKinds.File, settings.MaxGuideBytes, "guide", ct).ConfigureAwait(false);
        var entries = new List<LiveTvGuideEntry>();
        IReadOnlyList<GuideChannelMatch>? matches = null;
        Dictionary<string, List<Guid>> targets = new(StringComparer.OrdinalIgnoreCase);
        var read = await XmltvReader.ReadAsync(
            stream,
            xmltvChannels =>
            {
                matches = GuideChannelMatcher.Match(guideChannels, xmltvChannels);
                targets = BuildTargets(matches);
                return targets.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            },
            from,
            to,
            programme =>
            {
                if (!targets.TryGetValue(programme.ChannelId, out var channelIds))
                {
                    return;
                }

                foreach (var channelId in channelIds)
                {
                    entries.Add(new LiveTvGuideEntry
                    {
                        ChannelId = channelId,
                        SourceId = source.Id,
                        Origin = LiveTvGuideOrigins.Xmltv,
                        StartsAt = programme.Start,
                        EndsAt = programme.End,
                        Title = programme.Title,
                        Subtitle = programme.SubTitle,
                        Description = programme.Description,
                        Category = programme.Category,
                        ContentRating = programme.Rating,
                        SeasonNumber = programme.Season,
                        EpisodeNumber = programme.Episode,
                    });
                }
            },
            ct).ConfigureAwait(false);

        // A guide with no programs in it still tells us which channels it knows.
        matches ??= GuideChannelMatcher.Match(guideChannels, read.Channels);
        await channels.SetGuideMatchesAsync(source.Id, [.. matches.Select(match => (match.ChannelId, match.GuideChannelId, match.Match))], ct).ConfigureAwait(false);
        await guide.ReplaceAsync(source.Id, LiveTvGuideOrigins.Xmltv, entries, ct).ConfigureAwait(false);
        note = string.Create(CultureInfo.InvariantCulture, $"Guide read: {entries.Count:N0} programs.");
        return (true, note);
    }

    private static Dictionary<string, List<Guid>> BuildTargets(IReadOnlyList<GuideChannelMatch> matches)
    {
        var targets = new Dictionary<string, List<Guid>>(StringComparer.OrdinalIgnoreCase);
        foreach (var match in matches.Where(match => match.GuideChannelId is not null))
        {
            if (!targets.TryGetValue(match.GuideChannelId!, out var ids))
            {
                targets[match.GuideChannelId!] = ids = [];
            }

            ids.Add(match.ChannelId);
        }

        return targets;
    }
}
